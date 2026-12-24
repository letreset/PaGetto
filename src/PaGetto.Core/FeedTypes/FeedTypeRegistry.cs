using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PaGetto.Core.Cran;
using PaGetto.Core.Entities;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// The feed types this server has: those of <see cref="FeedType"/> and those of the extensions,
/// which are registered when the server starts.
/// </summary>
public static partial class FeedTypeRegistry
{
    private static readonly object _lock = new();

    // Replaced as a whole, so readers need no lock.
    private static volatile Dictionary<FeedType, FeedTypeExtension> _extensions;

    static FeedTypeRegistry()
    {
        _extensions = BuiltIn.ToDictionary(e => e.Type);
    }

    /// <summary>
    /// PaGetto's own feed types that are defined by the extension contract.
    /// </summary>
    public static IReadOnlyList<FeedTypeExtension> BuiltIn { get; } = [new CranFeedType()];

    /// <summary>
    /// The feed types defined by the extension contract: PaGetto's own and those of extensions.
    /// </summary>
    public static IReadOnlyCollection<FeedTypeExtension> Extensions => _extensions.Values;

    /// <summary>
    /// Every feed type a feed can be created with, PaGetto's own first.
    /// </summary>
    public static IReadOnlyList<FeedType> All => Enum.GetValues<FeedType>().Union(_extensions.Keys.Order()).ToList();

    /// <summary>
    /// The definition of a feed type, or null for a type that isn't defined by the extension
    /// contract and for one whose extension is not installed.
    /// </summary>
    public static FeedTypeExtension FindOrNull(FeedType type)
    {
        return _extensions.GetValueOrDefault(type);
    }

    /// <summary>
    /// Whether the server has the feed type. A feed's type is unknown when its extension was removed.
    /// </summary>
    public static bool IsKnown(FeedType type)
    {
        return Enum.IsDefined(type) || _extensions.ContainsKey(type);
    }

    /// <summary>
    /// The name of a feed type in the API, webhooks, bundles and metrics.
    /// </summary>
    public static string GetKey(FeedType type)
    {
        return FindOrNull(type)?.Key ?? type.ToString();
    }

    /// <summary>
    /// Finds a feed type by its name (see <see cref="GetKey"/>), regardless of case.
    /// </summary>
    public static bool TryParse(string key, out FeedType type)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(GetKey(candidate), key, StringComparison.OrdinalIgnoreCase))
            {
                type = candidate;
                return true;
            }
        }

        type = default;
        return false;
    }

    /// <summary>
    /// Adds the feed type of an extension. One with the same type and key is replaced, so several
    /// servers can run in one process.
    /// </summary>
    /// <exception cref="FeedTypeExtensionException">The definition is invalid, or its type or key is taken.</exception>
    public static void Register(FeedTypeExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);

        if ((int)extension.Type < FeedTypeExtension.FirstExtensionType)
        {
            throw new FeedTypeExtensionException($"The feed type value {(int)extension.Type} is reserved for PaGetto. Extensions use {FeedTypeExtension.FirstExtensionType} or higher.");
        }

        if (extension.Key == null || !KeyRegex().IsMatch(extension.Key))
        {
            throw new FeedTypeExtensionException($"The feed type key '{extension.Key}' is invalid. It must have only ASCII letters and digits and start with a letter.");
        }

        lock (_lock)
        {
            if (_extensions.TryGetValue(extension.Type, out var existing) && existing.Key != extension.Key)
            {
                throw new FeedTypeExtensionException($"The feed type value {(int)extension.Type} of '{extension.Key}' is already used by '{existing.Key}'.");
            }

            if (TryParse(extension.Key, out var sameKey) && sameKey != extension.Type)
            {
                throw new FeedTypeExtensionException($"There is already a feed type with the key '{extension.Key}'.");
            }

            _extensions = new Dictionary<FeedType, FeedTypeExtension>(_extensions) { [extension.Type] = extension };
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRegex();
}
