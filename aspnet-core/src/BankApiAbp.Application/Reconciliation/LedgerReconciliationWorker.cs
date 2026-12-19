using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Volo.Abp.DistributedLocking;

namespace BankApiAbp.Reconciliation;

/// <summary>
/// Mutabakatı düzenli aralıklarla çalıştırır. Birden fazla uygulama örneği varsa dağıtık kilit
/// sayesinde aynı anda yalnızca biri çalıştırır.
/// Ayarlar: Reconciliation:Enabled, Reconciliation:IntervalMinutes, Reconciliation:InitialDelaySeconds.
/// </summary>
public class LedgerReconciliationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LedgerReconciliationWorker> _logger;

    public LedgerReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<LedgerReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("Reconciliation:Enabled", true))
        {
            _logger.LogInformation("Ledger reconciliation worker is disabled.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _configuration.GetValue("Reconciliation:IntervalMinutes", 60)));
        var initialDelay = TimeSpan.FromSeconds(Math.Max(0, _configuration.GetValue("Reconciliation:InitialDelaySeconds", 60)));

        try
        {
            await Task.Delay(initialDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(interval);

        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ledger reconciliation run failed.");
            }
        }
        while (await WaitNextAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitNextAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();

        var distributedLock = scope.ServiceProvider.GetRequiredService<IAbpDistributedLock>();
        await using var handle = await distributedLock.TryAcquireAsync("reconciliation:ledger", TimeSpan.Zero, ct);

        if (handle == null)
        {
            _logger.LogDebug("Ledger reconciliation skipped: another instance is running it.");
            return;
        }

        var service = scope.ServiceProvider.GetRequiredService<LedgerReconciliationService>();
        await service.RunAsync("scheduled", ct);
    }
}
