using System.Net.Http.Json;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Reconciliation;

// Ledger ile hesap bakiyesi mutabakatı. Her test kendi hesabını açar ve kendi
// bozduğu veriyi geri alır; diğer testlerin verisine dokunmaz.
public class ReconciliationTests
{
    [Fact]
    public async Task Consistent_Account_Produces_No_Issues()
    {
        using var client = await CreateAuthorizedClientAsync();
        var accountId = await CreateAccountWithDepositsAsync(client, 100m, 40m);

        var run = await RunAsync(client);

        IssuesFor(run, accountId).Should().BeEmpty();
        run.GetProperty("accountsChecked").GetInt32().Should().BeGreaterThan(0);
        run.GetProperty("ledgerEntriesChecked").GetInt32().Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Balance_Changed_Without_Ledger_Is_Reported()
    {
        using var client = await CreateAuthorizedClientAsync();
        var accountId = await CreateAccountWithDepositsAsync(client, 100m);

        // Ledger'a yazılmadan bakiye değişti (ör. elle yapılmış bir UPDATE).
        await ExecuteSqlAsync(@"UPDATE ""Accounts"" SET ""Balance"" = ""Balance"" + 999 WHERE ""Id"" = @id", accountId);
        try
        {
            var run = await RunAsync(client);

            run.GetProperty("isClean").GetBoolean().Should().BeFalse();

            var issue = IssuesFor(run, accountId).Should().ContainSingle().Subject;
            issue.GetProperty("type").GetString().Should().Be("BALANCE_MISMATCH");
            issue.GetProperty("expected").GetDecimal().Should().Be(100m);
            issue.GetProperty("actual").GetDecimal().Should().Be(1099m);
            issue.GetProperty("difference").GetDecimal().Should().Be(999m);

            // Son çalışma kaydı da aynı sonucu döner.
            var last = await GetLastAsync(client);
            last.GetProperty("id").GetGuid().Should().Be(run.GetProperty("id").GetGuid());
            IssuesFor(last, accountId).Should().ContainSingle();
        }
        finally
        {
            await ExecuteSqlAsync(@"UPDATE ""Accounts"" SET ""Balance"" = ""Balance"" - 999 WHERE ""Id"" = @id", accountId);
        }

        IssuesFor(await RunAsync(client), accountId).Should().BeEmpty();
    }

    [Fact]
    public async Task Edited_Ledger_Entry_Breaks_The_Chain()
    {
        using var client = await CreateAuthorizedClientAsync();
        var accountId = await CreateAccountWithDepositsAsync(client, 100m, 25m);

        // İlk kaydın BalanceAfter değeri sonradan değiştirildi: ikinci kayıt artık zincire uymuyor.
        const string firstEntry = @"
            SELECT ""Id"" FROM ""AppLedgerEntries""
            WHERE ""AccountId"" = @id ORDER BY ""CreationTime"" LIMIT 1";

        await ExecuteSqlAsync($@"UPDATE ""AppLedgerEntries"" SET ""BalanceAfter"" = ""BalanceAfter"" + 5 WHERE ""Id"" = ({firstEntry})", accountId);
        try
        {
            var run = await RunAsync(client);

            var issue = IssuesFor(run, accountId).Should().ContainSingle().Subject;
            issue.GetProperty("type").GetString().Should().Be("LEDGER_CHAIN_BREAK");
            issue.GetProperty("expected").GetDecimal().Should().Be(130m); // 105 + 25
            issue.GetProperty("actual").GetDecimal().Should().Be(125m);
            issue.GetProperty("ledgerEntryId").GetString().Should().NotBeNullOrEmpty();
        }
        finally
        {
            await ExecuteSqlAsync($@"UPDATE ""AppLedgerEntries"" SET ""BalanceAfter"" = ""BalanceAfter"" - 5 WHERE ""Id"" = ({firstEntry})", accountId);
        }
    }

    [Fact]
    public async Task Adjustment_Closes_Balance_Mismatch_Without_Changing_Balance()
    {
        using var client = await CreateAuthorizedClientAsync();
        var accountId = await CreateAccountWithDepositsAsync(client, 100m);
        await ExecuteSqlAsync(@"UPDATE ""Accounts"" SET ""Balance"" = ""Balance"" - 30 WHERE ""Id"" = @id", accountId);

        // Personelin gördüğünden farklı bir tutarla kapatılamaz.
        var wrong = await AdjustAsync(client, accountId, -31m, 0);
        ((int)wrong.StatusCode).Should().Be(409);
        (await wrong.Content.ReadAsStringAsync()).Should().Contain("ADJUSTMENT_STATE_CHANGED");

        // Açıklama zorunlu.
        var noReason = await AdjustAsync(client, accountId, -30m, 0, reason: "  ");
        (await noReason.Content.ReadAsStringAsync()).Should().Contain("ADJUSTMENT_REASON_REQUIRED");
        IssuesFor(await RunAsync(client), accountId).Should().ContainSingle();

        var ok = await AdjustAsync(client, accountId, -30m, 0);
        ok.IsSuccessStatusCode.Should().BeTrue(await ok.Content.ReadAsStringAsync());

        (await ScalarAsync(@"SELECT ""Balance"" FROM ""Accounts"" WHERE ""Id"" = @id", accountId)).Should().Be(70m);
        IssuesFor(await RunAsync(client), accountId).Should().BeEmpty();

        // Aynı fark ikinci kez kapatılamaz.
        var again = await AdjustAsync(client, accountId, -30m, 0);
        (await again.Content.ReadAsStringAsync()).Should().Contain("ADJUSTMENT_NOTHING_TO_ADJUST");

        // Düzeltmeden sonraki para hareketi zincire uyar.
        await DepositAsync(client, accountId, 5m);
        IssuesFor(await RunAsync(client), accountId).Should().BeEmpty();
    }

    [Fact]
    public async Task Acknowledged_Chain_Break_Is_Reported_Separately_And_Reappears_If_Entry_Changes_Again()
    {
        using var client = await CreateAuthorizedClientAsync();
        var accountId = await CreateAccountWithDepositsAsync(client, 100m, 25m);
        const string shiftFirst = @"
            UPDATE ""AppLedgerEntries"" SET ""BalanceAfter"" = ""BalanceAfter"" + 5 WHERE ""Id"" =
            (SELECT ""Id"" FROM ""AppLedgerEntries"" WHERE ""AccountId"" = @id ORDER BY ""CreationTime"" LIMIT 1)";
        await ExecuteSqlAsync(shiftFirst, accountId);

        var before = (await RunAsync(client)).GetProperty("acknowledgedChainBreakCount").GetInt32();
        var res = await AdjustAsync(client, accountId, 0m, 1);
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());

        var run = await RunAsync(client);
        IssuesFor(run, accountId).Should().BeEmpty();
        run.GetProperty("acknowledgedChainBreakCount").GetInt32().Should().Be(before + 1);

        // Bakiye farkı olmadığı için ledger'a yeni kayıt eklenmedi.
        (await ScalarAsync(@"SELECT COUNT(*)::numeric FROM ""AppLedgerEntries"" WHERE ""AccountId"" = @id", accountId)).Should().Be(2m);

        // Açıklama yalnızca görülen değerler için geçerli: kayıt yeniden değiştirilirse sorun geri gelir.
        await ExecuteSqlAsync(shiftFirst, accountId);
        IssuesFor(await RunAsync(client), accountId).Should().ContainSingle();

        (await AdjustAsync(client, accountId, 0m, 1)).IsSuccessStatusCode.Should().BeTrue(); // test verisini temiz bırak
    }

    // ---- yardımcılar ----

    private static Task<HttpResponseMessage> AdjustAsync(
        HttpClient client, Guid accountId, decimal expectedDifference, int expectedChainBreakCount,
        string reason = "Test: sebebi bilinen eski fark")
        => client.PostAsJsonAsync("/api/app/reconciliation/adjustment",
            new { accountId, reason, expectedDifference, expectedChainBreakCount });

    private static async Task<decimal> ScalarAsync(string sql, Guid accountId)
    {
        using var scope = TestClientFactory.CreateScope();
        await using var conn = new NpgsqlConnection(
            scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("Default"));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", accountId);
        return (decimal)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task DepositAsync(HttpClient client, Guid accountId, decimal amount)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/deposit")
        {
            Content = JsonContent.Create(new { accountId, amount, description = "reconciliation test" })
        };
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var res = await client.SendAsync(req);
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
    }

    private static async Task<HttpClient> CreateAuthorizedClientAsync()
    {
        var client = TestClientFactory.CreateClient();
        await TestAuthHelpers.AuthorizeAsync(client, TestUsers.BasicUsername, TestUsers.Password);
        return client;
    }

    private static async Task<Guid> CreateAccountWithDepositsAsync(HttpClient client, params decimal[] deposits)
    {
        var customerRes = await client.PostAsJsonAsync("/api/app/banking/customer", new
        {
            name = $"Reconciliation Customer {Guid.NewGuid():N}",
            tcNo = TestIdentifiers.NewTckn(),
            birthDate = "1995-01-01",
            birthPlace = "Eskisehir"
        });
        var customerBody = await customerRes.Content.ReadAsStringAsync();
        customerRes.IsSuccessStatusCode.Should().BeTrue(customerBody);
        var customerId = JsonDocument.Parse(customerBody).RootElement.GetProperty("id").GetGuid();

        var accountRes = await client.PostAsJsonAsync("/api/app/banking/account", new
        {
            customerId,
            name = $"Reconciliation Account {Guid.NewGuid():N}",
            iban = TestIdentifiers.NewTrIban(),
            accountType = 1,
            initialBalance = 0m
        });
        var accountBody = await accountRes.Content.ReadAsStringAsync();
        accountRes.IsSuccessStatusCode.Should().BeTrue(accountBody);
        var accountId = JsonDocument.Parse(accountBody).RootElement.GetProperty("id").GetGuid();

        foreach (var amount in deposits)
            await DepositAsync(client, accountId, amount);

        return accountId;
    }

    private static async Task<JsonElement> RunAsync(HttpClient client)
    {
        var res = await client.PostAsync("/api/app/reconciliation/run", null);
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> GetLastAsync(HttpClient client)
    {
        var res = await client.GetAsync("/api/app/reconciliation/last");
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static List<JsonElement> IssuesFor(JsonElement run, Guid accountId)
        => run.GetProperty("issues").EnumerateArray()
            .Where(x => x.GetProperty("accountId").GetGuid() == accountId)
            .ToList();

    private static async Task ExecuteSqlAsync(string sql, Guid accountId)
    {
        using var scope = TestClientFactory.CreateScope();
        var connectionString = scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("Default");

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", accountId);
        (await cmd.ExecuteNonQueryAsync()).Should().Be(1);
    }
}
