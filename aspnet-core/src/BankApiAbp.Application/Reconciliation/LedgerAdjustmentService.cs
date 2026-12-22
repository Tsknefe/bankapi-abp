using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using BankApiAbp.Banking;
using BankApiAbp.Banking.Infrastructure;
using BankApiAbp.Entities;
using BankApiAbp.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Uow;

namespace BankApiAbp.Reconciliation;

/// <summary>
/// Bir hesabın ledger farkını açıklamalı bir düzeltme kaydıyla kapatır:
/// - Bakiye ile ledger farklıysa ledger'a farkı kapatan YENİ bir kayıt eklenir; bakiye değişmez.
/// - Zincir kopuklukları tek tek "açıklandı" olarak işaretlenir; eski kayıtlar değiştirilmez.
/// Personel gördüğü farkı istekte belirtir; o arada durum değiştiyse işlem reddedilir.
/// </summary>
public class LedgerAdjustmentService : ITransientDependency
{
    private readonly IUnitOfWorkManager _uowManager;
    private readonly IDbContextProvider<BankApiAbpDbContext> _dbContextProvider;
    private readonly IRepository<LedgerEntry, Guid> _ledger;
    private readonly IRepository<LedgerAdjustment, Guid> _adjustments;
    private readonly IRepository<LedgerChainBreakAcknowledgement, Guid> _acknowledgements;
    private readonly RowLockHelper _rowLock;
    private readonly IAbpDistributedLock _distributedLock;
    private readonly IGuidGenerator _guids;
    private readonly ILogger<LedgerAdjustmentService> _logger;

    public LedgerAdjustmentService(
        IUnitOfWorkManager uowManager,
        IDbContextProvider<BankApiAbpDbContext> dbContextProvider,
        IRepository<LedgerEntry, Guid> ledger,
        IRepository<LedgerAdjustment, Guid> adjustments,
        IRepository<LedgerChainBreakAcknowledgement, Guid> acknowledgements,
        RowLockHelper rowLock,
        IAbpDistributedLock distributedLock,
        IGuidGenerator guids,
        ILogger<LedgerAdjustmentService> logger)
    {
        _uowManager = uowManager;
        _dbContextProvider = dbContextProvider;
        _ledger = ledger;
        _adjustments = adjustments;
        _acknowledgements = acknowledgements;
        _rowLock = rowLock;
        _distributedLock = distributedLock;
        _guids = guids;
        _logger = logger;
    }

    public async Task<LedgerAdjustment> CreateAsync(
        Guid accountId, string? reason, decimal expectedDifference, int expectedChainBreakCount)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 10 || reason.Length > LedgerAdjustment.MaxReasonLength)
            throw new BusinessException("ADJUSTMENT_REASON_REQUIRED");

        await using var handle = await _distributedLock.TryAcquireAsync($"account:{accountId}", TimeSpan.FromSeconds(10));
        if (handle == null)
            throw new BusinessException("ACCOUNT_BUSY");

        using var uow = _uowManager.Begin(requiresNew: true, isTransactional: true);

        // Para hareketleri de bu satır kilidini alır; kontrol ile kayıt arasında bakiye değişemez.
        var account = await _rowLock.LockAccountForUpdateAsync(accountId);
        var db = await _dbContextProvider.GetDbContextAsync();

        var last = await db.LedgerEntries
            .Where(x => x.AccountId == accountId)
            .OrderByDescending(x => x.CreationTime).ThenByDescending(x => x.Id)
            .Select(x => new { x.BalanceAfter })
            .FirstOrDefaultAsync();

        var difference = last == null ? 0m : account.Balance - last.BalanceAfter;
        var breaks = (await LedgerChainQuery.GetBreaksAsync(db, accountId)).Where(x => !x.Acknowledged).ToList();

        if (difference == 0m && breaks.Count == 0)
            throw new BusinessException("ADJUSTMENT_NOTHING_TO_ADJUST");

        if (difference != expectedDifference || breaks.Count != expectedChainBreakCount)
        {
            throw new BusinessException("ADJUSTMENT_STATE_CHANGED")
                .WithData("difference", difference)
                .WithData("chainBreakCount", breaks.Count);
        }

        var adjustmentId = _guids.Create();
        Guid? entryId = null;

        if (difference != 0m)
        {
            entryId = _guids.Create();
            await _ledger.InsertAsync(new LedgerEntry(
                entryId.Value,
                adjustmentId, // bir para hareketi değil; kaynağı düzeltme kaydıdır
                accountId,
                difference > 0m ? LedgerDirection.Credit : LedgerDirection.Debit,
                Math.Abs(difference),
                account.Balance,
                $"Ledger adjustment {adjustmentId}"), autoSave: true);
        }

        var adjustment = new LedgerAdjustment(adjustmentId, accountId, reason, difference, entryId, breaks.Count);
        await _adjustments.InsertAsync(adjustment, autoSave: true);

        await _acknowledgements.InsertManyAsync(breaks.Select(x => new LedgerChainBreakAcknowledgement(
            _guids.Create(), adjustmentId, x.LedgerEntryId, x.Expected, x.Actual)), autoSave: true);

        await uow.CompleteAsync();

        _logger.LogWarning(
            "Ledger adjustment created. AdjustmentId={AdjustmentId}, AccountId={AccountId}, Difference={Difference}, ChainBreaks={ChainBreaks}, UserId={UserId}",
            adjustmentId, accountId, difference, breaks.Count, adjustment.CreatorId);

        return adjustment;
    }
}
