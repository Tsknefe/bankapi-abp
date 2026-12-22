using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Auditing;

namespace BankApiAbp.Reconciliation;

/// <summary>
/// Personelin, sebebi araştırılmış bir ledger farkını açıklayarak kapatması. Kim, ne zaman ve
/// neden yaptığı saklanır. Mevcut ledger kayıtları ve hesap bakiyesi değişmez.
/// </summary>
public class LedgerAdjustment : CreationAuditedAggregateRoot<Guid>
{
    public const int MaxReasonLength = 500;

    public Guid AccountId { get; private set; }
    public string Reason { get; private set; } = default!;

    /// <summary>Hesap bakiyesi - son ledger kaydındaki BalanceAfter.</summary>
    public decimal Difference { get; private set; }

    /// <summary>Fark sıfır değilse ledger'ı bakiyeyle eşitleyen yeni kayıt.</summary>
    public Guid? LedgerEntryId { get; private set; }

    public int AcknowledgedChainBreakCount { get; private set; }

    private LedgerAdjustment() { }

    public LedgerAdjustment(
        Guid id, Guid accountId, string reason, decimal difference, Guid? ledgerEntryId, int acknowledgedChainBreakCount)
        : base(id)
    {
        AccountId = accountId;
        Reason = Check.NotNullOrWhiteSpace(reason, nameof(reason), MaxReasonLength);
        Difference = difference;
        LedgerEntryId = ledgerEntryId;
        AcknowledgedChainBreakCount = acknowledgedChainBreakCount;
    }
}

/// <summary>
/// Açıklanmış tek bir zincir kopukluğu. Beklenen/gerçek değerler de saklanır: aynı ledger
/// kaydı sonradan değiştirilirse değerler tutmaz ve kopukluk yeniden raporlanır.
/// </summary>
public class LedgerChainBreakAcknowledgement : Entity<Guid>
{
    public Guid AdjustmentId { get; private set; }
    public Guid LedgerEntryId { get; private set; }
    public decimal Expected { get; private set; }
    public decimal Actual { get; private set; }

    private LedgerChainBreakAcknowledgement() { }

    public LedgerChainBreakAcknowledgement(Guid id, Guid adjustmentId, Guid ledgerEntryId, decimal expected, decimal actual)
        : base(id)
    {
        AdjustmentId = adjustmentId;
        LedgerEntryId = ledgerEntryId;
        Expected = expected;
        Actual = actual;
    }
}
