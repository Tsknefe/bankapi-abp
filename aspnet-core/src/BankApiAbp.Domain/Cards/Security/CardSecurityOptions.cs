namespace BankApiAbp.Cards.Security;

/// <summary>
/// appsettings: "CardSecurity". İki ayrı 32 baytlık anahtar (base64):
/// EncryptionKey kart numarasını şifrelemek (AES-256-GCM), HashKey aramada kullanılan
/// HMAC-SHA256 parmak izi içindir. Anahtarlar veritabanından ayrı tutulmalıdır; veritabanı
/// sızsa bile kart numaraları okunamaz ve (anahtarsız) tahmin edilemez.
/// </summary>
public class CardSecurityOptions
{
    public const string SectionName = "CardSecurity";

    /// <summary>Repoda bulunan geliştirme anahtarları; production'da reddedilir.</summary>
    public const string DevelopmentEncryptionKey = "ZGV2LW9ubHktY2FyZC1lbmNyeXB0aW9uLWtleS0zMmI=";
    public const string DevelopmentHashKey = "ZGV2LW9ubHktY2FyZC1maW5nZXJwcmludC1rZXktMzI=";

    public string EncryptionKey { get; set; } = string.Empty;
    public string HashKey { get; set; } = string.Empty;
}
