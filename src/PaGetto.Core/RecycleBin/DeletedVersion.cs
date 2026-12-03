using System;
using PaGetto.Core.Entities;

namespace PaGetto.Core.RecycleBin;

/// <summary>
/// A version in the recycle bin, as the admin page lists it.
/// </summary>
/// <param name="IsNuGet">Whether it is a NuGet package; otherwise an artifact version.</param>
/// <param name="Key">The key of its row.</param>
/// <param name="Feed">Its feed.</param>
/// <param name="Name">The package's stored name.</param>
/// <param name="Version">The version.</param>
/// <param name="DeletedBy">Who deleted it.</param>
/// <param name="DeletedAtUtc">When it was deleted.</param>
/// <param name="PurgeAfterUtc">When it is purged, unless it is restored before.</param>
public record DeletedVersion(
    bool IsNuGet,
    int Key,
    Feed Feed,
    string Name,
    string Version,
    string DeletedBy,
    DateTime DeletedAtUtc,
    DateTime PurgeAfterUtc);
