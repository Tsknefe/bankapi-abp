using System;
using System.Linq;
using System.Threading.Tasks;
using BankApiAbp.Entities;
using BankApiAbp.Cards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using System.Threading;
using System.Text;
using System.Security.Cryptography;

namespace BankApiAbp.Banking;

public partial class BankingAppService
{
    private static string NormalizeCardNo(string? cardNo)
    {
        cardNo = (cardNo ?? "").Trim();
        if (cardNo.Length != 16 || !cardNo.All(char.IsDigit))
            throw new UserFriendlyException("CardNo 16 haneli ve sadece rakamlardan oluşmalı.");
        return cardNo;
    }

    /// <summary>
    /// Hesabın önbellekteki bakiye/özet verisini, değişiklik commit edildikten SONRA temizler.
    /// Commit'ten önce temizlenirse aradaki bir okuma eski bakiyeyi yeniden önbelleğe koyabilir.
    /// Önbellek anahtarı kullanıcı bazlı olduğu için <paramref name="ownerUserId"/> hesabın sahibi
    /// olmalıdır (transferde alıcının hesabı için alıcı).
    /// </summary>
    private async Task InvalidateBalanceAfterCommitAsync(Guid ownerUserId, Guid accountId)
    {
        var cache = _bankingCacheManager;
        var uow = UnitOfWorkManager.Current;

        if (uow == null)
            await cache.InvalidateAccountReadModelsAsync(ownerUserId, accountId);
        else
            uow.OnCompleted(() => cache.InvalidateAccountReadModelsAsync(ownerUserId, accountId));
    }

    private async Task<Guid> GetAccountOwnerUserIdAsync(Account account)
        => (await _customers.GetAsync(account.CustomerId)).UserId;

    // Kart numarası veritabanında açık tutulmaz; arama anahtarlı parmak izi ile yapılır.
    private BankApiAbp.Cards.Security.ICardNumberProtector CardProtector =>
        LazyServiceProvider.LazyGetRequiredService<BankApiAbp.Cards.Security.ICardNumberProtector>();

    private BankApiAbp.Banking.Security.CardCvvAttemptGuard CvvGuard =>
        LazyServiceProvider.LazyGetRequiredService<BankApiAbp.Banking.Security.CardCvvAttemptGuard>();

    // Kartın yalnızca son 4 hanesi saklanır ve gösterilir (PCI DSS maskeleme).
    private static string MaskLast4(string last4) => "**** **** **** " + last4;

    // Personel izni olmadan açılan kredi kartlarına verilen limit.
    private const decimal DefaultCreditCardLimit = 10_000m;

    private static bool IsLuhnValid(string digits)
    {
        var sum = 0;
        var doubleIt = false;

        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return sum % 10 == 0;
    }

    private void ValidateNewCard(string cardNo, DateTime expireAt, string? cvv)
    {
        if (!IsLuhnValid(cardNo))
            throw new UserFriendlyException("Kart numarası geçersiz (Luhn kontrolü başarısız).");

        if (expireAt <= Clock.Now)
            throw new UserFriendlyException("Son kullanma tarihi gelecekte olmalı.");

        cvv = (cvv ?? "").Trim();
        if (cvv.Length < 3 || cvv.Length > 4 || !cvv.All(char.IsDigit))
            throw new UserFriendlyException("CVV 3 veya 4 haneli ve sadece rakamlardan oluşmalı.");
    }

    private Guid CurrentUserIdOrThrow()
    {
        if (!CurrentUser.IsAuthenticated)
            throw new AbpAuthorizationException("Not authenticated.");
        return CurrentUser.GetId();
    }

    private async Task<Customer> GetCustomerOwnedAsync(Guid customerId)
    {
        var userId = CurrentUserIdOrThrow();

        var cust = await _customers.FindAsync(customerId);
        if (cust == null) throw new UserFriendlyException("Müşteri bulunamadı.");

        if (cust.UserId != userId)
            throw new AbpAuthorizationException("Bu müşteriye erişimin yok.");

        return cust;
    }

    private async Task<Account> GetAccountOwnedAsync(Guid accountId)
    {
        var userId = CurrentUserIdOrThrow();

        var acc = await _accounts.FindAsync(accountId);
        if (acc == null) throw new UserFriendlyException("Hesap bulunamadı.");

        var cust = await _customers.FindAsync(acc.CustomerId);
        if (cust == null) throw new UserFriendlyException("Müşteri bulunamadı.");

        if (cust.UserId != userId)
            throw new AbpAuthorizationException("Bu hesaba erişimin yok.");

        return acc;
    }

    private async Task<DebitCard> GetDebitCardOwnedByCardNoAsync(string cardNo)
    {
        var userId = CurrentUserIdOrThrow();

        var card = await _debitCards.FirstOrDefaultAsync(x => x.CardNumberFingerprint == CardProtector.Fingerprint(cardNo));
        if (card == null) throw new UserFriendlyException("Debit card not found.");

        var acc = await _accounts.FindAsync(card.AccountId);
        if (acc == null) throw new UserFriendlyException("Hesap bulunamadı.");

        var cust = await _customers.FindAsync(acc.CustomerId);
        if (cust == null) throw new UserFriendlyException("Müşteri bulunamadı.");

        if (cust.UserId != userId)
            throw new AbpAuthorizationException("Bu karta erişimin yok.");

        return card;
    }

    private async Task<CreditCard> GetCreditCardOwnedByCardNoAsync(string cardNo)
    {
        var userId = CurrentUserIdOrThrow();

        var card = await _creditCards.FirstOrDefaultAsync(x => x.CardNumberFingerprint == CardProtector.Fingerprint(cardNo));
        if (card == null) throw new UserFriendlyException("Credit card not found.");

        var cust = await _customers.FindAsync(card.CustomerId);
        if (cust == null) throw new UserFriendlyException("Müşteri bulunamadı.");

        if (cust.UserId != userId)
            throw new AbpAuthorizationException("Bu kredi kartına erişimin yok.");

        return card;
    }

    private static UserFriendlyException ConcurrencyFriendly()
        => new UserFriendlyException("İşlem aynı anda başka bir istekle çakıştı. Lütfen tekrar deneyin.");

    private static bool IsConcurrency(Exception ex)
        => ex is Volo.Abp.Data.AbpDbConcurrencyException;

    private static Task SmallBackoffAsync(int attempt)
    {
        var ms = attempt switch { 1 => 20, 2 => 40, _ => 80 };
        return Task.Delay(ms);
    }
    private string GetIdempotencyKeyOrThrow(string operation)
    {
        var ctx = _http.HttpContext;
        if (ctx == null) throw new BusinessException("HTTP_CONTEXT_MISSING");

        // Anahtar sadece header'dan alınır: query string erişim loglarına,
        // proxy'lere ve tarayıcı geçmişine düşer.
        var headerKey = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerKey))
        {
            headerKey = headerKey.Trim();
            if (headerKey.Length > 128)
                throw new BusinessException("IDEMPOTENCY_KEY_TOO_LONG");
            return headerKey;
        }

        throw new BusinessException("IDEMPOTENCY_KEY_REQUIRED")
            .WithData("operation", operation);
    }

    private static string BuildRequestHash(params object?[] parts)
    {
        var payload = string.Join("|", parts.Select(p => p switch
        {
            null => "null",
            Guid g => g.ToString("N"),
            decimal d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DateTime dt => dt.ToUniversalTime().ToString("O"),
            _ => p.ToString()
        }));

        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes); 
    }
    private async Task EnsureAccountOwnedAsync(Guid accountId, CancellationToken ct)
    {
        var userId = CurrentUserIdOrThrow();

        var accountsQ = await _accounts.GetQueryableAsync();
        var customersQ = await _customers.GetQueryableAsync();

        var ok = await AsyncExecuter.AnyAsync(
            from a in accountsQ
            join c in customersQ on a.CustomerId equals c.Id
            where a.Id == accountId && c.UserId == userId
            select a.Id,
            ct
        );

        if (!ok)
            throw new AbpAuthorizationException("Bu hesap size ait değil.");
    }


}
