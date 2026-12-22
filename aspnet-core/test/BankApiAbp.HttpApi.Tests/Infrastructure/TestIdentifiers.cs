using System;
using System.Numerics;

namespace BankApiAbp.HttpApi.Tests.Infrastructure;

/// <summary>
/// Testlerde API üzerinden müşteri/hesap açarken kullanılan, doğrulamadan geçen
/// rastgele T.C. kimlik numarası ve TR IBAN üretir.
/// </summary>
public static class TestIdentifiers
{
    public static string NewTckn()
    {
        Span<int> d = stackalloc int[11];
        d[0] = Random.Shared.Next(1, 10);
        for (var i = 1; i < 9; i++)
            d[i] = Random.Shared.Next(0, 10);

        var odd = d[0] + d[2] + d[4] + d[6] + d[8];
        var even = d[1] + d[3] + d[5] + d[7];
        d[9] = ((odd * 7 - even) % 10 + 10) % 10;
        d[10] = (odd + even + d[9]) % 10;

        var chars = new char[11];
        for (var i = 0; i < 11; i++)
            chars[i] = (char)('0' + d[i]);
        return new string(chars);
    }

    public static string NewTrIban()
    {
        // TR + 2 kontrol hanesi + 5 haneli banka kodu + 1 rezerv (0) + 16 haneli hesap no
        var bankCode = Random.Shared.Next(10000, 100000).ToString();
        var account = Random.Shared.NextInt64(1_000_000_000_000_000, 9_999_999_999_999_999).ToString();
        var bban = bankCode + "0" + account;

        // Kontrol hanesi: BBAN + "TR00" (T=29, R=27) sayısının mod 97'si, 98'den çıkarılır.
        var remainder = (int)(BigInteger.Parse(bban + "292700") % 97);
        var check = 98 - remainder;

        return $"TR{check:00}{bban}";
    }

    /// <summary>Luhn kontrolünden geçen 16 haneli rastgele kart numarası.</summary>
    public static string NewCardNumber()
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
