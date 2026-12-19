using BankApiAbp.Banking.Validation;
using Shouldly;
using Xunit;

namespace BankApiAbp.Banking;

// Saf birim testleri: veritabanı veya ABP modülü gerektirmez.
public class BankingIdentifierValidatorTests
{
    [Theory]
    [InlineData("TR330006100519786457841326")] // yaygın kullanılan örnek TR IBAN
    [InlineData("TR191234500000000000000001")] // test verisinde kullanılan
    [InlineData("DE89370400440532013000")]     // Almanya
    [InlineData("GB82WEST12345698765432")]     // Birleşik Krallık (harfli BBAN)
    public void Valid_Ibans_Are_Accepted(string iban)
    {
        BankingIdentifierValidator.IsValidIban(iban).ShouldBeTrue();
    }

    [Theory]
    [InlineData("TR330006100519786457841327")] // son hane değişti → mod-97 tutmaz
    [InlineData("TR33000610051978645784132")]  // TR için 26 karakterden kısa
    [InlineData("TR3300061005197864578413A6")] // TR BBAN'ında harf
    [InlineData("TR000000000000000000000001")] // eski test verisi: kontrol basamağı yanlış
    [InlineData("1R330006100519786457841326")] // ülke kodu harf değil
    [InlineData("")]
    [InlineData(null)]
    public void Invalid_Ibans_Are_Rejected(string? iban)
    {
        BankingIdentifierValidator.IsValidIban(iban).ShouldBeFalse();
    }

    [Fact]
    public void Iban_Is_Normalized_Before_Validation()
    {
        var normalized = BankingIdentifierValidator.NormalizeIban(" tr33 0006 1005 1978 6457 8413 26 ");

        normalized.ShouldBe("TR330006100519786457841326");
        BankingIdentifierValidator.IsValidIban(normalized).ShouldBeTrue();
    }

    [Theory]
    [InlineData("10000000146")]
    [InlineData("11111111110")]
    [InlineData("22222222220")]
    public void Valid_Tckns_Are_Accepted(string tckn)
    {
        BankingIdentifierValidator.IsValidTckn(tckn).ShouldBeTrue();
    }

    [Theory]
    [InlineData("10000000147")]  // 11. hane yanlış
    [InlineData("10000000156")]  // 10. hane yanlış
    [InlineData("01234567890")]  // ilk hane 0
    [InlineData("1234567890")]   // 10 hane
    [InlineData("1000000014a")]  // rakam olmayan karakter
    [InlineData("")]
    [InlineData(null)]
    public void Invalid_Tckns_Are_Rejected(string? tckn)
    {
        BankingIdentifierValidator.IsValidTckn(tckn).ShouldBeFalse();
    }
}
