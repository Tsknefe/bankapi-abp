using System;
using System.Linq;
using System.Threading.Tasks;
using BankApiAbp.Banking;
using BankApiAbp.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace BankApiAbp.Payments;

[Authorize(BankingPermissions.Accounts.TopUp)]
public class TopUpAppService : BankApiAbpAppService, ITopUpAppService
{
    public const decimal MaxTopUpAmount = 100_000m;
    public const string DefaultCurrency = "TRY";

    private readonly IRepository<TopUpRequest, Guid> _topUps;
    private readonly IRepository<Account, Guid> _accounts;
    private readonly IRepository<Customer, Guid> _customers;
    private readonly PaymentWebhookOptions _options;

    public TopUpAppService(
        IRepository<TopUpRequest, Guid> topUps,
        IRepository<Account, Guid> accounts,
        IRepository<Customer, Guid> customers,
        IOptions<PaymentWebhookOptions> options)
    {
        _topUps = topUps;
        _accounts = accounts;
        _customers = customers;
        _options = options.Value;
    }

    public async Task<TopUpDto> CreateAsync(CreateTopUpDto input)
    {
        var userId = CurrentUser.Id ?? throw new AbpAuthorizationException();

        if (input.Amount <= 0 || input.Amount > MaxTopUpAmount || decimal.Round(input.Amount, 2) != input.Amount)
            throw new BusinessException("TOPUP_AMOUNT_INVALID");

        var provider = _options.DefaultProvider;
        if (string.IsNullOrWhiteSpace(provider) ||
            !_options.Providers.TryGetValue(provider, out var providerOptions) ||
            string.IsNullOrWhiteSpace(providerOptions.Secret))
        {
            throw new BusinessException("TOPUP_PROVIDER_UNKNOWN");
        }

        var account = await GetOwnedAccountAsync(input.AccountId, userId);

        if (!account.IsActive)
            throw new BusinessException("TOPUP_ACCOUNT_NOT_ACTIVE");

        var topUp = new TopUpRequest(
            GuidGenerator.Create(),
            userId,
            account.Id,
            input.Amount,
            DefaultCurrency,
            provider);

        await _topUps.InsertAsync(topUp, autoSave: true);

        return ToDto(topUp);
    }

    public async Task<TopUpDto> GetAsync(Guid id)
    {
        var userId = CurrentUser.Id ?? throw new AbpAuthorizationException();

        var topUp = await _topUps.FindAsync(id);
        if (topUp == null || topUp.UserId != userId)
            throw new EntityNotFoundException(typeof(TopUpRequest), id);

        return ToDto(topUp);
    }

    private async Task<Account> GetOwnedAccountAsync(Guid accountId, Guid userId)
    {
        var accountsQ = await _accounts.GetQueryableAsync();
        var customersQ = await _customers.GetQueryableAsync();

        var account = await AsyncExecuter.FirstOrDefaultAsync(
            from a in accountsQ
            join c in customersQ on a.CustomerId equals c.Id
            where a.Id == accountId && c.UserId == userId
            select a);

        return account ?? throw new AbpAuthorizationException("Bu hesap size ait değil.");
    }

    internal static TopUpDto ToDto(TopUpRequest x) => new()
    {
        Id = x.Id,
        AccountId = x.AccountId,
        Amount = x.Amount,
        Currency = x.Currency,
        Provider = x.Provider,
        Status = x.Status,
        ProviderPaymentId = x.ProviderPaymentId,
        TransactionId = x.TransactionId,
        FailureReason = x.FailureReason,
        CreationTime = x.CreationTime,
        CompletedAt = x.CompletedAt
    };
}
