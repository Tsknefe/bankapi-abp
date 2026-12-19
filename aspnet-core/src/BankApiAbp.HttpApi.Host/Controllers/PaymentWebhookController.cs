using System.IO;
using System.Text;
using System.Threading.Tasks;
using BankApiAbp.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc;

namespace BankApiAbp.Controllers;

/// <summary>
/// Ödeme sağlayıcısının çağırdığı uç nokta. Kullanıcı oturumu yoktur; kimlik doğrulama
/// <c>X-Bank-Signature</c> başlığındaki HMAC imzasıyla yapılır. İmza ham gövde üzerinden
/// hesaplandığı için gövde model binding'e bırakılmadan olduğu gibi okunur.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/payments/webhooks")]
public class PaymentWebhookController : AbpControllerBase
{
    private readonly PaymentWebhookProcessor _processor;

    public PaymentWebhookController(PaymentWebhookProcessor processor)
    {
        _processor = processor;
    }

    [HttpPost("{provider}")]
    [RequestSizeLimit(PaymentWebhookProcessor.MaxBodyBytes)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ReceiveAsync([FromRoute] string provider)
    {
        string body;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(HttpContext.RequestAborted);
        }

        var result = await _processor.HandleAsync(
            provider,
            body,
            Request.Headers[PaymentWebhookSignature.HeaderName]);

        return result.Status switch
        {
            PaymentWebhookStatus.Unauthorized => Unauthorized(),
            PaymentWebhookStatus.BadRequest => BadRequest(new { outcome = result.Outcome, detail = result.Detail }),
            // Sağlayıcı 2xx görünce tekrar göndermeyi bırakır. Reddedilen/incelemeye düşen
            // olaylar da kayıt altına alındığı için 200 döner.
            _ => Ok(new { outcome = result.Outcome, detail = result.Detail })
        };
    }
}
