using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Volo.Abp;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;

namespace BankApiAbp.Banking.Security;

[CacheName("CardCvvAttempts")]
public class CardCvvAttemptCacheItem
{
    public int FailedCount { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
}

/// <summary>
/// CVV 3-4 hanelidir; deneme sınırı olmazsa birkaç bin istekte bulunur.
/// Art arda belirli sayıda yanlış CVV'den sonra kart bir süre kilitlenir.
/// Sayaç dağıtık cache'te (Redis) tutulur, böylece işlem geri alınsa da
/// başarısız deneme sayılmış olur ve tüm sunucular aynı sayacı görür.
/// </summary>
public class CardCvvAttemptGuard : ITransientDependency
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(30);

    private readonly IDistributedCache<CardCvvAttemptCacheItem, Guid> _cache;

    public CardCvvAttemptGuard(IDistributedCache<CardCvvAttemptCacheItem, Guid> cache)
    {
        _cache = cache;
    }

    public async Task VerifyAsync(Guid cardId, Action verifyCvv)
    {
        var item = await _cache.GetAsync(cardId);

        if (item?.LockedUntilUtc != null && item.LockedUntilUtc > DateTime.UtcNow)
        {
            throw new BusinessException("CARD_TEMPORARILY_LOCKED")
                .WithData("lockedUntilUtc", item.LockedUntilUtc.Value);
        }

        try
        {
            verifyCvv();
        }
        catch (BusinessException ex) when (ex.Code != null && ex.Code.EndsWith("InvalidCvv", StringComparison.Ordinal))
        {
            await RegisterFailureAsync(cardId, item);
            throw;
        }

        if (item != null)
            await _cache.RemoveAsync(cardId);
    }

    private async Task RegisterFailureAsync(Guid cardId, CardCvvAttemptCacheItem? item)
    {
        item ??= new CardCvvAttemptCacheItem();

        // Kilit süresi dolmuşsa sayaç sıfırdan başlar.
        if (item.LockedUntilUtc != null && item.LockedUntilUtc <= DateTime.UtcNow)
        {
            item.FailedCount = 0;
            item.LockedUntilUtc = null;
        }

        item.FailedCount++;

        if (item.FailedCount >= MaxFailedAttempts)
            item.LockedUntilUtc = DateTime.UtcNow.Add(LockDuration);

        await _cache.SetAsync(cardId, item, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = LockDuration
        });
    }
}
