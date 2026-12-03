using System;
using System.Collections.Generic;
using System.Linq;
using PaGetto.Core.Extensions;

namespace PaGetto.Core.Webhooks;

/// <summary>
/// The latest changes the <see cref="WebhookDeliveryService"/> could not send, for
/// <c>/Admin/BackgroundJobs</c>, which sends them again through the <see cref="WebhookQueue"/>.
/// Singleton, in memory: each replica keeps the failures of its own deliveries since its start.
/// </summary>
public class WebhookDeliveryFailures
{
    /// <summary>
    /// The most failures kept; the oldest are forgotten.
    /// </summary>
    public const int Capacity = 100;

    private readonly SystemTime _time;
    private readonly LinkedList<FailedWebhookDelivery> _failures = new();

    public WebhookDeliveryFailures(SystemTime time)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    public void Add(WebhookEvent change, string url, string error)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_failures)
        {
            _failures.AddFirst(new FailedWebhookDelivery(Guid.NewGuid(), change, url, error, _time.UtcNow));
            if (_failures.Count > Capacity)
            {
                _failures.RemoveLast();
            }
        }
    }

    /// <summary>
    /// The failures, newest first.
    /// </summary>
    public IReadOnlyList<FailedWebhookDelivery> List()
    {
        lock (_failures)
        {
            return _failures.ToList();
        }
    }

    /// <summary>
    /// Forgets a failure, to send its change again.
    /// </summary>
    /// <returns>The failure, or null if there is none with that id.</returns>
    public FailedWebhookDelivery Remove(Guid id)
    {
        lock (_failures)
        {
            var failure = _failures.FirstOrDefault(f => f.Id == id);
            if (failure != null)
            {
                _failures.Remove(failure);
            }

            return failure;
        }
    }
}
