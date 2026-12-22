using System.Net.Http.Json;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Cards;

// Kart numarası veritabanında ve API yanıtlarında açık görünmemeli, ama kartla işlem yapılabilmeli.
public class CardNumberProtectionTests
{
    [Fact]
    public async Task Card_Number_Is_Not_Stored_Or_Returned_In_Clear_But_Card_Still_Works()
    {
        using var client = TestClientFactory.CreateClient();
        await TestAuthHelpers.AuthorizeAsync(client, TestUsers.BasicUsername, TestUsers.Password);

        var pan = NewLuhnPan();
        var create = await client.PostAsJsonAsync("/api/app/banking/debit-card", new
        {
            accountId = TestUsers.BasicAccountA,
            cardNo = pan,
            expireAt = DateTime.UtcNow.AddYears(3),
            cvv = "123"
        });
        var createBody = await create.Content.ReadAsStringAsync();
        create.IsSuccessStatusCode.Should().BeTrue(createBody);
        var cardId = JsonDocument.Parse(createBody).RootElement.GetProperty("id").GetGuid();

        // 1) Veritabanında hiçbir sütunda açık numara yok.
        var row = await ReadRowAsTextAsync(cardId);
        row.Should().NotContain(pan);
        row.Should().Contain(pan[^4..]);

        // 2) Liste yanıtında maskeli numara ve token var, açık numara yok.
        var list = await client.GetAsync($"/api/app/banking/my-debit-cards?MaxResultCount=1000");
        var listBody = await list.Content.ReadAsStringAsync();
        list.IsSuccessStatusCode.Should().BeTrue(listBody);
        listBody.Should().NotContain(pan);

        var item = JsonDocument.Parse(listBody).RootElement.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == cardId);
        item.GetProperty("cardNo").GetString().Should().Be("**** **** **** " + pan[^4..]);
        item.GetProperty("cardToken").GetString().Should().StartWith("ctk_");

        // 3) Numara ile arama hâlâ çalışıyor.
        var filtered = await client.GetAsync($"/api/app/banking/my-debit-cards?CardNo={pan}");
        var filteredBody = await filtered.Content.ReadAsStringAsync();
        JsonDocument.Parse(filteredBody).RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);

        // 4) Kartla harcama yapılabiliyor (numara parmak iziyle bulunuyor).
        using var spend = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/debit-card-spend")
        {
            Content = JsonContent.Create(new { cardNo = pan, cvv = "123", amount = 1m, description = "tokenization test" })
        };
        spend.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var spendRes = await client.SendAsync(spend);
        spendRes.IsSuccessStatusCode.Should().BeTrue(await spendRes.Content.ReadAsStringAsync());

        // 5) Aynı numara ikinci kez eklenemez (tekillik parmak izi üzerinden).
        var duplicate = await client.PostAsJsonAsync("/api/app/banking/debit-card", new
        {
            accountId = TestUsers.BasicAccountA,
            cardNo = pan,
            expireAt = DateTime.UtcNow.AddYears(3),
            cvv = "123"
        });
        duplicate.IsSuccessStatusCode.Should().BeFalse();
    }

    private static async Task<string> ReadRowAsTextAsync(Guid cardId)
    {
        using var scope = TestClientFactory.CreateScope();
        var cs = scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("Default");

        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"SELECT row_to_json(d)::text FROM ""DebitCards"" d WHERE ""Id"" = @id", conn);
        cmd.Parameters.AddWithValue("id", cardId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static string NewLuhnPan()
    {
        var digits = new int[16];
        digits[0] = 4;
        for (var i = 1; i < 15; i++) digits[i] = Random.Shared.Next(10);

        var sum = 0;
        for (var i = 0; i < 15; i++)
        {
            var d = digits[14 - i];
            if (i % 2 == 0) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        digits[15] = (10 - sum % 10) % 10;
        return string.Concat(digits);
    }
}
