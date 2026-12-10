using System;
using System.Collections.Generic;
using System.Linq;
using PaGetto.Core.Entities;

namespace PaGetto.Core.Conan;

/// <summary>
/// A complete recipe revision of a stored version and the latest revision of each of its binaries,
/// read from the version's files, for the web UI.
/// </summary>
public sealed class ConanRevisionSummary
{
    public string Revision { get; private init; }

    public DateTime TimeUtc { get; private init; }

    /// <summary>
    /// The binaries of the revision, each with its latest revision, newest first.
    /// </summary>
    public IReadOnlyList<ConanBinarySummary> Binaries { get; private init; } = [];

    /// <summary>
    /// The complete recipe revisions of a version, newest first.
    /// </summary>
    /// <param name="files">The files of the version.</param>
    public static IReadOnlyList<ConanRevisionSummary> FromFiles(IEnumerable<ArtifactFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var stored = files
            .Select(f => ConanStoredFile.TryParse(f.FileName, out var s) ? (File: f, Stored: s) : default)
            .Where(f => f.File != null)
            .ToList();

        return stored
            .Where(f => !f.Stored.IsPackageFile && f.Stored.IsManifest)
            .Select(recipe => new ConanRevisionSummary
            {
                Revision = recipe.Stored.RecipeRevision,
                TimeUtc = recipe.File.CreatedAtUtc,
                Binaries = stored
                    .Where(f => f.Stored.IsPackageFile && f.Stored.IsManifest && f.Stored.RecipeRevision == recipe.Stored.RecipeRevision)
                    .GroupBy(f => f.Stored.PackageId)
                    .Select(g => g.OrderByDescending(f => f.File.CreatedAtUtc).First())
                    .Select(manifest =>
                    {
                        var prefix = ConanStoredFile.GetPackageRevisionPrefix(
                            manifest.Stored.RecipeRevision,
                            manifest.Stored.PackageId,
                            manifest.Stored.PackageRevision);

                        return new ConanBinarySummary
                        {
                            PackageId = manifest.Stored.PackageId,
                            PackageRevision = manifest.Stored.PackageRevision,
                            TimeUtc = manifest.File.CreatedAtUtc,
                            Size = stored.Where(f => f.File.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Sum(f => f.File.Size),
                            InfoFileName = prefix + ConanStoredFile.InfoFile,
                        };
                    })
                    .OrderByDescending(b => b.TimeUtc)
                    .ToList(),
            })
            .OrderByDescending(r => r.TimeUtc)
            .ToList();
    }
}
