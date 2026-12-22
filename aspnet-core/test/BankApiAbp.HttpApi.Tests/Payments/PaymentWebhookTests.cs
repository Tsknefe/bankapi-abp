using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using BankApiAbp.Payments;
using FluentAssertions;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Payments;

// Bakiye yükleme: talep oluşturma + ödeme sağlayıcısının imzalı webhook'u.
public class PaymentWebhookTests
{
    // appsettings.json içindeki yerel geliştirme anahtarı.
    private const string Secret = "local-dev-webhook-secret";
    private const string WebhookUrl = "/api/payments/webhooks/demo";

    private static readonly Guid AccountA = TestUsers.BasicAccountA;

    [Fact]
    public async Task Signed_Success_Webhook_Credits_Account_Exactly_Once()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);

        var topUp = await CreateTopUpAsync(client, AccountA, 125.50m);
        topUp.GetProperty("status").GetString().Should().Be("Pending");

        // Talep oluşturmak tek başına parayı yazmaz.
        (await GetBalanceAsync(client, AccountA)).Should().Be(before);

        var topUpId = topUp.GetProperty("id").GetGuid();
        var body = SucceededBody(NewEventId(), topUpId, 125.50m);

        var first = await SendWebhookAsync(client, body);
        await AssertOutcomeAsync(first, HttpStatusCode.OK, PaymentWebhookOutcomes.Credited);

        // Sağlayıcı aynı olayı tekrar gönderir (ör. bizim yanıtımız zaman aşımına uğradı).
        var replay = await SendWebhookAsync(client, body);
        await AssertOutcomeAsync(replay, HttpStatusCode.OK, PaymentWebhookOutcomes.Duplicate);

        (await GetBalanceAsync(client, AccountA)).Should().Be(before + 125.50m);

        var reloaded = await GetTopUpAsync(client, topUpId);
        reloaded.GetProperty("status").GetString().Should().Be("Completed");
        reloaded.GetProperty("transactionId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Second_Success_Event_With_Different_Id_Does_Not_Credit_Again()
    {
        using var client = await CreateAuthorizedClientAsync();
        var topUpId = (await CreateTopUpAsync(client, AccountA, 10m)).GetProperty("id").GetGuid();

        await AssertOutcomeAsync(
            await SendWebhookAsync(client, SucceededBody(NewEventId(), topUpId, 10m)),
            HttpStatusCode.OK, PaymentWebhookOutcomes.Credited);

        var balance = await GetBalanceAsync(client, AccountA);

        await AssertOutcomeAsync(
            await SendWebhookAsync(client, SucceededBody(NewEventId(), topUpId, 10m)),
            HttpStatusCode.OK, PaymentWebhookOutcomes.Ignored);

        (await GetBalanceAsync(client, AccountA)).Should().Be(balance);
    }

    [Fact]
    public async Task Parallel_Deliveries_Of_Same_Event_Credit_Once()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);
        var topUpId = (await CreateTopUpAsync(client, AccountA, 7m)).GetProperty("id").GetGuid();
        var body = SucceededBody(NewEventId(), topUpId, 7m);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendWebhookAsync(client, body)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        (await GetBalanceAsync(client, AccountA)).Should().Be(before + 7m);
    }

    [Fact]
    public async Task Parallel_Different_Events_For_Same_TopUp_Credit_Once()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);
        var topUpId = (await CreateTopUpAsync(client, AccountA, 3m)).GetProperty("id").GetGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => SendWebhookAsync(client, SucceededBody(NewEventId(), topUpId, 3m))));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        (await GetBalanceAsync(client, AccountA)).Should().Be(before + 3m);
    }

    [Fact]
    public async Task Invalid_Signature_Is_Rejected_And_Nothing_Changes()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);
        var topUpId = (await CreateTopUpAsync(client, AccountA, 50m)).GetProperty("id").GetGuid();
        var body = SucceededBody(NewEventId(), topUpId, 50m);

        var wrongSecret = await SendWebhookAsync(client, body, secret: "attacker-guess");
        wrongSecret.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var noHeader = await SendWebhookAsync(client, body, signatureHeader: "");
        noHeader.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Geçerli imzalı eski bir isteğin tekrar gönderilmesi (replay).
        var stale = await SendWebhookAsync(client, body,
            timestamp: DateTimeOffset.UtcNow.AddMinutes(-30).ToUnixTimeSeconds());
        stale.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Gövde imzalandıktan sonra değiştirilirse.
        var header = PaymentWebhookSignature.BuildHeader(Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), body);
        var tampered = await SendWebhookAsync(client, body.Replace("50.00", "5000.00"), signatureHeader: header);
        tampered.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await GetBalanceAsync(client, AccountA)).Should().Be(before);
        (await GetTopUpAsync(client, topUpId)).GetProperty("status").GetString().Should().Be("Pending");
    }

    [Fact]
    public async Task Amount_Mismatch_Goes_To_Review_Without_Crediting()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);
        var topUpId = (await CreateTopUpAsync(client, AccountA, 20m)).GetProperty("id").GetGuid();

        await AssertOutcomeAsync(
            await SendWebhookAsync(client, SucceededBody(NewEventId(), topUpId, 2000m)),
            HttpStatusCode.OK, PaymentWebhookOutcomes.NeedsReview);

        (await GetBalanceAsync(client, AccountA)).Should().Be(before);
        (await GetTopUpAsync(client, topUpId)).GetProperty("status").GetString().Should().Be("NeedsReview");
    }

    [Fact]
    public async Task Failed_Payment_Marks_TopUp_Failed()
    {
        using var client = await CreateAuthorizedClientAsync();
        var before = await GetBalanceAsync(client, AccountA);
        var topUpId = (await CreateTopUpAsync(client, AccountA, 15m)).GetProperty("id").GetGuid();

        var body = JsonSerializer.Serialize(new
        {
            eventId = NewEventId(),
            type = "payment.failed",
            topUpId,
            paymentId = "pay_" + Guid.NewGuid().ToString("N"),
            failureReason = "card_declined"
        });

        await AssertOutcomeAsync(await SendWebhookAsync(client, body), HttpStatusCode.OK, PaymentWebhookOutcomes.Failed);

        // Başarısız ödemeden sonra gelen "succeeded" olayı parayı yazmaz.
        await AssertOutcomeAsync(
            await SendWebhookAsync(client, SucceededBody(NewEventId(), topUpId, 15m)),
            HttpStatusCode.OK, PaymentWebhookOutcomes.Ignored);

        (await GetBalanceAsync(client, AccountA)).Should().Be(before);
        var reloaded = await GetTopUpAsync(client, topUpId);
        reloaded.GetProperty("status").GetString().Should().Be("Failed");
        reloaded.GetProperty("failureReason").GetString().Should().Be("card_declined");
    }

    [Fact]
    public async Task Unknown_TopUp_Is_Recorded_As_Rejected()
    {
        using var client = await CreateAuthorizedClientAsync();

        await AssertOutcomeAsync(
            await SendWebhookAsync(client, SucceededBody(NewEventId(), Guid.NewGuid(), 1m)),
            HttpStatusCode.OK, PaymentWebhookOutcomes.Rejected);
    }

    [Fact]
    public async Task Invalid_Payload_Returns_BadRequest()
    {
        using var client = await CreateAuthorizedClientAsync();

        var res = await SendWebhookAsync(client, "{\"type\":\"payment.succeeded\"}");
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("100000.01")]
    [InlineData("1.234")]
    public async Task TopUp_With_Invalid_Amount_Is_Rejected(string amount)
    {
        using var client = await CreateAuthorizedClientAsync();

        var res = await client.PostAsJsonAsync("/api/app/top-up",
            new { accountId = AccountA, amount = decimal.Parse(amount, CultureInfo.InvariantCulture) });

        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeFalse(body);
        body.Should().Contain("TOPUP_AMOUNT_INVALID");
    }

    [Fact]
    public async Task TopUp_For_Someone_Elses_Account_Is_Forbidden()
    {
        using var client = await CreateAuthorizedClientAsync();

        var res = await client.PostAsJsonAsync("/api/app/top-up",
            new { accountId = TestUsers.ConcurrentAccountA, amount = 10m });

        res.StatusCode.Should().Be(HttpStatusCode.Forbidden, await res.Content.ReadAsStringAsync());
    }

    // ---- yardımcılar ----

    private static async Task<HttpClient> CreateAuthorizedClientAsync()
    {
        var client = TestClientFactory.CreateClient();
        await TestAuthHelpers.AuthorizeAsync(client, TestUsers.BasicUsername, TestUsers.Password);
        return client;
    }

    private static string NewEventId() => "evt_" + Guid.NewGuid().ToString("N");

    private static string SucceededBody(string eventId, Guid topUpId, decimal amount)
        => JsonSerializer.Serialize(new
        {
            eventId,
            type = "payment.succeeded",
            topUpId,
            paymentId = "pay_" + Guid.NewGuid().ToString("N"),
            amount = amount + 0.00m, // iki ondalık basamakla yazılsın (ör. 50.00)
            currency = "TRY"
        });

    private static async Task<HttpResponseMessage> SendWebhookAsync(
        HttpClient client,
        string body,
        string? secret = null,
        long? timestamp = null,
        string? signatureHeader = null)
    {
        var header = signatureHeader ?? PaymentWebhookSignature.BuildHeader(
            secret ?? Secret,
            timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            body);

        using var req = new HttpRequestMessage(HttpMethod.Post, WebhookUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        // Sağlayıcının kullanıcı token'ı yoktur.
        req.Headers.Authorization = null;
        if (header.Length > 0)
            req.Headers.Add(PaymentWebhookSignature.HeaderName, header);

        return await client.SendAsync(req);
    }

    private static async Task AssertOutcomeAsync(HttpResponseMessage res, HttpStatusCode expectedStatus, string expectedOutcome)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expectedStatus, body);

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("outcome").GetString().Should().Be(expectedOutcome, body);
    }

    private static async Task<JsonElement> CreateTopUpAsync(HttpClient client, Guid accountId, decimal amount)
    {
        var res = await client.PostAsJsonAsync("/api/app/top-up", new { accountId, amount });
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> GetTopUpAsync(HttpClient client, Guid id)
    {
        var res = await client.GetAsync($"/api/app/top-up/{id}");
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<decimal> GetBalanceAsync(HttpClient client, Guid accountId)
    {
        var res = await client.GetAsync($"/api/app/banking/account-summary/{accountId}");
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("balance", out var b)
            ? b.GetDecimal()
            : doc.RootElement.GetProperty("currentBalance").GetDecimal();
    }
}
