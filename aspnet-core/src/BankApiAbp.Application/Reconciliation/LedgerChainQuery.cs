using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BankApiAbp.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BankApiAbp.Reconciliation;

public class LedgerChainBreakRow
{
    public Guid AccountId { get; set; }
    public Guid LedgerEntryId { get; set; }
    public decimal Expected { get; set; }
    public decimal Actual { get; set; }
    public bool Acknowledged { get; set; }
}

public static class LedgerChainQuery
{
    /// <summary>
    /// Önceki kaydın bakiyesi ± kendi tutarı ile tutmayan ledger kayıtları.
    /// Bir kopukluk yalnızca aynı değerlerle bir düzeltme kaydında geçiyorsa "açıklanmış" sayılır.
    /// </summary>
    public static Task<List<LedgerChainBreakRow>> GetBreaksAsync(
        BankApiAbpDbContext db, Guid? accountId = null, CancellationToken ct = default)
    {
        var all = accountId == null;
        var id = accountId ?? Guid.Empty;

        return db.Database.SqlQuery<LedgerChainBreakRow>($@"
            WITH ordered AS (
                SELECT e.""Id"",
                       e.""AccountId"",
                       e.""BalanceAfter"",
                       LAG(e.""BalanceAfter"") OVER w
                         + CASE WHEN e.""Direction"" = 2 THEN e.""Amount"" ELSE -e.""Amount"" END AS ""Expected""
                FROM ""AppLedgerEntries"" e
                WHERE NOT e.""IsDeleted"" AND ({all} OR e.""AccountId"" = {id})
                WINDOW w AS (PARTITION BY e.""AccountId"" ORDER BY e.""CreationTime"", e.""Id"")
            )
            SELECT o.""AccountId"",
                   o.""Id"" AS ""LedgerEntryId"",
                   o.""Expected"",
                   o.""BalanceAfter"" AS ""Actual"",
                   EXISTS (
                       SELECT 1 FROM ""AppLedgerChainBreakAcknowledgements"" k
                       WHERE k.""LedgerEntryId"" = o.""Id""
                         AND k.""Expected"" = o.""Expected""
                         AND k.""Actual"" = o.""BalanceAfter""
                   ) AS ""Acknowledged""
            FROM ordered o
            WHERE o.""Expected"" IS NOT NULL AND o.""Expected"" <> o.""BalanceAfter""
            ORDER BY o.""AccountId""").ToListAsync(ct);
    }
}
