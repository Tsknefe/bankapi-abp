using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace BankApiAbp.Reconciliation;

public static class ReconciliationIssueTypes
{
    /// <summary>Hesap bakiyesi, o hesabın son ledger kaydındaki BalanceAfter ile aynı değil.</summary>
    public const string BalanceMismatch = "BALANCE_MISMATCH";

    /// <summary>Bir ledger kaydı, önceki kaydın bakiyesi ± tutar ile tutmuyor.</summary>
    public const string ChainBreak = "LEDGER_CHAIN_BREAK";
}

public class ReconciliationIssueDto
{
    public string Type { get; set; } = default!;
    public Guid AccountId { get; set; }
    public Guid? LedgerEntryId { get; set; }
    public decimal Expected { get; set; }
    public decimal Actual { get; set; }
    public decimal Difference => Actual - Expected;
}

public class ReconciliationRunDto
{
    public Guid Id { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public string Trigger { get; set; } = default!;
    public int AccountsChecked { get; set; }
    public int LedgerEntriesChecked { get; set; }
    public int BalanceMismatchCount { get; set; }
    public int ChainBreakCount { get; set; }

    /// <summary>Düzeltme kaydıyla açıklanmış eski kopukluklar.</summary>
    public int AcknowledgedChainBreakCount { get; set; }
    public bool IsClean { get; set; }
    public List<ReconciliationIssueDto> Issues { get; set; } = new();
}

public class CreateLedgerAdjustmentDto
{
    public Guid AccountId { get; set; }

    /// <summary>Farkın sebebi (10-500 karakter).</summary>
    public string Reason { get; set; } = default!;

    /// <summary>Mutabakatta görülen BALANCE_MISMATCH farkı (Actual - Expected); yoksa 0.</summary>
    public decimal ExpectedDifference { get; set; }

    /// <summary>Mutabakatta bu hesap için görülen LEDGER_CHAIN_BREAK sayısı.</summary>
    public int ExpectedChainBreakCount { get; set; }
}

public class LedgerAdjustmentDto
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public string Reason { get; set; } = default!;
    public decimal Difference { get; set; }
    public Guid? LedgerEntryId { get; set; }
    public int AcknowledgedChainBreakCount { get; set; }
    public DateTime CreationTime { get; set; }
    public Guid? CreatorId { get; set; }
}

public interface IReconciliationAppService : IApplicationService
{
    /// <summary>Mutabakatı hemen çalıştırır.</summary>
    Task<ReconciliationRunDto> RunAsync();

    /// <summary>Son çalışmanın sonucu (yoksa null).</summary>
    Task<ReconciliationRunDto?> GetLastAsync();

    /// <summary>Bir hesabın açıklanmış farkını kapatır. Bakiye ve eski kayıtlar değişmez.</summary>
    Task<LedgerAdjustmentDto> CreateAdjustmentAsync(CreateLedgerAdjustmentDto input);

    /// <summary>Düzeltme kayıtları, yeniden eskiye (en fazla 100).</summary>
    Task<List<LedgerAdjustmentDto>> GetAdjustmentsAsync(Guid? accountId = null);
}
