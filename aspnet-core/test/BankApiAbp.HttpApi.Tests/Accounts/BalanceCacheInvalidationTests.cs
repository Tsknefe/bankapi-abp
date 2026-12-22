using System.Net.Http.Json;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Accounts;

// Bakiyeyi değiştiren her işlemden sonra hesap özeti güncel bakiyeyi göstermeli.
// Özet 30 sn önbelleklenir; önbellek temizlenmezse eski bakiye görünür.
public class BalanceCacheInvalidationTests
{
    [Fact]
    public async Task Debit_Card_Spend_Is_Visible_Immediately()
    {
        using var client = await CreateClientAsync(TestUsers.BasicUsername);
        var pan = TestIdentifiers.NewCardNumber();
        await PostAsync(client, "debit-card", new
        {
            accountId = TestUsers.BasicAccountA, cardNo = pan, expireAt = DateTime.UtcNow.AddYears(3), cvv = "123"
        });

        var before = await GetBalanceAsync(client, TestUsers.BasicAccountA); // önbelleği doldurur
        await PostAsync(client, "debit-card-spend", new { cardNo = pan, cvv = "123", amount = 1m, description = "cache test" });

        (await GetBalanceAsync(client, TestUsers.BasicAccountA)).Should().Be(before - 1m);
    }

    [Fact]
    public async Task Credit_Card_Payment_Is_Visible_Immediately()
    {
        using var client = await CreateClientAsync(TestUsers.BasicUsername);
        var pan = TestIdentifiers.NewCardNumber();
        await PostAsync(client, "credit-card", new
        {
            customerId = TestUsers.BasicCustomerId, cardNo = pan, expireAt = DateTime.UtcNow.AddYears(3), cvv = "123", limit = 1000m
        });
        await PostAsync(client, "credit-card-spend", new { cardNo = pan, cvv = "123", amount = 5m, description = "cache test" });

        var before = await GetBalanceAsync(client, TestUsers.BasicAccountA);
        await PostAsync(client, "credit-card-pay", new
        {
            cardNo = pan, cvv = "123", accountId = TestUsers.BasicAccountA, amount = 2m, description = "cache test"
        });

        (await GetBalanceAsync(client, TestUsers.BasicAccountA)).Should().Be(before - 2m);
    }

    [Fact]
    public async Task Transfer_To_Another_User_Is_Visible_To_The_Recipient_Immediately()
    {
        using var sender = await CreateClientAsync(TestUsers.BasicUsername);
        using var recipient = await CreateClientAsync(TestUsers.ConcurrentUsername);

        var before = await GetBalanceAsync(recipient, TestUsers.ConcurrentAccountA);
        await PostAsync(sender, "transfer", new
        {
            fromAccountId = TestUsers.BasicAccountA, toAccountId = TestUsers.ConcurrentAccountA, amount = 1m, description = "cache test"
        });

        (await GetBalanceAsync(recipient, TestUsers.ConcurrentAccountA)).Should().Be(before + 1m);
    }

    private static async Task<HttpClient> CreateClientAsync(string username)
    {
        var client = TestClientFactory.CreateClient();
        await TestAuthHelpers.AuthorizeAsync(client, username, TestUsers.Password);
        return client;
    }

    private static async Task PostAsync(HttpClient client, string path, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/" + path) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var res = await client.SendAsync(req);
        res.IsSuccessStatusCode.Should().BeTrue($"{path}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    private static async Task<decimal> GetBalanceAsync(HttpClient client, Guid accountId)
    {
        var res = await client.GetAsync($"/api/app/banking/account-summary/{accountId}");
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("balance").GetDecimal();
    }
}
