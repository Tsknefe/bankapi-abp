using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BankApiAbp.Banking;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace BankApiAbp.Reconciliation;

[Authorize(BankingPermissions.Reconciliation.Run)]
public class ReconciliationAppService : BankApiAbpAppService, IReconciliationAppService
{
    private readonly LedgerReconciliationService _service;
    private readonly IRepository<ReconciliationRun, Guid> _runs;
    private readonly LedgerAdjustmentService _adjustmentService;
    private readonly IRepository<LedgerAdjustment, Guid> _adjustments;

    public ReconciliationAppService(
        LedgerReconciliationService service,
        IRepository<ReconciliationRun, Guid> runs,
        LedgerAdjustmentService adjustmentService,
        IRepository<LedgerAdjustment, Guid> adjustments)
    {
        _adjustmentService = adjustmentService;
        _adjustments = adjustments;
        _service = service;
        _runs = runs;
    }

    public Task<ReconciliationRunDto> RunAsync()
        => _service.RunAsync("manual:" + (CurrentUser.UserName ?? CurrentUser.Id?.ToString() ?? "unknown"));

    public async Task<ReconciliationRunDto?> GetLastAsync()
    {
        var query = await _runs.GetQueryableAsync();
        var last = await AsyncExecuter.FirstOrDefaultAsync(query.OrderByDescending(x => x.StartedAt));

        if (last == null)
            return null;

        var issues = string.IsNullOrEmpty(last.IssuesJson)
            ? new List<ReconciliationIssueDto>()
            : JsonSerializer.Deserialize<List<ReconciliationIssueDto>>(last.IssuesJson) ?? new();

        return LedgerReconciliationService.ToDto(last, issues);
    }

    // Servis kendi unit of work'ünü yönetir; kilit beklenirken veritabanı bağlantısı tutulmaz.
    [UnitOfWork(IsDisabled = true)]
    [Authorize(BankingPermissions.Reconciliation.Adjust)]
    public virtual async Task<LedgerAdjustmentDto> CreateAdjustmentAsync(CreateLedgerAdjustmentDto input)
        => ToDto(await _adjustmentService.CreateAsync(
            input.AccountId, input.Reason, input.ExpectedDifference, input.ExpectedChainBreakCount));

    public async Task<List<LedgerAdjustmentDto>> GetAdjustmentsAsync(Guid? accountId = null)
    {
        var query = await _adjustments.GetQueryableAsync();
        if (accountId.HasValue)
            query = query.Where(x => x.AccountId == accountId.Value);

        var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.CreationTime).Take(100));
        return items.Select(ToDto).ToList();
    }

    private static LedgerAdjustmentDto ToDto(LedgerAdjustment x) => new()
    {
        Id = x.Id,
        AccountId = x.AccountId,
        Reason = x.Reason,
        Difference = x.Difference,
        LedgerEntryId = x.LedgerEntryId,
        AcknowledgedChainBreakCount = x.AcknowledgedChainBreakCount,
        CreationTime = x.CreationTime,
        CreatorId = x.CreatorId
    };
}
