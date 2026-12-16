namespace PaGetto.Core.Migration;

/// <summary>
/// What an import did with one file of the repository.
/// </summary>
/// <param name="Path">The path below the repository.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Message">Why, unless it was copied or there already.</param>
public sealed record ImportedFile(string Path, ImportOutcome Outcome, string Message = null);

public enum ImportOutcome
{
    /// <summary>
    /// The file is now in the feed.
    /// </summary>
    Copied,

    /// <summary>
    /// The feed had the file, e.g. from an earlier run.
    /// </summary>
    AlreadyThere,

    /// <summary>
    /// The file is not one of a package of the feed's type.
    /// </summary>
    Skipped,

    /// <summary>
    /// The feed has the same version or file with other content, which was kept.
    /// </summary>
    Conflict,

    /// <summary>
    /// The file, or something about its package, could not be copied.
    /// </summary>
    Failed,
}
