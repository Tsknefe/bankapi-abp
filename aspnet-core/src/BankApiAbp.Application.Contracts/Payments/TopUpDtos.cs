using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace BankApiAbp.Payments;

public class CreateTopUpDto
{
    [Required]
    public Guid AccountId { get; set; }

    public decimal Amount { get; set; }
}

public class TopUpDto
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = default!;
    public string Provider { get; set; } = default!;
    public string Status { get; set; } = default!;
    public string? ProviderPaymentId { get; set; }
    public Guid? TransactionId { get; set; }
    public string? FailureReason { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime? CompletedAt { get; set; }
}

/// <summary>
/// Bakiye yükleme talepleri. Talep oluşturmak parayı hesaba yazmaz;
/// para yalnızca ödeme sağlayıcısının imzalı webhook'u geldiğinde yazılır.
/// </summary>
public interface ITopUpAppService : IApplicationService
{
    Task<TopUpDto> CreateAsync(CreateTopUpDto input);

    Task<TopUpDto> GetAsync(Guid id);
}
