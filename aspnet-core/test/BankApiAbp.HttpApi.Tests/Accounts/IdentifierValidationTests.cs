using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankApiAbp.HttpApi.Tests.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BankApiAbp.HttpApi.Tests.Accounts;

// Müşteri ve hesap açarken T.C. kimlik no ve IBAN doğrulaması.
public class IdentifierValidationTests
{
    private readonly HttpClient _client = TestClientFactory.CreateClient();

    private async Task AuthorizeAsync()
    {
        var token = await TestAuthHelpers.GetTokenAsync(_client);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    [Fact]
    public async Task Customer_With_Invalid_Tckn_Is_Rejected()
    {
        await AuthorizeAsync();

        var res = await _client.PostAsJsonAsync("/api/app/banking/customer", new
        {
            name = $"Invalid TC {Guid.NewGuid():N}",
            tcNo = "12345678901", // algoritmayı sağlamıyor
            birthDate = "1995-01-01",
            birthPlace = "Eskisehir"
        });

        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeFalse(body);
        body.Should().Contain("INVALID_TCKN");
    }

    [Theory]
    [InlineData("tr", "T.C. kimlik numarası geçersiz.")]
    [InlineData("en", "The national ID number is invalid.")]
    public async Task Business_Error_Has_Readable_Localized_Message(string culture, string expected)
    {
        await AuthorizeAsync();

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/app/banking/customer")
        {
            Content = JsonContent.Create(new
            {
                name = $"Invalid TC {Guid.NewGuid():N}",
                tcNo = "12345678901",
                birthDate = "1995-01-01",
                birthPlace = "Eskisehir"
            })
        };
        req.Headers.AcceptLanguage.ParseAdd(culture);

        var res = await _client.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();

        using var doc = JsonDocument.Parse(body);
        var error = doc.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("INVALID_TCKN");

        // Önceden burada genel "An internal error occurred during your request!" dönüyordu.
        error.GetProperty("message").GetString().Should().Be(expected, body);
    }

    [Fact]
    public async Task Account_With_Invalid_Iban_Is_Rejected()
    {
        await AuthorizeAsync();
        var customerId = await CreateCustomerAsync();

        var res = await CreateAccountRawAsync(customerId, "TR000000000000000000000001"); // kontrol basamağı yanlış

        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeFalse(body);
        body.Should().Contain("INVALID_IBAN");
    }

    [Fact]
    public async Task Iban_Is_Normalized_And_Unique_Across_The_System()
    {
        await AuthorizeAsync();
        var customerId = await CreateCustomerAsync();
        var iban = TestIdentifiers.NewTrIban();

        // Küçük harf ve boşluklarla gönderilen IBAN kabul edilip normalize edilir.
        var spaced = string.Join(" ", Chunk(iban.ToLowerInvariant(), 4));
        var first = await CreateAccountRawAsync(customerId, spaced);
        first.IsSuccessStatusCode.Should().BeTrue(await first.Content.ReadAsStringAsync());

        // Aynı IBAN ikinci kez açılamaz.
        var second = await CreateAccountRawAsync(customerId, iban);
        var body = await second.Content.ReadAsStringAsync();
        second.IsSuccessStatusCode.Should().BeFalse(body);
        body.Should().Contain("Bu IBAN zaten mevcut");
    }

    private async Task<Guid> CreateCustomerAsync()
    {
        var res = await _client.PostAsJsonAsync("/api/app/banking/customer", new
        {
            name = $"Validation Customer {Guid.NewGuid():N}",
            tcNo = TestIdentifiers.NewTckn(),
            birthDate = "1995-01-01",
            birthPlace = "Eskisehir"
        });

        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue(body);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> CreateAccountRawAsync(Guid customerId, string iban)
        => _client.PostAsJsonAsync("/api/app/banking/account", new
        {
            customerId,
            name = $"Validation Account {Guid.NewGuid():N}",
            iban,
            accountType = 1,
            initialBalance = 0m
        });

    private static IEnumerable<string> Chunk(string s, int size)
    {
        for (var i = 0; i < s.Length; i += size)
            yield return s.Substring(i, Math.Min(size, s.Length - i));
    }
}
