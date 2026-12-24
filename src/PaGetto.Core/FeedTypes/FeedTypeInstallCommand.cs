using System.Collections.Generic;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// A way to install a version, shown as a tab of its package page.
/// </summary>
/// <param name="Name">The name of the tab, e.g. the client or the file the lines go into.</param>
/// <param name="Lines">The lines to copy.</param>
public sealed record FeedTypeInstallCommand(string Name, IReadOnlyList<string> Lines);
