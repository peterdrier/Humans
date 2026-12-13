using Humans.Base.Authorization;
using Humans.Store.Services;
using Humans.Stripe.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Store.Controllers;

/// <summary>
/// Anonymous: authenticated by the Stripe signature. 503 when the webhook secret is unset. Handler exceptions
/// propagate so Stripe retries; idempotency is enforced downstream.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("Store/StripeWebhook")]
internal sealed class StoreStripeWebhookController(
    Service storeService,
    IStripeService stripeService,
    ISystemCallerScope systemCaller,
    ILogger<StoreStripeWebhookController> logger) : ControllerBase
{
    [HttpPost("")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Receive()
    {
        if (!stripeService.IsStoreWebhookConfigured)
        {
            logger.LogWarning("Store Stripe webhook hit while STRIPE_STORE_WEBHOOK_SECRET is unset; rejecting.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        string body;
        using (var reader = new StreamReader(Request.Body))
        {
            body = await reader.ReadToEndAsync();
        }

        var signature = Request.Headers["Stripe-Signature"].ToString();

        var parsed = stripeService.ParseStoreCheckoutEvent(body, signature);
        if (parsed is null)
        {
            return BadRequest();
        }

        using var caller = systemCaller.Enter(nameof(StoreStripeWebhookController));
        await storeService.HandleStripeCheckoutWebhookEventAsync(parsed);

        return Ok();
    }

}


