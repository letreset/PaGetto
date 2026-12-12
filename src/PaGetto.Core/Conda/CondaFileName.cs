using System;

namespace PaGetto.Core.Conda;

/// <summary>
/// The file name of a conda package, <c>{name}-{version}-{build}.conda</c> or <c>.tar.bz2</c>.
/// Versions and build strings have no dashes, so the name is everything before the last two.
/// </summary>
public sealed class CondaFileName
{
    /// <summary>
    /// The extension of packages in the current format: a zip with the metadata and two
    /// zstandard-compressed tarballs.
    /// </summary>
    public const string CondaExtension = ".conda";

    /// <summary>
    /// The extension of packages in the original format: a bzip2-compressed tarball.
    /// </summary>
    public const string TarBz2Extension = ".tar.bz2";

    /// <summary>
    /// The longest file name accepted: with its subdir it names an <see cref="Entities.ArtifactFile"/>,
    /// whose column has 256 characters.
    /// </summary>
    public const int MaxLength = 224;

    private CondaFileName(string fileName, string name, CondaVersion version, string build, bool isCondaFormat)
    {
        FileName = fileName;
        Name = name;
        Version = version;
        Build = build;
        IsCondaFormat = isCondaFormat;
    }

    public string FileName { get; }

    public string Name { get; }

    public CondaVersion Version { get; }

    public string Build { get; }

    /// <summary>
    /// Whether the package is a <c>.conda</c> file rather than a <c>.tar.bz2</c> file.
    /// </summary>
    public bool IsCondaFormat { get; }

    /// <summary>
    /// The file name without its extension, e.g. <c>numpy-2.0.0-py312h1_0</c>.
    /// </summary>
    public string Stem => FileName[..^(IsCondaFormat ? CondaExtension.Length : TarBz2Extension.Length)];

    /// <summary>
    /// The path of a package file in a channel, which names its <see cref="Entities.ArtifactFile"/>.
    /// </summary>
    public static string GetPath(string subdir, string fileName)
    {
        return $"{subdir}/{fileName}";
    }

    public static bool TryParse(string fileName, out CondaFileName parsed)
    {
        parsed = null;

        // The path below the subdir names the stored file.
        if (string.IsNullOrEmpty(fileName) || fileName.Length > MaxLength || fileName.Contains('/'))
        {
            return false;
        }

        bool isCondaFormat;
        string stem;
        if (fileName.EndsWith(CondaExtension, StringComparison.Ordinal))
        {
            isCondaFormat = true;
            stem = fileName[..^CondaExtension.Length];
        }
        else if (fileName.EndsWith(TarBz2Extension, StringComparison.Ordinal))
        {
            isCondaFormat = false;
            stem = fileName[..^TarBz2Extension.Length];
        }
        else
        {
            return false;
        }

        var buildDash = stem.LastIndexOf('-');
        var versionDash = buildDash > 0 ? stem.LastIndexOf('-', buildDash - 1) : -1;
        if (versionDash <= 0)
        {
            return false;
        }

        var name = stem[..versionDash];
        var build = stem[(buildDash + 1)..];
        if (!CondaNames.IsValidName(name)
            || !CondaNames.IsValidBuild(build)
            || !CondaVersion.TryParse(stem[(versionDash + 1)..buildDash], out var version))
        {
            return false;
        }

        parsed = new CondaFileName(fileName, name, version, build, isCondaFormat);
        return true;
    }

    /// <summary>
    /// The package name of a file name, without checking the rest: what a channel index is keyed by.
    /// </summary>
    /// <returns>The name, or null when the file name has fewer than two dashes.</returns>
    public static string GetNameOrNull(string fileName)
    {
        var buildDash = fileName.LastIndexOf('-');
        var versionDash = buildDash > 0 ? fileName.LastIndexOf('-', buildDash - 1) : -1;
        return versionDash > 0 ? fileName[..versionDash] : null;
    }

    /// <summary>
    /// The package name and version of a file name, without checking them.
    /// </summary>
    /// <returns>The name and version joined by a slash, or null when the file name has fewer than two dashes.</returns>
    public static string GetNameAndVersionOrNull(string fileName)
    {
        var buildDash = fileName.LastIndexOf('-');
        var versionDash = buildDash > 0 ? fileName.LastIndexOf('-', buildDash - 1) : -1;
        return versionDash > 0 ? $"{fileName[..versionDash]}/{fileName[(versionDash + 1)..buildDash]}" : null;
    }

    public override string ToString()
    {
        return FileName;
    }
}
