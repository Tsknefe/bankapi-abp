using System;
using System.Security.Cryptography;
using BankApiAbp.Cards.Security;
using Microsoft.Extensions.Options;
using Xunit;

namespace BankApiAbp.Cards;

public class CardNumberProtectorTests
{
    private const string Pan = "4111111111111111";

    private static CardNumberProtector Create(string? encKey = null, string? hashKey = null)
        => new(Options.Create(new CardSecurityOptions
        {
            EncryptionKey = encKey ?? CardSecurityOptions.DevelopmentEncryptionKey,
            HashKey = hashKey ?? CardSecurityOptions.DevelopmentHashKey
        }));

    [Fact]
    public void Protected_Value_Contains_No_Card_Number()
    {
        var p = Create().Protect(Pan);

        Assert.DoesNotContain(Pan, p.Fingerprint);
        Assert.DoesNotContain(Pan, p.Encrypted);
        Assert.DoesNotContain(Pan, p.Token);
        Assert.Equal("1111", p.Last4);
        Assert.StartsWith("ctk_", p.Token);
    }

    [Fact]
    public void Encryption_Round_Trips_And_Uses_Random_Nonce()
    {
        var protector = Create();
        var a = protector.Protect(Pan);
        var b = protector.Protect(Pan);

        Assert.NotEqual(a.Encrypted, b.Encrypted);
        Assert.NotEqual(a.Token, b.Token);
        Assert.Equal(Pan, protector.Unprotect(a.Encrypted));
        Assert.Equal(Pan, protector.Unprotect(b.Encrypted));
    }

    [Fact]
    public void Fingerprint_Is_Stable_And_Depends_On_Key()
    {
        var protector = Create();
        Assert.Equal(protector.Fingerprint(Pan), protector.Protect(Pan).Fingerprint);
        Assert.NotEqual(protector.Fingerprint(Pan), protector.Fingerprint("4111111111111112"));

        var otherKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.NotEqual(protector.Fingerprint(Pan), Create(hashKey: otherKey).Fingerprint(Pan));
    }

    [Fact]
    public void Tampered_Ciphertext_Is_Rejected()
    {
        var protector = Create();
        var enc = protector.Protect(Pan).Encrypted;
        var bytes = Convert.FromBase64String(enc[3..]);
        bytes[^1] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect("v1:" + Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void Wrong_Key_Cannot_Decrypt()
    {
        var enc = Create().Protect(Pan).Encrypted;
        var otherKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        Assert.ThrowsAny<CryptographicException>(() => Create(encKey: otherKey).Unprotect(enc));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-base64!")]
    [InlineData("c2hvcnQ=")]
    public void Invalid_Keys_Are_Rejected_At_Startup(string key)
    {
        Assert.Throws<InvalidOperationException>(() => Create(encKey: key));
    }

    [Fact]
    public void Same_Key_For_Both_Purposes_Is_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Create(CardSecurityOptions.DevelopmentEncryptionKey, CardSecurityOptions.DevelopmentEncryptionKey));
    }
}
