using System;

namespace BankApiAbp.Banking.Dtos;

public class CreditCardListItemDto
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    /// <summary>Maskeli kart numarası (yalnızca son 4 hane).</summary>
    public string CardNo { get; set; } = default!;

    /// <summary>Kartı açık numara olmadan tanımlayan rastgele kimlik.</summary>
    public string CardToken { get; set; } = default!;
    public DateTime ExpireAt { get; set; }
    public decimal Limit { get; set; }
    public decimal CurrentDebt { get; set; }
    public bool IsActive { get; set; }
}
