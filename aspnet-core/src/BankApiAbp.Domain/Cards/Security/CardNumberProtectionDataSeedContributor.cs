using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace BankApiAbp.Cards.Security;

/// <summary>
/// Eski sürümde açık saklanan kart numaralarını korumalı alanlara taşır ve açık değeri siler.
/// DbMigrator her çalıştığında tekrar çalışır; taşınacak kart yoksa hiçbir şey yapmaz.
/// </summary>
public class CardNumberProtectionDataSeedContributor : IDataSeedContributor, ITransientDependency
{
    private const int BatchSize = 200;

    private readonly IRepository<DebitCard, Guid> _debitCards;
    private readonly IRepository<CreditCard, Guid> _creditCards;
    private readonly ICardNumberProtector _protector;
    private readonly ILogger<CardNumberProtectionDataSeedContributor> _logger;
    private readonly IAsyncQueryableExecuter _executer;

    public CardNumberProtectionDataSeedContributor(
        IRepository<DebitCard, Guid> debitCards,
        IRepository<CreditCard, Guid> creditCards,
        ICardNumberProtector protector,
        ILogger<CardNumberProtectionDataSeedContributor> logger,
        IAsyncQueryableExecuter executer)
    {
        _executer = executer;
        _debitCards = debitCards;
        _creditCards = creditCards;
        _protector = protector;
        _logger = logger;
    }

    public async Task SeedAsync(DataSeedContext context)
    {
        var debit = 0;
        while (true)
        {
            var batch = await _executer.ToListAsync((await _debitCards.GetQueryableAsync())
                .Where(x => x.LegacyCardNo != null)
                .Take(BatchSize));
            if (batch.Count == 0) break;

            foreach (var card in batch)
                card.ApplyProtectedCardNumber(_protector.Protect(card.LegacyCardNo!));

            await _debitCards.UpdateManyAsync(batch, autoSave: true);
            debit += batch.Count;
        }

        var credit = 0;
        while (true)
        {
            var batch = await _executer.ToListAsync((await _creditCards.GetQueryableAsync())
                .Where(x => x.LegacyCardNo != null)
                .Take(BatchSize));
            if (batch.Count == 0) break;

            foreach (var card in batch)
                card.ApplyProtectedCardNumber(_protector.Protect(card.LegacyCardNo!));

            await _creditCards.UpdateManyAsync(batch, autoSave: true);
            credit += batch.Count;
        }

        if (debit + credit > 0)
        {
            _logger.LogInformation(
                "Card numbers moved to protected storage. DebitCards={DebitCards}, CreditCards={CreditCards}",
                debit, credit);
        }
    }
}
