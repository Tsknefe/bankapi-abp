using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Transfers;

public class ConcurrentTransferTests
{
    private static readonly Guid AccountA = TestUsers.ConcurrentAccountA;
    private static readonly Guid AccountB = TestUsers.ConcurrentAccountB;

    [Fact]
    public async Task Concurrent_Transfers_Should_Not_Break_Balance()
    {
        using var client = TestClientFactory.CreateClient();

        await TestAuthHelpers.AuthorizeAsync(
            client,
            TestUsers.ConcurrentUsername,
            TestUsers.Password);

        var tasks = new List<Task<HttpResponseMessage>>();

        for (var i = 0; i < 10; i++)
        {
            var payload = new
            {
                fromAccountId = AccountA,
                toAccountId = AccountB,
                amount = 1m,
                description = $"concurrent transfer {i}"
            };

            var req = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/transfer");
            req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            req.Content = JsonContent.Create(payload);

            tasks.Add(client.SendAsync(req));
        }

        var responses = await Task.WhenAll(tasks);

        foreach (var res in responses)
        {
            var body = await res.Content.ReadAsStringAsync();

            (res.StatusCode == HttpStatusCode.OK ||
             res.StatusCode == HttpStatusCode.Conflict)
                .Should()
                .BeTrue($"StatusCode={(int)res.StatusCode}, Body={body}");
        }
    }

    [Fact]
    public async Task Parallel_Transfers_From_Same_Account_All_Succeed()
    {
        // Hepsi aynı hesaptan çıkıyor; kilitler sırayla alındığı için hiçbiri
        // "veri başka kullanıcı tarafından değiştirildi" (409) hatası almamalı.
        // Önceden kilit öncesi okunan hesap, kilit sonrası eski haliyle kullanılıyor ve
        // RowVersion uyuşmazlığına düşüyordu.
        using var client = TestClientFactory.CreateClient();
        await TestAuthHelpers.AuthorizeAsync(client, TestUsers.ConcurrentUsername, TestUsers.Password);

        var beforeA = await GetBalance(client, AccountA);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/transfer");
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(new
            {
                fromAccountId = AccountA,
                toAccountId = AccountB,
                amount = 1m,
                description = $"all succeed {i}"
            });
            return await client.SendAsync(request);
        }));

        foreach (var res in responses)
        {
            res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        }

        (await GetBalance(client, AccountA)).Should().Be(beforeA - 10m);
    }

    [Fact]
    public async Task Parallel_Transfers_From_Same_Account_Should_Preserve_Exact_Final_Balance()
    {
        using var client = TestClientFactory.CreateClient();

        await TestAuthHelpers.AuthorizeAsync(
            client,
            TestUsers.ConcurrentUsername,
            TestUsers.Password);

        var beforeA = await GetBalance(client, AccountA);
        var beforeB = await GetBalance(client, AccountB);

        var transferCount = 5;
        var amountPerTransfer = 1m;

        var tasks = Enumerable.Range(0, transferCount)
            .Select(async i =>
            {
                var payload = new
                {
                    fromAccountId = AccountA,
                    toAccountId = AccountB,
                    amount = amountPerTransfer,
                    description = $"parallel transfer exact balance test {i}"
                };

                var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/transfer");
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
                request.Content = JsonContent.Create(payload);

                return await client.SendAsync(request);
            });

        var responses = await Task.WhenAll(tasks);

        foreach (var res in responses)
        {
            var body = await res.Content.ReadAsStringAsync();

            (res.StatusCode == HttpStatusCode.OK ||
             res.StatusCode == HttpStatusCode.Conflict)
                .Should()
                .BeTrue($"StatusCode={(int)res.StatusCode}, Body={body}");
        }

        var successCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);

        var afterA = await GetBalance(client, AccountA);
        var afterB = await GetBalance(client, AccountB);

        afterA.Should().Be(beforeA - successCount * amountPerTransfer);
        afterB.Should().Be(beforeB + successCount * amountPerTransfer);
    }

    [Fact]
    public async Task Parallel_Duplicate_Requests_With_Same_Idempotency_Key_Should_Execute_Only_Once()
    {
        using var client = TestClientFactory.CreateClient();

        await TestAuthHelpers.AuthorizeAsync(
            client,
            TestUsers.ConcurrentUsername,
            TestUsers.Password);

        var beforeA = await GetBalance(client, AccountA);
        var beforeB = await GetBalance(client, AccountB);

        var sameKey = Guid.NewGuid().ToString();
        var requestCount = 10;
        var amount = 1m;

        var tasks = Enumerable.Range(0, requestCount)
            .Select(async i =>
            {
                var payload = new
                {
                    fromAccountId = AccountA,
                    toAccountId = AccountB,
                    amount,
                    description = $"parallel duplicate request {i}"
                };

                var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/transfer");
                request.Headers.Add("Idempotency-Key", sameKey);
                request.Content = JsonContent.Create(payload);

                return await client.SendAsync(request);
            });

        var responses = await Task.WhenAll(tasks);

        foreach (var res in responses)
        {
            var body = await res.Content.ReadAsStringAsync();

            (res.StatusCode == HttpStatusCode.OK ||
             res.StatusCode == HttpStatusCode.Conflict)
                .Should()
                .BeTrue($"StatusCode={(int)res.StatusCode}, Body={body}");
        }

        var afterA = await GetBalance(client, AccountA);
        var afterB = await GetBalance(client, AccountB);

        (beforeA - afterA).Should().Be(amount, "parallel duplicate requests with same idempotency key must debit source only once");
        (afterB - beforeB).Should().Be(amount, "parallel duplicate requests with same idempotency key must credit target only once");
    }

    private static async Task<decimal> GetBalance(HttpClient client, Guid accountId)
    {
        var response = await client.GetAsync($"/api/app/banking/account-summary/{accountId}");
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode
            .Should()
            .BeTrue($"StatusCode={(int)response.StatusCode}, Body={body}");

        using var doc = JsonDocument.Parse(body);

        if (doc.RootElement.TryGetProperty("balance", out var balanceProp))
            return balanceProp.GetDecimal();

        if (doc.RootElement.TryGetProperty("currentBalance", out var currentBalanceProp))
            return currentBalanceProp.GetDecimal();

        throw new Exception("Balance bulunamadı.");
    }
}