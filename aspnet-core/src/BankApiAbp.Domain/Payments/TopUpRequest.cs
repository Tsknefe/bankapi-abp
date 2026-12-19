using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;

namespace BankApiAbp.Payments;

public static class TopUpStatus
{
    public const string Pending = "Pending";
    public const string Completed = "Completed";
    public const string Failed = "Failed";

    // Para sağlayıcıda tahsil edildi ama otomatik olarak hesaba yazılamadı
    // (tutar uyuşmazlığı, hesap kapalı vb.). Bir personelin incelemesi gerekir.
    public const string NeedsReview = "NeedsReview";
}

/// <summary>
/// Kullanıcının başlattığı bakiye yükleme talebi. Para, ödeme sağlayıcısının
/// imzalı webhook'u gelene kadar hesaba yazılmaz; webhook bu kaydın Id'sine referans verir.
/// </summary>
public class TopUpRequest : FullAuditedAggregateRoot<Guid>
{
    public Guid UserId { get; private set; }
    public Guid AccountId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = default!;
    public string Provider { get; private set; } = default!;
    public string Status { get; private set; } = default!;
    public string? ProviderPaymentId { get; private set; }
    public Guid? TransactionId { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string? FailureReason { get; private set; }

    private TopUpRequest() { }

    public TopUpRequest(Guid id, Guid userId, Guid accountId, decimal amount, string currency, string provider)
        : base(id)
    {
        if (amount <= 0)
            throw new ArgumentException("Amount must be > 0", nameof(amount));

        UserId = userId;
        AccountId = accountId;
        Amount = amount;
        Currency = Check.NotNullOrWhiteSpace(currency, nameof(currency), maxLength: 3);
        Provider = Check.NotNullOrWhiteSpace(provider, nameof(provider), maxLength: 64);
        Status = TopUpStatus.Pending;
    }

    public bool IsPending => Status == TopUpStatus.Pending;

    public void Complete(string providerPaymentId, Guid transactionId, DateTime now)
    {
        EnsurePending();
        ProviderPaymentId = providerPaymentId;
        TransactionId = transactionId;
        CompletedAt = now;
        Status = TopUpStatus.Completed;
    }

    public void Fail(string? providerPaymentId, string reason, DateTime now)
    {
        EnsurePending();
        ProviderPaymentId = providerPaymentId;
        FailureReason = reason;
        CompletedAt = now;
        Status = TopUpStatus.Failed;
    }

    public void MarkNeedsReview(string? providerPaymentId, string reason, DateTime now)
    {
        EnsurePending();
        ProviderPaymentId = providerPaymentId;
        FailureReason = reason;
        CompletedAt = now;
        Status = TopUpStatus.NeedsReview;
    }

    private void EnsurePending()
    {
        if (!IsPending)
            throw new InvalidOperationException($"Top-up is already {Status}.");
    }
}
