using System.Text.Json.Serialization;

namespace PaGetto.Web.Authentication;

/// <summary>
/// What an <see cref="OciTokenService"/> token says about its holder.
/// </summary>
public class OciTokenPayload
{
    /// <summary>
    /// The user, or null for an anonymous caller.
    /// </summary>
    [JsonPropertyName("u")]
    public string Username { get; init; }

    /// <summary>
    /// The user's id, or null for an anonymous caller or a user of the <c>Legacy</c> mode.
    /// </summary>
    [JsonPropertyName("id")]
    public string UserId { get; init; }

    /// <summary>
    /// The API key of a caller of the <c>Legacy</c> mode, or null.
    /// </summary>
    [JsonPropertyName("k")]
    public string ApiKey { get; init; }

    [JsonIgnore]
    public bool IsAnonymous => Username == null;
}
