namespace PaGetto.Core.Transfer;

public enum VersionImportResult
{
    Added,
    Updated,
    Unchanged,

    /// <summary>
    /// The feed has the version with other content, which was kept.
    /// </summary>
    Conflict,
}
