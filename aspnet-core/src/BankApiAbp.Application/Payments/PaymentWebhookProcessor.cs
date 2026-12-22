using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using BankApiAbp.Banking;
using BankApiAbp.Banking.Caching;
using BankApiAbp.Banking.Infrastructure;
using BankApiAbp.Entities;
using BankApiAbp.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace BankApiAbp.Payments;

public enum PaymentWebhookStatus
{
    Accepted,
    Unauthorized,
    BadRequest
}

public record PaymentWebhookResult(PaymentWebhookStatus Status, string Outcome, string? Detail = null)
{
    public static PaymentWebhookResult Unauthorized() => new(PaymentWebhookStatus.Unauthorized, "Unauthorized");
    public static PaymentWebhookResult BadRequest(string detail) => new(PaymentWebhookStatus.BadRequest, "BadRequest", detail);
    public static PaymentWebhookResult Accepted(string outcome, string? detail = null) => new(PaymentWebhookStatus.Accepted, outcome, detail);
}

public static class PaymentWebhookOutcomes
{
    public const string Credited = "Credited";
    public const string Failed = "Failed";
    public const string Duplicate = "Duplicate";
    public const string Ignored = "Ignored";
    public const string NeedsReview = "NeedsReview";
    public const string Rejected = "Rejected";
}

/// <summary>
/// Ödeme sağlayıcısından gelen webhook'u doğrular ve işler.
///
/// Güvenlik ve doğruluk kuralları:
/// 1. İmza (HMAC-SHA256) ve zaman damgası doğrulanmadan hiçbir şey yapılmaz.
/// 2. (Provider, EventId) benzersiz index ile korunur; aynı olay tekrar gelirse para hareket etmez.
/// 3. Para yalnızca daha önce oluşturulmuş, Pending durumdaki bir yükleme talebine yazılır;
///    tutar ve para birimi talepteki ile birebir aynı olmalıdır.
/// 4. Olay kaydı, bakiye değişikliği ve talep durumu tek transaction içinde yazılır.
/// </summary>
public class PaymentWebhookProcessor : ITransientDependency
{
    public const string MeterName = "BankApiAbp.Payments";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> WebhookCounter =
        Meter.CreateCounter<long>("payments_webhook_total", description: "Alınan ödeme webhook'ları (outcome etiketiyle)");
    private static readonly Counter<decimal> CreditedAmount =
        Meter.CreateCounter<decimal>("payments_topup_credited_amount", description: "Webhook ile hesaplara yazılan toplam tutar");

    public const int MaxBodyBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly PaymentWebhookOptions _options;
    private readonly IUnitOfWorkManager _uowManager;
    private readonly IRepository<PaymentWebhookEvent, Guid> _events;
    private readonly IRepository<Account, Guid> _accounts;
    private readonly IRepository<Transaction, Guid> _transactions;
    private readonly IRepository<LedgerEntry, Guid> _ledger;
    private readonly RowLockHelper _rowLock;
    private readonly IBankingCacheManager _cache;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<PaymentWebhookProcessor> _logger;

    public PaymentWebhookProcessor(
        IOptions<PaymentWebhookOptions> options,
        IUnitOfWorkManager uowManager,
        IRepository<PaymentWebhookEvent, Guid> events,
        IRepository<Account, Guid> accounts,
        IRepository<Transaction, Guid> transactions,
        IRepository<LedgerEntry, Guid> ledger,
        RowLockHelper rowLock,
        IBankingCacheManager cache,
        IGuidGenerator guids,
        IClock clock,
        ILogger<PaymentWebhookProcessor> logger)
    {
        _options = options.Value;
        _uowManager = uowManager;
        _events = events;
        _accounts = accounts;
        _transactions = transactions;
        _ledger = ledger;
        _rowLock = rowLock;
        _cache = cache;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    public async Task<PaymentWebhookResult> HandleAsync(string provider, string rawBody, string? signatureHeader)
    {
        var result = await HandleCoreAsync(provider, rawBody, signatureHeader);

        WebhookCounter.Add(1,
            new KeyValuePair<string, object?>("provider", provider),
            new KeyValuePair<string, object?>("outcome", result.Outcome));

        return result;
    }

    private async Task<PaymentWebhookResult> HandleCoreAsync(string provider, string rawBody, string? signatureHeader)
    {
        // 1) İmza. Bilinmeyen sağlayıcı ile hatalı imza aynı yanıtı alır; dışarıya bilgi sızdırılmaz.
        if (!_options.Providers.TryGetValue(provider, out var providerOptions) ||
            !PaymentWebhookSignature.Verify(
                providerOptions.Secret,
                signatureHeader,
                rawBody,
                DateTimeOffset.UtcNow,
                TimeSpan.FromSeconds(_options.ToleranceSeconds)))
        {
            _logger.LogWarning("Payment webhook rejected: invalid signature. Provider={Provider}", provider);
            return PaymentWebhookResult.Unauthorized();
        }

        // 2) Gövde.
        PaymentWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(rawBody, JsonOptions);
        }
        catch (JsonException)
        {
            return PaymentWebhookResult.BadRequest("Invalid JSON.");
        }

        var validationError = payload?.Validate();
        if (payload == null || validationError != null)
            return PaymentWebhookResult.BadRequest(validationError ?? "Empty payload.");

        // 3) İşleme.
        try
        {
            return await ProcessAsync(provider, payload, rawBody);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Aynı olay paralel olarak iki kez geldi; diğeri işledi.
            return PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Duplicate);
        }
    }

    private async Task<PaymentWebhookResult> ProcessAsync(string provider, PaymentWebhookPayload payload, string rawBody)
    {
        Guid? creditedUserId = null;
        Guid? creditedAccountId = null;
        PaymentWebhookResult result;

        using (var uow = _uowManager.Begin(requiresNew: true, isTransactional: true))
        {
            // Olay kaydı ilk iş olarak eklenir. Aynı (Provider, EventId) zaten varsa
            // benzersiz index ihlali transaction'ı geri alır ve "Duplicate" döner.
            var existing = await _events.FirstOrDefaultAsync(x =>
                x.Provider == provider && x.ProviderEventId == payload.EventId);

            if (existing != null)
            {
                await uow.CompleteAsync();
                return PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Duplicate);
            }

            var evt = new PaymentWebhookEvent(
                _guids.Create(),
                provider,
                payload.EventId!,
                payload.Type!,
                Sha256Hex(rawBody),
                payload.TopUpId,
                _clock.Now);

            await _events.InsertAsync(evt, autoSave: true);

            switch (payload.Type)
            {
                case PaymentWebhookPayload.TypeSucceeded:
                    (result, creditedUserId, creditedAccountId) = await HandleSucceededAsync(provider, payload);
                    break;
                case PaymentWebhookPayload.TypeFailed:
                    result = await HandleFailedAsync(provider, payload);
                    break;
                default:
                    result = PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Ignored, "Unsupported event type.");
                    break;
            }

            evt.SetOutcome(result.Outcome, result.Detail);
            await _events.UpdateAsync(evt, autoSave: true);

            await uow.CompleteAsync();
        }

        if (creditedUserId.HasValue && creditedAccountId.HasValue)
            await _cache.InvalidateAccountReadModelsAsync(creditedUserId.Value, creditedAccountId.Value);

        _logger.LogInformation(
            "Payment webhook handled. Provider={Provider}, EventId={EventId}, Type={Type}, TopUpId={TopUpId}, Outcome={Outcome}, Detail={Detail}",
            provider, payload.EventId, payload.Type, payload.TopUpId, result.Outcome, result.Detail);

        return result;
    }

    private async Task<(PaymentWebhookResult Result, Guid? UserId, Guid? AccountId)> HandleSucceededAsync(string provider, PaymentWebhookPayload payload)
    {
        // Talep satırı kilitlenir: aynı talep için farklı EventId'li iki "succeeded"
        // olayı aynı anda gelse bile yalnızca biri Pending durumunu görür.
        var topUp = await _rowLock.LockTopUpForUpdateAsync(payload.TopUpId!.Value);

        if (topUp == null || !string.Equals(topUp.Provider, provider, StringComparison.OrdinalIgnoreCase))
            return (PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Rejected, "Unknown top-up."), null, null);

        if (!topUp.IsPending)
            return (PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Ignored, $"Top-up already {topUp.Status}."), null, null);

        var now = _clock.Now;

        if (payload.Amount != topUp.Amount ||
            !string.Equals(payload.Currency, topUp.Currency, StringComparison.OrdinalIgnoreCase))
        {
            var detail = $"Amount/currency mismatch: expected {topUp.Amount.ToString(CultureInfo.InvariantCulture)} {topUp.Currency}, " +
                         $"got {payload.Amount.ToString(CultureInfo.InvariantCulture)} {payload.Currency}.";
            topUp.MarkNeedsReview(payload.PaymentId, detail, now);
            return (PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.NeedsReview, detail), null, null);
        }

        var account = await _rowLock.LockAccountForUpdateAsync(topUp.AccountId);

        if (!account.IsActive)
        {
            // Para sağlayıcıda tahsil edildi ama hesap artık aktif değil: iade ya da
            // başka hesaba yönlendirme kararı personelindir.
            topUp.MarkNeedsReview(payload.PaymentId, "Account is not active.", now);
            return (PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.NeedsReview, "Account is not active."), null, null);
        }

        account.Deposit(topUp.Amount);
        await _accounts.UpdateAsync(account, autoSave: true);

        var description = Truncate($"Top-up {provider} {payload.PaymentId}", 100);
        var txId = _guids.Create();

        await _transactions.InsertAsync(new Transaction(
            txId,
            TransactionType.Deposit,
            topUp.Amount,
            description,
            account.Id,
            null,
            null), autoSave: true);

        await _ledger.InsertAsync(new LedgerEntry(
            _guids.Create(),
            txId,
            account.Id,
            LedgerDirection.Credit,
            topUp.Amount,
            account.Balance,
            description), autoSave: true);

        topUp.Complete(payload.PaymentId!, txId, now);

        CreditedAmount.Add(topUp.Amount, new KeyValuePair<string, object?>("provider", provider));

        return (PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Credited), topUp.UserId, account.Id);
    }

    private async Task<PaymentWebhookResult> HandleFailedAsync(string provider, PaymentWebhookPayload payload)
    {
        var topUp = await _rowLock.LockTopUpForUpdateAsync(payload.TopUpId!.Value);

        if (topUp == null || !string.Equals(topUp.Provider, provider, StringComparison.OrdinalIgnoreCase))
            return PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Rejected, "Unknown top-up.");

        if (!topUp.IsPending)
            return PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Ignored, $"Top-up already {topUp.Status}.");

        topUp.Fail(payload.PaymentId, Truncate(payload.FailureReason ?? "Payment failed at provider.", 256), _clock.Now);
        return PaymentWebhookResult.Accepted(PaymentWebhookOutcomes.Failed);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool IsUniqueViolation(DbUpdateException ex)
        => ex.InnerException is PostgresException pg && pg.SqlState == PostgresErrorCodes.UniqueViolation;
}

public class PaymentWebhookPayload
{
    public const string TypeSucceeded = "payment.succeeded";
    public const string TypeFailed = "payment.failed";

    public string? EventId { get; set; }
    public string? Type { get; set; }
    public Guid? TopUpId { get; set; }
    public string? PaymentId { get; set; }
    public decimal Amount { get; set; }
    public string? Currency { get; set; }
    public string? FailureReason { get; set; }

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(EventId) || EventId.Length > 128)
            return "eventId is required (max 128 characters).";

        if (string.IsNullOrWhiteSpace(Type) || Type.Length > 64)
            return "type is required.";

        if (Type is TypeSucceeded or TypeFailed)
        {
            if (TopUpId is null || TopUpId == Guid.Empty)
                return "topUpId is required.";

            if (string.IsNullOrWhiteSpace(PaymentId) || PaymentId.Length > 128)
                return "paymentId is required (max 128 characters).";
        }

        if (Type == TypeSucceeded && (Amount <= 0 || string.IsNullOrWhiteSpace(Currency)))
            return "amount and currency are required.";

        return null;
    }
}
