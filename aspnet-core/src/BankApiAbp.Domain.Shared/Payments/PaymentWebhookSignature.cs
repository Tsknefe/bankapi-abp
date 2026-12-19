using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BankApiAbp.Payments;

/// <summary>
/// Ödeme sağlayıcısından gelen webhook'ların imzası.
/// Başlık biçimi: <c>X-Bank-Signature: t=&lt;unix saniye&gt;,v1=&lt;hex HMAC-SHA256&gt;</c>
/// İmzalanan metin: <c>"{t}.{ham gövde}"</c>. Zaman damgası imzanın içinde olduğu için
/// eski bir isteği tekrar göndermek (replay) tolerans süresi dolunca işe yaramaz.
/// </summary>
public static class PaymentWebhookSignature
{
    public const string HeaderName = "X-Bank-Signature";

    public static string ComputeHex(string secret, long timestamp, string body)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var data = Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body);
        return Convert.ToHexString(HMACSHA256.HashData(key, data)).ToLowerInvariant();
    }

    public static string BuildHeader(string secret, long timestamp, string body)
        => $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={ComputeHex(secret, timestamp, body)}";

    public static bool TryParseHeader(string? header, out long timestamp, out string signatureHex)
    {
        timestamp = 0;
        signatureHex = string.Empty;

        if (string.IsNullOrWhiteSpace(header) || header.Length > 512)
            return false;

        foreach (var part in header.Split(','))
        {
            var kv = part.Trim().Split('=', 2);
            if (kv.Length != 2)
                continue;

            if (kv[0] == "t" && long.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var t))
                timestamp = t;
            else if (kv[0] == "v1")
                signatureHex = kv[1];
        }

        return timestamp > 0 && signatureHex.Length == 64;
    }

    /// <summary>İmza ve zaman damgası geçerliyse true. Karşılaştırma sabit sürelidir.</summary>
    public static bool Verify(
        string secret,
        string? header,
        string body,
        DateTimeOffset now,
        TimeSpan tolerance)
    {
        if (string.IsNullOrEmpty(secret))
            return false;

        if (!TryParseHeader(header, out var timestamp, out var signatureHex))
            return false;

        var age = now.ToUnixTimeSeconds() - timestamp;
        if (Math.Abs(age) > tolerance.TotalSeconds)
            return false;

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = Convert.FromHexString(ComputeHex(secret, timestamp, body));
        return CryptographicOperations.FixedTimeEquals(provided, expected);
    }
}
