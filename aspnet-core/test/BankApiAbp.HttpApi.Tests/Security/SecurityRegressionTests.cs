using System.Net;
using System.Net.Http.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Security;

// Güvenlik incelemesinde bulunan açıkların geri gelmemesi için regresyon testleri.
public class SecurityRegressionTests
{
    [Fact]
    public async Task EventAdmin_Should_Reject_Anonymous_Requests()
    {
        using var client = TestClientFactory.CreateClient();

        var list = await client.GetAsync("/api/app/event-admin/retryable-inbox-messages");
        list.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);

        var retry = await client.PostAsync(
            $"/api/app/event-admin/retry-inbox-message/{Guid.NewGuid()}",
            content: null);
        retry.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Failed_Transfer_Should_Not_Lock_Idempotency_Key_Forever()
    {
        using var client = TestClientFactory.CreateClient();

        await TestAuthHelpers.AuthorizeAsync(
            client,
            TestUsers.BasicUsername,
            TestUsers.Password);

        var key = Guid.NewGuid().ToString();

        // Bakiyeden büyük ama risk motorunun yüksek tutar eşiğinin (50.000) altında:
        // işlem iş kuralı hatasıyla başarısız olur. Diğer testlerin aynı hesapta
        // yaptığı transferler hız kuralını tetikleyebileceği için belirli bir hata
        // kodu beklenmez; ikinci cevabın ilkiyle aynı hatayı vermesi kontrol edilir.
        var payload = new
        {
            fromAccountId = TestUsers.BasicAccountA,
            toAccountId = TestUsers.BasicAccountB,
            amount = 40_000m,
            description = "idempotency failed retry test"
        };

        async Task<(HttpStatusCode Status, string Body)> SendAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/transfer");
            req.Headers.Add("Idempotency-Key", key);
            req.Content = JsonContent.Create(payload);
            var res = await client.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        var first = await SendAsync();
        first.Status.Should().NotBe(HttpStatusCode.OK, first.Body);
        var firstCode = ReadErrorCode(first.Body);
        firstCode.Should().NotBeNullOrEmpty(first.Body);

        // Aynı anahtarla tekrar: önceden kayıt "Processing"te takılı kaldığı için
        // IDEMPOTENCY_IN_PROGRESS (409) dönüyordu. Artık istek yeniden işlenmeli.
        var second = await SendAsync();
        var secondCode = ReadErrorCode(second.Body);
        secondCode.Should().NotBe("IDEMPOTENCY_IN_PROGRESS", second.Body);
        secondCode.Should().Be(firstCode, second.Body);
    }

    [Fact]
    public async Task Idempotency_Key_From_Query_String_Should_Not_Be_Accepted()
    {
        using var client = TestClientFactory.CreateClient();

        await TestAuthHelpers.AuthorizeAsync(
            client,
            TestUsers.BasicUsername,
            TestUsers.Password);

        var res = await client.PostAsJsonAsync(
            $"/api/app/banking/transfer?idemKey={Guid.NewGuid()}",
            new
            {
                fromAccountId = TestUsers.BasicAccountA,
                toAccountId = TestUsers.BasicAccountB,
                amount = 1m,
                description = "query key test"
            });

        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().NotBe(HttpStatusCode.OK, body);
        body.Should().Contain("IDEMPOTENCY_KEY_REQUIRED");
    }

    private static string? ReadErrorCode(string body)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("error", out var error) &&
               error.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;
    }
}
