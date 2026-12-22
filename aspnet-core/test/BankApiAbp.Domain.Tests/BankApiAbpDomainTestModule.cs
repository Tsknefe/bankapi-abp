using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;

namespace BankApiAbp;

[DependsOn(
    typeof(BankApiAbpDomainModule),
    typeof(BankApiAbpTestBaseModule)
)]
public class BankApiAbpDomainTestModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        // appsettings'i olmayan test projesi için geliştirme kart anahtarları.
        context.Services.PostConfigure<BankApiAbp.Cards.Security.CardSecurityOptions>(options =>
        {
            if (string.IsNullOrEmpty(options.EncryptionKey))
                options.EncryptionKey = BankApiAbp.Cards.Security.CardSecurityOptions.DevelopmentEncryptionKey;
            if (string.IsNullOrEmpty(options.HashKey))
                options.HashKey = BankApiAbp.Cards.Security.CardSecurityOptions.DevelopmentHashKey;
        });
    }
}
