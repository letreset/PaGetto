using System.Collections.Generic;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// What a version's manifest says about the package, as the package page, the package list and the
/// SBOM show it. Everything is optional.
/// </summary>
public sealed class FeedTypePackage
{
    /// <summary>
    /// The name as published, or null when it is the stored name.
    /// </summary>
    public string Name { get; init; }

    public string License { get; init; }

    /// <summary>
    /// The runtimes or tools the package needs and their versions, e.g. <c>R</c> and <c>&gt;= 4.1.0</c>.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Requirements { get; init; } = [];

    /// <summary>
    /// The packages this one depends on and the versions it accepts, or null when packages of this
    /// type don't declare dependencies.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Dependencies { get; init; }

    /// <summary>
    /// The links, by name. PaGetto knows <c>homepage</c>, <c>repository</c>, <c>issue_tracker</c>,
    /// <c>documentation</c>, <c>license</c> and <c>release_notes</c>; other names are shown as they
    /// are. Only http and https URLs are shown.
    /// </summary>
    public IReadOnlyDictionary<string, string> Links { get; init; }

    /// <summary>
    /// Keywords or topics.
    /// </summary>
    public IReadOnlyList<string> Topics { get; init; }

    /// <summary>
    /// More lines of the package page's About card, as label and value. A null value is shown as "Yes".
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Facts { get; init; } = [];
}
