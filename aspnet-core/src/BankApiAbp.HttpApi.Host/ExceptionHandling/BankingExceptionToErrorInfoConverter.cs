using System;
using System.Collections;
using BankApiAbp.Localization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.AspNetCore.ExceptionHandling;
using Volo.Abp.DependencyInjection;
using Volo.Abp.ExceptionHandling;
using Volo.Abp.ExceptionHandling.Localization;
using Volo.Abp.Localization.ExceptionHandling;
using Volo.Abp.Http;

namespace BankApiAbp.ExceptionHandling;

/// <summary>
/// ABP, iş kuralı hatalarında (<see cref="BusinessException"/>) exception'ın kendi mesajını
/// istemciye göndermez; kod "Ad:KOD" biçiminde değilse ve yerelleştirmede karşılığı yoksa
/// genel "An internal error occurred during your request!" metnini basar. Bu, normal bir iş
/// kuralı reddini (örn. yetersiz bakiye) sunucu hatası gibi gösterir.
///
/// Bu dönüştürücü mevcut hata kodlarını değiştirmeden mesajı doldurur. Sıra:
///   1. ABP'nin kendi yerelleştirmesi (değişmedi).
///   2. BankApiAbp yerelleştirmesinde "Error:{kod}" anahtarı. {anahtar} yer tutucuları
///      exception verisiyle doldurulur.
///   3. Exception verisindeki "message" değeri.
///   4. BusinessException'a constructor'da açıkça verilen mesaj.
/// Sadece iş kuralı hataları etkilenir; beklenmeyen hatalar yine genel mesajla döner ve
/// iç ayrıntılar istemciye sızmaz.
/// </summary>
[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(IExceptionToErrorInfoConverter))]
public class BankingExceptionToErrorInfoConverter : DefaultExceptionToErrorInfoConverter
{
    private readonly IStringLocalizer<BankApiAbpResource> _bankingLocalizer;

    public BankingExceptionToErrorInfoConverter(
        IOptions<AbpExceptionHandlingOptions> exceptionHandlingOptions,
        IOptions<AbpExceptionLocalizationOptions> localizationOptions,
        IStringLocalizerFactory stringLocalizerFactory,
        IStringLocalizer<AbpExceptionHandlingResource> stringLocalizer,
        IServiceProvider serviceProvider,
        IStringLocalizer<BankApiAbpResource> bankingLocalizer)
        : base(exceptionHandlingOptions, localizationOptions, stringLocalizerFactory, stringLocalizer, serviceProvider)
    {
        _bankingLocalizer = bankingLocalizer;
    }

    protected override void TryToLocalizeExceptionMessage(Exception exception, RemoteServiceErrorInfo errorInfo)
    {
        base.TryToLocalizeExceptionMessage(exception, errorInfo);

        if (!string.IsNullOrEmpty(errorInfo.Message) || exception is not BusinessException business)
            return;

        if (!string.IsNullOrWhiteSpace(business.Code))
        {
            var localized = _bankingLocalizer["Error:" + business.Code];
            if (!localized.ResourceNotFound)
            {
                errorInfo.Message = ReplacePlaceholders(localized.Value, business.Data);
                return;
            }
        }

        if (business.Data?["message"] is string dataMessage && !string.IsNullOrWhiteSpace(dataMessage))
        {
            errorInfo.Message = dataMessage;
            return;
        }

        if (HasExplicitMessage(business))
            errorInfo.Message = business.Message;
    }

    private static string ReplacePlaceholders(string text, IDictionary? data)
    {
        if (data == null || data.Count == 0)
            return text;

        foreach (DictionaryEntry entry in data)
            text = text.Replace("{" + entry.Key + "}", entry.Value?.ToString());

        return text;
    }

    // BusinessException'a mesaj verilmezse .NET varsayılan "Exception of type ... was thrown."
    // metnini koyar; bu istemciye gösterilmez.
    private static bool HasExplicitMessage(BusinessException exception)
        => !string.IsNullOrWhiteSpace(exception.Message) &&
           !exception.Message.StartsWith("Exception of type", StringComparison.Ordinal);
}
