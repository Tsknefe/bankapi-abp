using System;
using System.Collections.Generic;

namespace BankApiAbp.Payments;

/// <summary>appsettings.json içindeki "PaymentWebhooks" bölümü.</summary>
public class PaymentWebhookOptions
{
    public const string SectionName = "PaymentWebhooks";

    /// <summary>Yeni yükleme taleplerinin yönlendirileceği sağlayıcı.</summary>
    public string DefaultProvider { get; set; } = "demo";

    /// <summary>İmzadaki zaman damgasının kabul edilen en fazla sapması (saniye).</summary>
    public int ToleranceSeconds { get; set; } = 300;

    public Dictionary<string, PaymentProviderOptions> Providers { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public class PaymentProviderOptions
{
    /// <summary>Sağlayıcıyla paylaşılan HMAC anahtarı.</summary>
    public string Secret { get; set; } = string.Empty;
}
