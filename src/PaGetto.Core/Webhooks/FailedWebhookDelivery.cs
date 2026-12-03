using System;

namespace PaGetto.Core.Webhooks;

/// <summary>
/// A change the <see cref="WebhookDeliveryService"/> could not send to its feed's webhook.
/// </summary>
/// <param name="Id">Names the failure for a retry.</param>
/// <param name="Change">The change that was not sent.</param>
/// <param name="Url">The webhook's URL, or null if the feed could not be read.</param>
/// <param name="Error">Why the last attempt failed.</param>
/// <param name="FailedAtUtc">When the delivery gave up.</param>
public record FailedWebhookDelivery(
    Guid Id,
    WebhookEvent Change,
    string Url,
    string Error,
    DateTime FailedAtUtc);
