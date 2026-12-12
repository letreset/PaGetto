using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ICSharpCode.SharpZipLib.BZip2;
using ZstdSharp;

namespace PaGetto.Core.Tests.Support;

/// <summary>
/// Builds conda packages for tests, as conda-build and rattler-build write them: a <c>.tar.bz2</c>
/// tarball with <c>info/</c> first, or a <c>.conda</c> zip with <c>metadata.json</c> and the
/// zstandard-compressed <c>info-</c> and <c>pkg-</c> tarballs.
/// </summary>
public static class CondaPackageBuilder
{
    /// <summary>
    /// The build time of the packages, 2020-01-01, in milliseconds.
    /// </summary>
    public const long Timestamp = 1577836800000;

    private static readonly DateTimeOffset BuildTime = DateTimeOffset.FromUnixTimeMilliseconds(Timestamp);

    /// <summary>
    /// The file name of a package.
    /// </summary>
    public static string FileName(string name, string version, string build = "0", bool condaFormat = true)
    {
        return $"{name}-{version}-{build}{(condaFormat ? ".conda" : ".tar.bz2")}";
    }

    /// <summary>
    /// A package with one file, <c>share/{name}/hello.txt</c>.
    /// </summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The version.</param>
    /// <param name="build">The build string.</param>
    /// <param name="subdir">The subdir it is built for; <c>noarch</c> makes a <c>generic</c> noarch package.</param>
    /// <param name="condaFormat">Whether to write a <c>.conda</c> rather than a <c>.tar.bz2</c> package.</param>
    /// <param name="depends">The dependencies.</param>
    /// <param name="description">The description of <c>info/about.json</c>, or null.</param>
    /// <param name="content">The content of the package's file, which makes packages differ.</param>
    public static byte[] Create(
        string name,
        string version,
        string build = "0",
        string subdir = "noarch",
        bool condaFormat = true,
        IReadOnlyList<string> depends = null,
        string description = null,
        string content = "Hello\n")
    {
        var payload = new Dictionary<string, byte[]> { [$"share/{name}/hello.txt"] = Encoding.UTF8.GetBytes(content) };

        var index = new JsonObject
        {
            ["arch"] = null,
            ["build"] = build,
            ["build_number"] = 0,
            ["depends"] = new JsonArray((depends ?? []).Select(d => (JsonNode)d).ToArray()),
            ["license"] = "MIT",
            ["name"] = name,
            ["platform"] = null,
            ["subdir"] = subdir,
            ["timestamp"] = Timestamp,
            ["version"] = version,
        };

        if (subdir == "noarch")
        {
            index["noarch"] = "generic";
        }

        var about = new JsonObject
        {
            ["summary"] = $"The {name} test package",
            ["license"] = "MIT",
            ["home"] = "https://example.com/" + name,
        };

        if (description != null)
        {
            about["description"] = description;
        }

        var paths = new JsonObject
        {
            ["paths"] = new JsonArray(payload.Select(p => (JsonNode)new JsonObject
            {
                ["_path"] = p.Key,
                ["path_type"] = "hardlink",
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(p.Value)),
                ["size_in_bytes"] = p.Value.Length,
            }).ToArray()),
            ["paths_version"] = 1,
        };

        var info = new Dictionary<string, byte[]>
        {
            ["info/index.json"] = Encoding.UTF8.GetBytes(index.ToJsonString()),
            ["info/about.json"] = Encoding.UTF8.GetBytes(about.ToJsonString()),
            ["info/paths.json"] = Encoding.UTF8.GetBytes(paths.ToJsonString()),
            ["info/files"] = Encoding.UTF8.GetBytes(string.Join('\n', payload.Keys) + "\n"),
        };

        return condaFormat
            ? CreateConda(FileName(name, version, build)[..^".conda".Length], info, payload)
            : CreateTarBz2(info.Concat(payload).ToDictionary());
    }

    /// <summary>
    /// A <c>.tar.bz2</c> package of the given files, in their order.
    /// </summary>
    public static byte[] CreateTarBz2(IReadOnlyDictionary<string, byte[]> files)
    {
        using var output = new MemoryStream();
        using (var bzip2 = new BZip2OutputStream(output) { IsStreamOwner = false })
        {
            bzip2.Write(Tar(files));
        }

        return output.ToArray();
    }

    /// <summary>
    /// A <c>.conda</c> package of the given <c>info/</c> files and package files.
    /// </summary>
    public static byte[] CreateConda(string stem, IReadOnlyDictionary<string, byte[]> info, IReadOnlyDictionary<string, byte[]> payload)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "metadata.json", Encoding.UTF8.GetBytes("{\"conda_pkg_format_version\": 2}"));
            Add(zip, $"pkg-{stem}.tar.zst", Zstd(Tar(payload)));
            Add(zip, $"info-{stem}.tar.zst", Zstd(Tar(info)));
        }

        return output.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        // .conda packages store their members uncompressed. A fixed time makes the same package twice the same bytes.
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = BuildTime;
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static byte[] Zstd(byte[] content)
    {
        using var compressor = new Compressor();
        return compressor.Wrap(content).ToArray();
    }

    private static byte[] Tar(IReadOnlyDictionary<string, byte[]> files)
    {
        using var output = new MemoryStream();
        using (var tar = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(content), ModificationTime = BuildTime });
            }
        }

        return output.ToArray();
    }
}
