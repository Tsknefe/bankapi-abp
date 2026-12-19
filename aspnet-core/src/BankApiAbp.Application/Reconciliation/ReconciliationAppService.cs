using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BankApiAbp.Banking;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Domain.Repositories;

namespace BankApiAbp.Reconciliation;

[Authorize(BankingPermissions.Reconciliation.Run)]
public class ReconciliationAppService : BankApiAbpAppService, IReconciliationAppService
{
    private readonly LedgerReconciliationService _service;
    private readonly IRepository<ReconciliationRun, Guid> _runs;

    public ReconciliationAppService(
        LedgerReconciliationService service,
        IRepository<ReconciliationRun, Guid> runs)
    {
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
}
