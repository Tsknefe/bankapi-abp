using System;
using Volo.Abp.Domain.Entities;

namespace BankApiAbp.Reconciliation;

/// <summary>
/// Bir mutabakat çalışmasının sonucu. Denetim için saklanır: ne zaman, kaç hesap ve
/// kayıt kontrol edildi, kaç tutarsızlık bulundu.
/// </summary>
public class ReconciliationRun : Entity<Guid>
{
    public DateTime StartedAt { get; private set; }
    public DateTime FinishedAt { get; private set; }
    public string Trigger { get; private set; } = default!;
    public int AccountsChecked { get; private set; }
    public int LedgerEntriesChecked { get; private set; }
    public int BalanceMismatchCount { get; private set; }
    public int ChainBreakCount { get; private set; }

    /// <summary>Düzeltme kaydıyla açıklanmış kopukluklar; sorun sayılmaz ama görünür kalır.</summary>
    public int AcknowledgedChainBreakCount { get; private set; }

    /// <summary>İlk N tutarsızlığın JSON listesi.</summary>
    public string? IssuesJson { get; private set; }

    public bool IsClean => BalanceMismatchCount == 0 && ChainBreakCount == 0;

    private ReconciliationRun() { }

    public ReconciliationRun(
        Guid id,
        DateTime startedAt,
        DateTime finishedAt,
        string trigger,
        int accountsChecked,
        int ledgerEntriesChecked,
        int balanceMismatchCount,
        int chainBreakCount,
        int acknowledgedChainBreakCount,
        string? issuesJson)
        : base(id)
    {
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        Trigger = trigger;
        AccountsChecked = accountsChecked;
        LedgerEntriesChecked = ledgerEntriesChecked;
        BalanceMismatchCount = balanceMismatchCount;
        ChainBreakCount = chainBreakCount;
        AcknowledgedChainBreakCount = acknowledgedChainBreakCount;
        IssuesJson = issuesJson;
    }
}
