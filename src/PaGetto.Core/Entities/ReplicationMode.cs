namespace PaGetto.Core.Entities;

/// <summary>
/// The direction in which a feed is replicated with a feed on another server. The values are
/// stored in the database.
/// </summary>
public enum ReplicationMode
{
    /// <summary>
    /// The feed follows the other server's feed.
    /// </summary>
    Pull = 0,

    /// <summary>
    /// The feed sends its changes to the other server's feed.
    /// </summary>
    Push = 1,
}
