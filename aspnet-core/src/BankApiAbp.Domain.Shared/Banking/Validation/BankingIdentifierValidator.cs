using System;
using System.Text;

namespace BankApiAbp.Banking.Validation;

/// <summary>
/// IBAN (ISO 13616, mod-97) ve T.C. kimlik numarası doğrulaması.
/// Saf fonksiyonlar: veritabanına ya da DI'a bağımlı değil, doğrudan test edilebilir.
/// </summary>
public static class BankingIdentifierValidator
{
    public const int TurkishIbanLength = 26;

    /// <summary>Boşlukları siler ve harfleri büyütür: "tr12 0006 ..." → "TR120006...".</summary>
    public static string NormalizeIban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban))
            return string.Empty;

        var sb = new StringBuilder(iban.Length);
        foreach (var ch in iban)
        {
            if (!char.IsWhiteSpace(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Normalize edilmiş bir IBAN'ın geçerli olup olmadığını döner.
    /// Genel kurallar: 15-34 karakter, iki harfli ülke kodu, iki haneli kontrol basamağı,
    /// yalnızca harf ve rakam, mod-97 sonucu 1. TR IBAN'ları ayrıca tam 26 karakter ve
    /// ülke kodundan sonrası tamamen rakam olmalı.
    /// </summary>
    public static bool IsValidIban(string? iban)
    {
        if (string.IsNullOrEmpty(iban) || iban.Length < 15 || iban.Length > 34)
            return false;

        if (!char.IsAsciiLetterUpper(iban[0]) || !char.IsAsciiLetterUpper(iban[1]) ||
            !char.IsAsciiDigit(iban[2]) || !char.IsAsciiDigit(iban[3]))
            return false;

        foreach (var ch in iban)
        {
            if (!char.IsAsciiDigit(ch) && !char.IsAsciiLetterUpper(ch))
                return false;
        }

        if (iban.StartsWith("TR", StringComparison.Ordinal))
        {
            if (iban.Length != TurkishIbanLength)
                return false;

            for (var i = 2; i < iban.Length; i++)
            {
                if (!char.IsAsciiDigit(iban[i]))
                    return false;
            }
        }

        // İlk dört karakter sona taşınır, harfler sayıya çevrilir (A=10 … Z=35),
        // sayı parça parça mod 97 alınır. Sonuç 1 ise IBAN geçerlidir.
        var rearranged = iban[4..] + iban[..4];
        var remainder = 0;

        foreach (var ch in rearranged)
        {
            if (char.IsAsciiDigit(ch))
            {
                remainder = (remainder * 10 + (ch - '0')) % 97;
            }
            else
            {
                var value = ch - 'A' + 10;
                remainder = (remainder * 100 + value) % 97;
            }
        }

        return remainder == 1;
    }

    /// <summary>
    /// T.C. kimlik numarası algoritması:
    /// 11 hane, ilk hane 0 olamaz;
    /// 10. hane = ((1,3,5,7,9. hanelerin toplamı) * 7 − (2,4,6,8. hanelerin toplamı)) mod 10;
    /// 11. hane = ilk 10 hanenin toplamı mod 10.
    /// </summary>
    public static bool IsValidTckn(string? tckn)
    {
        if (tckn == null || tckn.Length != 11)
            return false;

        Span<int> d = stackalloc int[11];
        for (var i = 0; i < 11; i++)
        {
            if (!char.IsAsciiDigit(tckn[i]))
                return false;
            d[i] = tckn[i] - '0';
        }

        if (d[0] == 0)
            return false;

        var odd = d[0] + d[2] + d[4] + d[6] + d[8];
        var even = d[1] + d[3] + d[5] + d[7];

        var tenth = ((odd * 7 - even) % 10 + 10) % 10;
        if (d[9] != tenth)
            return false;

        var sumFirstTen = odd + even + d[9];
        return d[10] == sumFirstTen % 10;
    }
}
