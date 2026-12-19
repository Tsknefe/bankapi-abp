using System;
using Volo.Abp.Domain.Entities;

namespace BankApiAbp.Payments;

/// <summary>
/// Alınan her webhook olayının kaydı. (Provider, ProviderEventId) benzersizdir:
/// sağlayıcı aynı olayı tekrar gönderse bile para yalnızca bir kez hareket eder.
/// </summary>
public class PaymentWebhookEvent : Entity<Guid>
{
    public string Provider { get; private set; } = default!;
    public string ProviderEventId { get; private set; } = default!;
    public string EventType { get; private set; } = default!;
    public string PayloadHash { get; private set; } = default!;
    public Guid? TopUpId { get; private set; }
    public string Outcome { get; private set; } = default!;
    public string? Detail { get; private set; }
    public DateTime ReceivedAt { get; private set; }

    private PaymentWebhookEvent() { }

    public PaymentWebhookEvent(
        Guid id,
        string provider,
        string providerEventId,
        string eventType,
        string payloadHash,
        Guid? topUpId,
        DateTime receivedAt)
        : base(id)
    {
        Provider = provider;
        ProviderEventId = providerEventId;
        EventType = eventType;
        PayloadHash = payloadHash;
        TopUpId = topUpId;
        ReceivedAt = receivedAt;
        Outcome = "Received";
    }

    public void SetOutcome(string outcome, string? detail = null)
    {
        Outcome = outcome;
        Detail = detail is { Length: > 256 } ? detail[..256] : detail;
    }
}
