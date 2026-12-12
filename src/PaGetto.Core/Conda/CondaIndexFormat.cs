namespace PaGetto.Core.Conda;

/// <summary>
/// The forms of a subdir's index a channel serves.
/// </summary>
public enum CondaIndexFormat
{
    /// <summary>
    /// <c>repodata.json</c>.
    /// </summary>
    Json,

    /// <summary>
    /// <c>repodata.json.zst</c>, which conda, mamba and pixi ask for first.
    /// </summary>
    Zstd,

    /// <summary>
    /// <c>repodata.json.bz2</c>.
    /// </summary>
    Bzip2,
}
