using System.Reflection;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// A feed type loaded from the extensions folder.
/// </summary>
/// <param name="FeedType">The feed type.</param>
/// <param name="Assembly">The assembly it is in.</param>
/// <param name="Path">The path of the assembly.</param>
public sealed record LoadedExtension(FeedTypeExtension FeedType, Assembly Assembly, string Path);
