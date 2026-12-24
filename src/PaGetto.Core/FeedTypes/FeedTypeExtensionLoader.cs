using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// Loads the extensions of a folder, which has a subfolder for each: <c>{Name}/{Name}.dll</c> with
/// the assemblies it needs that PaGetto doesn't have.
/// </summary>
public static class FeedTypeExtensionLoader
{
    /// <summary>
    /// Loads and registers the feed types of every extension in the folder. An extension that can't
    /// be loaded is an error rather than skipped, since its feeds would not work.
    /// </summary>
    /// <exception cref="FeedTypeExtensionException">An extension can't be loaded.</exception>
    public static IReadOnlyList<LoadedExtension> Load(string folder)
    {
        var loaded = new List<LoadedExtension>();
        foreach (var directory in Directory.EnumerateDirectories(Path.GetFullPath(folder)).Order(StringComparer.Ordinal))
        {
            // Hidden folders, e.g. those of a Kubernetes volume, and the one at the root of an ext4 volume.
            var name = Path.GetFileName(directory);
            if (name.StartsWith('.') || name == "lost+found")
            {
                continue;
            }

            var path = Path.Combine(directory, name + ".dll");
            if (!File.Exists(path))
            {
                throw new FeedTypeExtensionException($"The extension folder '{directory}' has no {name}.dll. The assembly of an extension has the name of its folder.");
            }

            try
            {
                foreach (var extension in LoadAssembly(path))
                {
                    if (loaded.Find(l => l.FeedType.Type == extension.FeedType.Type) is { } other)
                    {
                        throw new FeedTypeExtensionException($"Its feed type value {(int)extension.FeedType.Type} is also used by '{other.Path}'.");
                    }

                    FeedTypeRegistry.Register(extension.FeedType);
                    loaded.Add(extension);
                }
            }
            catch (Exception e)
            {
                // Also what the code of the extension throws, and members this version of PaGetto doesn't have.
                var reason = e is TargetInvocationException { InnerException: { } inner } ? inner.Message : e.Message;
                throw new FeedTypeExtensionException($"The extension '{path}' can't be loaded: {reason}", e);
            }
        }

        return loaded;
    }

    private static List<LoadedExtension> LoadAssembly(string path)
    {
        var assembly = new ExtensionLoadContext(path).LoadFromAssemblyPath(path);

        // The server's PaGetto assemblies are the ones that count, not copies in the extension's folder.
        var server = typeof(FeedTypeExtension).Assembly.GetName();
        var reference = Array.Find(assembly.GetReferencedAssemblies(), a => a.Name == server.Name);
        if (reference?.Version > server.Version)
        {
            throw new FeedTypeExtensionException($"It was built for PaGetto {reference.Version.ToString(3)}, which is newer than this server ({server.Version.ToString(3)}).");
        }

        // Checked before the types are loaded, which fails without a clear reason when the contract has changed.
        var contract = assembly.GetCustomAttribute<PaGettoExtensionAttribute>()
            ?? throw new FeedTypeExtensionException($"It has no [assembly: {nameof(PaGettoExtensionAttribute)}].");
        if (contract.ContractVersion is < PaGettoExtensionAttribute.OldestSupportedContractVersion or > PaGettoExtensionAttribute.CurrentContractVersion)
        {
            throw new FeedTypeExtensionException(
                $"It was built for version {contract.ContractVersion} of the extension contract. This version of PaGetto supports versions {PaGettoExtensionAttribute.OldestSupportedContractVersion} to {PaGettoExtensionAttribute.CurrentContractVersion}.");
        }

        var types = assembly.GetExportedTypes().Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(FeedTypeExtension))).ToList();
        if (types.Count == 0)
        {
            throw new FeedTypeExtensionException($"It has no public class that derives from {nameof(FeedTypeExtension)}.");
        }

        return types.ConvertAll(t => new LoadedExtension((FeedTypeExtension)Activator.CreateInstance(t), assembly, path));
    }
}
