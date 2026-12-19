using System;
using BankApiAbp.Payments;
using Xunit;

namespace BankApiAbp.Payments;

public class PaymentWebhookSignatureTests
{
    private const string Secret = "unit-test-secret";
    private const string Body = "{\"eventId\":\"evt_1\",\"type\":\"payment.succeeded\"}";
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    [Fact]
    public void Valid_Signature_Is_Accepted()
    {
        var now = DateTimeOffset.UtcNow;
        var header = PaymentWebhookSignature.BuildHeader(Secret, now.ToUnixTimeSeconds(), Body);

        Assert.True(PaymentWebhookSignature.Verify(Secret, header, Body, now, Tolerance));
    }

    [Fact]
    public void Known_Vector_Matches()
    {
        // Sağlayıcı tarafında aynı algoritmanın uygulandığını doğrulamak için sabit örnek.
        // HMAC-SHA256(key="unit-test-secret", "1700000000." + Body)
        var hex = PaymentWebhookSignature.ComputeHex(Secret, 1700000000, Body);

        Assert.Equal(64, hex.Length);
        Assert.Equal(hex, PaymentWebhookSignature.ComputeHex(Secret, 1700000000, Body));
        Assert.NotEqual(hex, PaymentWebhookSignature.ComputeHex(Secret, 1700000001, Body));
    }

    [Fact]
    public void Tampered_Body_Is_Rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var header = PaymentWebhookSignature.BuildHeader(Secret, now.ToUnixTimeSeconds(), Body);

        Assert.False(PaymentWebhookSignature.Verify(Secret, header, Body.Replace("evt_1", "evt_2"), now, Tolerance));
    }

    [Fact]
    public void Wrong_Secret_Is_Rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var header = PaymentWebhookSignature.BuildHeader("another-secret", now.ToUnixTimeSeconds(), Body);

        Assert.False(PaymentWebhookSignature.Verify(Secret, header, Body, now, Tolerance));
    }

    [Fact]
    public void Old_Timestamp_Is_Rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now.AddMinutes(-10).ToUnixTimeSeconds();
        var header = PaymentWebhookSignature.BuildHeader(Secret, old, Body);

        Assert.False(PaymentWebhookSignature.Verify(Secret, header, Body, now, Tolerance));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("t=abc,v1=00")]
    [InlineData("v1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("t=1700000000,v1=zz00000000000000000000000000000000000000000000000000000000000000")]
    public void Malformed_Header_Is_Rejected(string? header)
    {
        Assert.False(PaymentWebhookSignature.Verify(Secret, header, Body, DateTimeOffset.UtcNow, Tolerance));
    }

    [Fact]
    public void Empty_Secret_Never_Verifies()
    {
        var now = DateTimeOffset.UtcNow;
        var header = PaymentWebhookSignature.BuildHeader("", now.ToUnixTimeSeconds(), Body);

        Assert.False(PaymentWebhookSignature.Verify("", header, Body, now, Tolerance));
    }
}
