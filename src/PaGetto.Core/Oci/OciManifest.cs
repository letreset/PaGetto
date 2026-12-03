using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaGetto.Core.Oci;

/// <summary>
/// An image manifest or an index (a manifest list), in the OCI or the Docker format. The manifest
/// of a version is stored twice: as it was pushed, as the version's archive, since its digest is
/// that of its exact bytes, and as the version's <c>MetadataJson</c>, with its media type, which
/// the web UI and the garbage collection read.
/// </summary>
public class OciManifest
{
    public const string OciManifestMediaType = "application/vnd.oci.image.manifest.v1+json";
    public const string OciIndexMediaType = "application/vnd.oci.image.index.v1+json";
    public const string DockerManifestMediaType = "application/vnd.docker.distribution.manifest.v2+json";
    public const string DockerManifestListMediaType = "application/vnd.docker.distribution.manifest.list.v2+json";

    /// <summary>
    /// The media types of the manifests the registry accepts and serves.
    /// </summary>
    public static readonly IReadOnlyList<string> MediaTypes =
    [
        OciManifestMediaType,
        OciIndexMediaType,
        DockerManifestMediaType,
        DockerManifestListMediaType,
    ];

    private const string HelmConfigMediaType = "application/vnd.cncf.helm.config.v1+json";

    public string MediaType { get; private init; }

    /// <summary>
    /// The type of artifact, from the manifest's <c>artifactType</c> or else its config's media
    /// type, e.g. the config of a Helm chart; null for a container image.
    /// </summary>
    public string ArtifactType { get; private init; }

    /// <summary>
    /// True for an index or a manifest list, which references manifests rather than blobs.
    /// </summary>
    public bool IsIndex => MediaType is OciIndexMediaType or DockerManifestListMediaType;

    /// <summary>
    /// True for the manifest of a Helm chart.
    /// </summary>
    public bool IsHelmChart => Config?.MediaType == HelmConfigMediaType;

    /// <summary>
    /// The config blob of an image manifest; null for an index.
    /// </summary>
    public OciDescriptor Config { get; private init; }

    public IReadOnlyList<OciDescriptor> Layers { get; private init; } = [];

    /// <summary>
    /// The manifests of an index.
    /// </summary>
    public IReadOnlyList<OciDescriptor> Manifests { get; private init; } = [];

    /// <summary>
    /// The manifest this one refers to (a signature or an SBOM of an image), or null.
    /// </summary>
    public OciDescriptor Subject { get; private init; }

    public IReadOnlyDictionary<string, string> Annotations { get; private init; } = new Dictionary<string, string>();

    /// <summary>
    /// The blobs the manifest needs: its config and its layers.
    /// </summary>
    public IEnumerable<string> BlobDigests => (Config == null ? [] : new[] { Config.Digest }).Concat(Layers.Select(l => l.Digest));

    /// <summary>
    /// The total size of the manifest's config and layers, without the manifest itself.
    /// </summary>
    public long BlobSize => (Config?.Size ?? 0) + Layers.Sum(l => l.Size);

    /// <summary>
    /// The JSON of the manifest, as stored in the version's <c>MetadataJson</c>.
    /// </summary>
    private JsonObject Json { get; init; }

    /// <summary>
    /// Reads a pushed manifest.
    /// </summary>
    /// <param name="content">The manifest's bytes.</param>
    /// <param name="contentType">The request's <c>Content-Type</c>, or null.</param>
    /// <param name="manifest">The manifest, or null if it is invalid.</param>
    /// <param name="error">Why the manifest is invalid, or null.</param>
    public static bool TryParse(ReadOnlySpan<byte> content, string contentType, out OciManifest manifest, out string error)
    {
        manifest = null;

        JsonObject json;
        try
        {
            json = JsonNode.Parse(content) as JsonObject;
        }
        catch (JsonException)
        {
            json = null;
        }

        if (json == null)
        {
            error = "The manifest is not a JSON object.";
            return false;
        }

        return TryRead(json, StripParameters(contentType), out manifest, out error);
    }

    /// <summary>
    /// Reads the manifest of a version from its <c>MetadataJson</c>.
    /// </summary>
    /// <returns>The manifest, or null if the JSON is not a stored manifest.</returns>
    public static OciManifest FromMetadataJson(string metadataJson)
    {
        if (string.IsNullOrEmpty(metadataJson))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(metadataJson) is JsonObject stored
                && stored["manifest"] is JsonObject json
                && TryRead((JsonObject)json.DeepClone(), stored["mediaType"]?.GetValue<string>(), out var manifest, out _))
            {
                return manifest;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
        }

        return null;
    }

    /// <summary>
    /// The JSON stored as the version's <c>MetadataJson</c>: the media type and the manifest.
    /// </summary>
    public string ToMetadataJson()
    {
        return new JsonObject
        {
            ["mediaType"] = MediaType,
            ["manifest"] = Json.DeepClone(),
        }.ToJsonString();
    }

    private static bool TryRead(JsonObject json, string contentType, out OciManifest manifest, out string error)
    {
        manifest = null;

        try
        {
            if (json["schemaVersion"] is not JsonValue schema || !schema.TryGetValue<int>(out var version) || version != 2)
            {
                error = "Only manifests of schema version 2 are supported.";
                return false;
            }

            // A Content-Type that is not a manifest type (application/json, say) says nothing.
            if (contentType != null && !MediaTypes.Contains(contentType))
            {
                contentType = null;
            }

            var declared = GetString(json, "mediaType");
            if (declared != null && contentType != null && contentType != declared)
            {
                error = $"The manifest's media type {declared} does not match the Content-Type {contentType}.";
                return false;
            }

            var mediaType = declared ?? contentType ?? (json.ContainsKey("manifests") ? OciIndexMediaType : OciManifestMediaType);
            if (!MediaTypes.Contains(mediaType))
            {
                error = $"Manifests of the media type {mediaType} are not supported.";
                return false;
            }

            var isIndex = mediaType is OciIndexMediaType or DockerManifestListMediaType;

            OciDescriptor config = null;
            List<OciDescriptor> layers = [];
            List<OciDescriptor> manifests = [];
            if (isIndex)
            {
                if (json["manifests"] is not JsonArray list || !TryReadDescriptors(list, out manifests))
                {
                    error = "The index has no valid manifests.";
                    return false;
                }
            }
            else
            {
                if (json["config"] is not JsonObject configJson || (config = ReadDescriptor(configJson)) == null)
                {
                    error = "The manifest has no valid config.";
                    return false;
                }

                if (json["layers"] is JsonArray list)
                {
                    if (!TryReadDescriptors(list, out layers))
                    {
                        error = "The manifest has an invalid layer.";
                        return false;
                    }
                }
                else if (json.ContainsKey("layers"))
                {
                    error = "The manifest's layers are not a list.";
                    return false;
                }
            }

            OciDescriptor subject = null;
            if (json["subject"] is JsonObject subjectJson && (subject = ReadDescriptor(subjectJson)) == null)
            {
                error = "The manifest's subject is invalid.";
                return false;
            }

            manifest = new OciManifest
            {
                MediaType = mediaType,
                ArtifactType = GetString(json, "artifactType") ?? (config?.MediaType is { } type && type != "application/vnd.oci.image.config.v1+json" && type != "application/vnd.docker.container.image.v1+json" ? type : null),
                Config = config,
                Layers = layers,
                Manifests = manifests,
                Subject = subject,
                Annotations = ReadAnnotations(json),
                Json = json,
            };

            error = null;
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            error = "The manifest has a field of the wrong type.";
            return false;
        }
    }

    private static bool TryReadDescriptors(JsonArray list, out List<OciDescriptor> descriptors)
    {
        descriptors = [];
        foreach (var item in list)
        {
            var descriptor = item is JsonObject json ? ReadDescriptor(json) : null;
            if (descriptor == null)
            {
                return false;
            }

            descriptors.Add(descriptor);
        }

        return true;
    }

    private static OciDescriptor ReadDescriptor(JsonObject json)
    {
        var digest = GetString(json, "digest");
        var mediaType = GetString(json, "mediaType");
        if (!OciDigest.IsValid(digest) || string.IsNullOrEmpty(mediaType)
            || json["size"] is not JsonValue sizeValue || !sizeValue.TryGetValue<long>(out var size) || size < 0)
        {
            return null;
        }

        string platform = null;
        if (json["platform"] is JsonObject platformJson)
        {
            platform = string.Join('/', new[] { GetString(platformJson, "os"), GetString(platformJson, "architecture"), GetString(platformJson, "variant") }
                .Where(part => !string.IsNullOrEmpty(part)));
        }

        return new OciDescriptor
        {
            MediaType = mediaType,
            Digest = digest,
            Size = size,
            ArtifactType = GetString(json, "artifactType"),
            Platform = string.IsNullOrEmpty(platform) ? null : platform,
            Annotations = ReadAnnotations(json),
        };
    }

    private static Dictionary<string, string> ReadAnnotations(JsonObject json)
    {
        var annotations = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json["annotations"] is JsonObject values)
        {
            foreach (var (key, value) in values)
            {
                if (value is JsonValue text && text.TryGetValue<string>(out var s))
                {
                    annotations[key] = s;
                }
            }
        }

        return annotations;
    }

    private static string GetString(JsonObject json, string name)
    {
        return json[name] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
    }

    private static string StripParameters(string contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return null;
        }

        var type = contentType.Split(';')[0].Trim();
        return type.Length == 0 ? null : type;
    }
}
