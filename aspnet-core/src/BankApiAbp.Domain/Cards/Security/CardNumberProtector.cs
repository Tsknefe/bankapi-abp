using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Volo.Abp.DependencyInjection;

namespace BankApiAbp.Cards.Security;

/// <summary>Kart numarasının veritabanına yazılan korumalı hali. Açık numara içermez.</summary>
public sealed record ProtectedCardNumber(string Fingerprint, string Encrypted, string Last4, string Token);

public interface ICardNumberProtector
{
    /// <summary>Arama ve tekillik için anahtarlı parmak izi (HMAC-SHA256, hex).</summary>
    string Fingerprint(string cardNumber);

    ProtectedCardNumber Protect(string cardNumber);

    /// <summary>Şifreli kart numarasını açar. Uygulama akışları buna ihtiyaç duymaz.</summary>
    string Unprotect(string encrypted);
}

/// <summary>
/// Kart numarası veritabanında açık tutulmaz:
/// - Fingerprint: HMAC-SHA256(HashKey, numara). Anahtar olmadan 16 haneli numaralar denenerek
///   bulunamaz (anahtarsız SHA-256 olsaydı Luhn ile birkaç milyar denemeyle çözülebilirdi).
/// - Encrypted: AES-256-GCM, her kayıt için rastgele nonce. Biçim: v1:base64(nonce|tag|şifreli).
/// - Last4: kullanıcıya gösterilen kısım. Token: API'de kartı tanımlayan rastgele kimlik.
/// </summary>
public class CardNumberProtector : ICardNumberProtector, ISingletonDependency
{
    private const string Version = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _encryptionKey;
    private readonly byte[] _hashKey;

    public CardNumberProtector(IOptions<CardSecurityOptions> options)
    {
        _encryptionKey = ReadKey(options.Value.EncryptionKey, "CardSecurity:EncryptionKey");
        _hashKey = ReadKey(options.Value.HashKey, "CardSecurity:HashKey");

        if (CryptographicOperations.FixedTimeEquals(_encryptionKey, _hashKey))
            throw new InvalidOperationException("CardSecurity:EncryptionKey ve CardSecurity:HashKey farklı olmalı.");
    }

    public string Fingerprint(string cardNumber)
    {
        var mac = HMACSHA256.HashData(_hashKey, Encoding.ASCII.GetBytes(cardNumber));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public ProtectedCardNumber Protect(string cardNumber)
    {
        if (string.IsNullOrEmpty(cardNumber) || cardNumber.Length < 12)
            throw new ArgumentException("Kart numarası geçersiz.", nameof(cardNumber));

        return new ProtectedCardNumber(
            Fingerprint(cardNumber),
            Encrypt(cardNumber),
            cardNumber[^4..],
            "ctk_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant());
    }

    public string Unprotect(string encrypted)
    {
        var parts = encrypted.Split(':', 2);
        if (parts.Length != 2 || parts[0] != Version)
            throw new CryptographicException("Bilinmeyen kart şifreleme biçimi.");

        var data = Convert.FromBase64String(parts[1]);
        var nonce = data.AsSpan(0, NonceSize);
        var tag = data.AsSpan(NonceSize, TagSize);
        var cipher = data.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(_encryptionKey, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.ASCII.GetString(plain);
    }

    private string Encrypt(string cardNumber)
    {
        var plain = Encoding.ASCII.GetBytes(cardNumber);
        var data = new byte[NonceSize + TagSize + plain.Length];
        var nonce = data.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_encryptionKey, TagSize);
        aes.Encrypt(nonce, plain, data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize));
        return Version + ":" + Convert.ToBase64String(data);
    }

    private static byte[] ReadKey(string? base64, string name)
    {
        if (string.IsNullOrWhiteSpace(base64))
            throw new InvalidOperationException($"{name} tanımlı değil (32 baytlık base64 anahtar gerekli).");

        byte[] key;
        try
        {
            key = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{name} geçerli bir base64 değil.");
        }

        if (key.Length != 32)
            throw new InvalidOperationException($"{name} 32 bayt olmalı (şu an {key.Length}).");

        return key;
    }
}
