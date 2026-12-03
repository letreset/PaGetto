using System;
using System.Linq;
using System.Text;
using PaGetto.Core.Oci;
using Xunit;

namespace PaGetto.Core.Tests.Oci;

public class OciManifestTests
{
    private const string Config = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Layer = "sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string Image = "sha256:3333333333333333333333333333333333333333333333333333333333333333";

    private static readonly string ImageManifest = $$$"""
        {"schemaVersion":2,"mediaType":"application/vnd.oci.image.manifest.v1+json",
         "config":{"mediaType":"application/vnd.oci.image.config.v1+json","digest":"{{{Config}}}","size":10},
         "layers":[{"mediaType":"application/vnd.oci.image.layer.v1.tar+gzip","digest":"{{{Layer}}}","size":100}],
         "annotations":{"org.opencontainers.image.licenses":"MIT"}}
        """;

    public class TryParse
    {
        [Fact]
        public void ReadsAnImageManifest()
        {
            Assert.True(OciManifest.TryParse(Encoding.UTF8.GetBytes(ImageManifest), null, out var manifest, out var error));

            Assert.Null(error);
            Assert.Equal(OciManifest.OciManifestMediaType, manifest.MediaType);
            Assert.False(manifest.IsIndex);
            Assert.False(manifest.IsHelmChart);
            Assert.Null(manifest.ArtifactType);
            Assert.Equal([Config, Layer], manifest.BlobDigests.ToArray());
            Assert.Equal(110, manifest.BlobSize);
            Assert.Equal("MIT", manifest.Annotations[OciAnnotations.Licenses]);
        }

        [Fact]
        public void ReadsAHelmChart()
        {
            var json = $$$"""
                {"schemaVersion":2,
                 "config":{"mediaType":"application/vnd.cncf.helm.config.v1+json","digest":"{{{Config}}}","size":10},
                 "layers":[{"mediaType":"application/vnd.cncf.helm.chart.content.v1.tar+gzip","digest":"{{{Layer}}}","size":100}]}
                """;

            Assert.True(OciManifest.TryParse(Encoding.UTF8.GetBytes(json), OciManifest.OciManifestMediaType, out var manifest, out _));

            Assert.True(manifest.IsHelmChart);
            Assert.Equal("application/vnd.cncf.helm.config.v1+json", manifest.ArtifactType);
        }

        [Fact]
        public void ReadsAManifestListWithPlatforms()
        {
            var json = $$$"""
                {"schemaVersion":2,"mediaType":"application/vnd.docker.distribution.manifest.list.v2+json",
                 "manifests":[{"mediaType":"application/vnd.docker.distribution.manifest.v2+json","digest":"{{{Image}}}","size":500,
                               "platform":{"os":"linux","architecture":"arm64","variant":"v8"}}]}
                """;

            Assert.True(OciManifest.TryParse(Encoding.UTF8.GetBytes(json), null, out var manifest, out _));

            Assert.True(manifest.IsIndex);
            Assert.Empty(manifest.BlobDigests);
            Assert.Equal("linux/arm64/v8", Assert.Single(manifest.Manifests).Platform);
        }

        [Fact]
        public void TakesTheMediaTypeFromTheContentTypeWhenTheManifestHasNone()
        {
            var json = ImageManifest.Replace("\"mediaType\":\"application/vnd.oci.image.manifest.v1+json\",", "", StringComparison.Ordinal);

            Assert.True(OciManifest.TryParse(Encoding.UTF8.GetBytes(json), "application/vnd.docker.distribution.manifest.v2+json; charset=utf-8", out var manifest, out _));

            Assert.Equal(OciManifest.DockerManifestMediaType, manifest.MediaType);
        }

        [Theory]
        [InlineData("[]", null)]
        [InlineData("""{"schemaVersion":1}""", null)]
        [InlineData("""{"schemaVersion":2,"mediaType":"application/vnd.oci.image.manifest.v1+json","layers":[]}""", null)]
        [InlineData("""{"schemaVersion":2,"mediaType":"application/vnd.oci.image.index.v1+json"}""", null)]
        [InlineData("""{"schemaVersion":2,"mediaType":"application/vnd.example+json","config":{}}""", null)]
        [InlineData("""{"schemaVersion":2,"config":{"mediaType":"a","digest":"sha256:abc","size":1}}""", null)]
        [InlineData("""{"schemaVersion":2,"mediaType":"application/vnd.oci.image.manifest.v1+json"}""", "application/vnd.oci.image.index.v1+json")]
        public void RefusesWhatIsNotAManifest(string json, string contentType)
        {
            Assert.False(OciManifest.TryParse(Encoding.UTF8.GetBytes(json), contentType, out var manifest, out var error));

            Assert.Null(manifest);
            Assert.NotNull(error);
        }
    }

    public class FromMetadataJson
    {
        [Fact]
        public void ReadsWhatToMetadataJsonWrote()
        {
            OciManifest.TryParse(Encoding.UTF8.GetBytes(ImageManifest), null, out var manifest, out _);

            var stored = OciManifest.FromMetadataJson(manifest.ToMetadataJson());

            Assert.Equal(manifest.MediaType, stored.MediaType);
            Assert.Equal(manifest.BlobDigests, stored.BlobDigests);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("not json")]
        public void IsNullForOtherJson(string json)
        {
            Assert.Null(OciManifest.FromMetadataJson(json));
        }
    }
}
