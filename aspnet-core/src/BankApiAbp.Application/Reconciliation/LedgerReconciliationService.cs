using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BankApiAbp.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace BankApiAbp.Reconciliation;

/// <summary>
/// Hesap bakiyelerini ledger ile karşılaştırır. Para hareketi yapan her işlem aynı transaction
/// içinde bakiyeyi günceller ve "BalanceAfter" içeren bir ledger kaydı yazar; bu yüzden:
/// 1. Hesabın bakiyesi, son ledger kaydındaki BalanceAfter'a eşit olmalı (BALANCE_MISMATCH).
/// 2. Her ledger kaydı, önceki kaydın BalanceAfter'ı ± kendi tutarı olmalı (LEDGER_CHAIN_BREAK).
///
/// Açılış bakiyesi ledger'a yazılmadığı için zincir, hesabın ilk kaydından itibaren kontrol edilir.
/// Sorgular REPEATABLE READ altında tek bir anlık görüntü üzerinde çalışır; arada tamamlanan
/// işlemler yanlış alarm üretmez. Bu servis hiçbir veriyi düzeltmez, yalnızca raporlar.
/// </summary>
public class LedgerReconciliationService : ITransientDependency
{
    public const string MeterName = "BankApiAbp.Reconciliation";
    public const int MaxStoredIssues = 100;

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> RunCounter =
        Meter.CreateCounter<long>("ledger_reconciliation_runs_total", description: "Mutabakat çalışmaları (result etiketiyle)");
    private static readonly Histogram<double> RunDurationMs =
        Meter.CreateHistogram<double>("ledger_reconciliation_duration_ms", unit: "ms");

    private static int _lastIssueCount;
    private static readonly ObservableGauge<int> LastIssueGauge =
        Meter.CreateObservableGauge("ledger_reconciliation_last_issue_count", () => _lastIssueCount,
            description: "Son mutabakatta bulunan tutarsızlık sayısı");

    private readonly IUnitOfWorkManager _uowManager;
    private readonly IDbContextProvider<BankApiAbpDbContext> _dbContextProvider;
    private readonly IRepository<ReconciliationRun, Guid> _runs;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<LedgerReconciliationService> _logger;

    public LedgerReconciliationService(
        IUnitOfWorkManager uowManager,
        IDbContextProvider<BankApiAbpDbContext> dbContextProvider,
        IRepository<ReconciliationRun, Guid> runs,
        IGuidGenerator guids,
        IClock clock,
        ILogger<LedgerReconciliationService> logger)
    {
        _uowManager = uowManager;
        _dbContextProvider = dbContextProvider;
        _runs = runs;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ReconciliationRunDto> RunAsync(string trigger, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var startedAt = _clock.Now;

        using var uow = _uowManager.Begin(
            new AbpUnitOfWorkOptions(isTransactional: true, isolationLevel: IsolationLevel.RepeatableRead),
            requiresNew: true);

        var db = await _dbContextProvider.GetDbContextAsync();

        var accountsChecked = await db.Database
            .SqlQuery<int>($@"SELECT COUNT(*)::int AS ""Value"" FROM ""Accounts"" WHERE NOT ""IsDeleted""")
            .SingleAsync(ct);

        var entriesChecked = await db.Database
            .SqlQuery<int>($@"SELECT COUNT(*)::int AS ""Value"" FROM ""AppLedgerEntries"" WHERE NOT ""IsDeleted""")
            .SingleAsync(ct);

        var balanceMismatches = await db.Database.SqlQuery<IssueRow>($@"
            SELECT a.""Id"" AS ""AccountId"",
                   NULL::uuid AS ""LedgerEntryId"",
                   l.""BalanceAfter"" AS ""Expected"",
                   a.""Balance"" AS ""Actual""
            FROM ""Accounts"" a
            JOIN LATERAL (
                SELECT e.""BalanceAfter""
                FROM ""AppLedgerEntries"" e
                WHERE e.""AccountId"" = a.""Id"" AND NOT e.""IsDeleted""
                ORDER BY e.""CreationTime"" DESC, e.""Id"" DESC
                LIMIT 1
            ) l ON TRUE
            WHERE NOT a.""IsDeleted"" AND a.""Balance"" <> l.""BalanceAfter""
            ORDER BY a.""Id""").ToListAsync(ct);

        var chainBreaks = await db.Database.SqlQuery<IssueRow>($@"
            WITH ordered AS (
                SELECT e.""Id"",
                       e.""AccountId"",
                       e.""BalanceAfter"",
                       LAG(e.""BalanceAfter"") OVER w
                         + CASE WHEN e.""Direction"" = 2 THEN e.""Amount"" ELSE -e.""Amount"" END AS ""Expected""
                FROM ""AppLedgerEntries"" e
                WHERE NOT e.""IsDeleted""
                WINDOW w AS (PARTITION BY e.""AccountId"" ORDER BY e.""CreationTime"", e.""Id"")
            )
            SELECT ""AccountId"",
                   ""Id"" AS ""LedgerEntryId"",
                   ""Expected"",
                   ""BalanceAfter"" AS ""Actual""
            FROM ordered
            WHERE ""Expected"" IS NOT NULL AND ""Expected"" <> ""BalanceAfter""
            ORDER BY ""AccountId""").ToListAsync(ct);

        var issues = balanceMismatches
            .Select(x => x.ToDto(ReconciliationIssueTypes.BalanceMismatch))
            .Concat(chainBreaks.Select(x => x.ToDto(ReconciliationIssueTypes.ChainBreak)))
            .ToList();

        var run = new ReconciliationRun(
            _guids.Create(),
            startedAt,
            _clock.Now,
            trigger,
            accountsChecked,
            entriesChecked,
            balanceMismatches.Count,
            chainBreaks.Count,
            issues.Count == 0 ? null : JsonSerializer.Serialize(issues.Take(MaxStoredIssues)));

        await _runs.InsertAsync(run, autoSave: true);
        await uow.CompleteAsync(ct);

        sw.Stop();
        _lastIssueCount = issues.Count;
        RunCounter.Add(1, new KeyValuePair<string, object?>("result", run.IsClean ? "clean" : "issues"));
        RunDurationMs.Record(sw.Elapsed.TotalMilliseconds);

        if (run.IsClean)
        {
            _logger.LogInformation(
                "Ledger reconciliation clean. Accounts={Accounts}, Entries={Entries}, DurationMs={DurationMs}",
                accountsChecked, entriesChecked, sw.ElapsedMilliseconds);
        }
        else
        {
            _logger.LogWarning(
                "Ledger reconciliation found issues. BalanceMismatches={BalanceMismatches}, ChainBreaks={ChainBreaks}, Accounts={Accounts}, Entries={Entries}",
                balanceMismatches.Count, chainBreaks.Count, accountsChecked, entriesChecked);

            foreach (var issue in issues.Take(20))
            {
                _logger.LogWarning(
                    "Reconciliation issue {Type}: AccountId={AccountId}, LedgerEntryId={LedgerEntryId}, Expected={Expected}, Actual={Actual}",
                    issue.Type, issue.AccountId, issue.LedgerEntryId, issue.Expected, issue.Actual);
            }
        }

        return ToDto(run, issues);
    }

    public static ReconciliationRunDto ToDto(ReconciliationRun run, List<ReconciliationIssueDto> issues) => new()
    {
        Id = run.Id,
        StartedAt = run.StartedAt,
        FinishedAt = run.FinishedAt,
        Trigger = run.Trigger,
        AccountsChecked = run.AccountsChecked,
        LedgerEntriesChecked = run.LedgerEntriesChecked,
        BalanceMismatchCount = run.BalanceMismatchCount,
        ChainBreakCount = run.ChainBreakCount,
        IsClean = run.IsClean,
        Issues = issues
    };

    private class IssueRow
    {
        public Guid AccountId { get; set; }
        public Guid? LedgerEntryId { get; set; }
        public decimal Expected { get; set; }
        public decimal Actual { get; set; }

        public ReconciliationIssueDto ToDto(string type) => new()
        {
            Type = type,
            AccountId = AccountId,
            LedgerEntryId = LedgerEntryId,
            Expected = Expected,
            Actual = Actual
        };
    }
}
