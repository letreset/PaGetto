using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace PaGetto.Core.FeedTypes;

/// <summary>
/// Resolves the assemblies an extension references: the server's own copy when it has one, so both
/// use the same types, and else the one in the extension's folder, which other extensions don't see.
/// </summary>
internal sealed class ExtensionLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public ExtensionLoadContext(string extensionPath)
        : base(Path.GetFileNameWithoutExtension(extensionPath))
    {
        _resolver = new AssemblyDependencyResolver(extensionPath);
    }

    protected override Assembly Load(AssemblyName assemblyName)
    {
        try
        {
            return Default.LoadFromAssemblyName(assemblyName);
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException)
        {
            // The server doesn't have it, or its copy is older than the extension needs.
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path == null ? null : LoadFromAssemblyPath(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path == null ? 0 : LoadUnmanagedDllFromPath(path);
    }
}
