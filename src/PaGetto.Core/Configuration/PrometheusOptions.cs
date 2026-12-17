namespace PaGetto.Core.Configuration;

public class PrometheusOptions
{
    /// <summary>
    /// Serves the metrics in the Prometheus format at <see cref="Path"/>. Default is false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The path of the scrape endpoint. Default is "/metrics".
    /// </summary>
    public string Path { get; set; } = "/metrics";

    /// <summary>
    /// A separate port that PaGetto also listens on (HTTP) and that the endpoint is then only
    /// served on. Not set: the endpoint is served on every port.
    /// </summary>
    public int? Port { get; set; }

    /// <summary>
    /// The bearer token a scrape must send. Not set: no token is required.
    /// </summary>
    public string Token { get; set; }
}
