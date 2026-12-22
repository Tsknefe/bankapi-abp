using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;

namespace BankApiAbp;

/// <summary>
/// Development/Test dışındaki ortamlarda uygulama, repoya commit'lenmiş geliştirme
/// sırlarıyla ya da eksik ayarlarla açılmaya çalışırsa başlamadan durdurulur.
/// Gerçek değerler ortam değişkenleriyle verilmeli, örneğin:
///   ConnectionStrings__Default, StringEncryption__DefaultPassPhrase,
///   AuthServer__CertificatePassPhrase, RabbitMQ__Connections__Default__Password
/// </summary>
public static class ProductionConfigurationGuard
{
    // appsettings.json içinde repoda duran geliştirme değerleri.
    private const string DevStringEncryptionPassPhrase = "NDa6g77AeFycnY5Z";
    private const string DevDatabasePassword = "Password=bankpass";
    private const string DevWebhookSecret = "local-dev-webhook-secret";

    public static void Validate(IConfiguration configuration)
    {
        var problems = new List<string>();

        var passPhrase = configuration["StringEncryption:DefaultPassPhrase"];
        if (string.IsNullOrWhiteSpace(passPhrase) || passPhrase == DevStringEncryptionPassPhrase)
            problems.Add("StringEncryption:DefaultPassPhrase geliştirme değerinde ya da boş.");

        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString) ||
            connectionString.Contains(DevDatabasePassword, StringComparison.OrdinalIgnoreCase))
            problems.Add("ConnectionStrings:Default geliştirme şifresini içeriyor ya da boş.");

        if (string.IsNullOrWhiteSpace(configuration["AuthServer:CertificatePassPhrase"]))
            problems.Add("AuthServer:CertificatePassPhrase tanımlı değil (openiddict.pfx için gerekli).");

        if (string.IsNullOrWhiteSpace(configuration["AuthServer:Authority"]))
            problems.Add("AuthServer:Authority tanımlı değil.");

        var rabbitUser = configuration["RabbitMQ:Connections:Default:UserName"];
        if (string.Equals(rabbitUser, "guest", StringComparison.OrdinalIgnoreCase))
            problems.Add("RabbitMQ varsayılan 'guest' kullanıcısıyla yapılandırılmış.");

        foreach (var provider in configuration.GetSection("PaymentWebhooks:Providers").GetChildren())
        {
            var secret = provider["Secret"];
            if (string.IsNullOrWhiteSpace(secret) || secret == DevWebhookSecret || secret.Length < 32)
                problems.Add($"PaymentWebhooks:Providers:{provider.Key}:Secret geliştirme değerinde ya da 32 karakterden kısa.");
        }

        if (configuration["CardSecurity:EncryptionKey"] is not { Length: > 0 } cardKey ||
            cardKey == BankApiAbp.Cards.Security.CardSecurityOptions.DevelopmentEncryptionKey)
            problems.Add("CardSecurity:EncryptionKey tanımlı değil ya da geliştirme anahtarı.");

        if (configuration["CardSecurity:HashKey"] is not { Length: > 0 } cardHashKey ||
            cardHashKey == BankApiAbp.Cards.Security.CardSecurityOptions.DevelopmentHashKey)
            problems.Add("CardSecurity:HashKey tanımlı değil ya da geliştirme anahtarı.");

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "Production yapılandırması güvenli değil:" + Environment.NewLine +
                " - " + string.Join(Environment.NewLine + " - ", problems));
        }
    }
}
