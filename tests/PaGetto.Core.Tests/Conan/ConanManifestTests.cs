using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanManifestTests
{
    private const string Recipe = """
        from conan import ConanFile

        class ZlibConan(ConanFile):
            name = "zlib"
            package_type = "library"
            url = "https://github.com/conan-io/conan-center-index"
            homepage = "https://zlib.net"
            license = ("Zlib", "MIT")
            description = ("A Massively Spiffy Yet Delicately Unobtrusive Compression Library "
                           '(Also Free, Not to Mention Unencumbered by Patents)')
            topics = ("zlib", "compression")
            settings = "os", "arch", "compiler", "build_type"

            def build(self):
                description = "not this one"
        """;

    public class WithRecipe
    {
        [Fact]
        public void ReadsTheStringAttributesOfTheRecipeClass()
        {
            Assert.True(ConanReference.TryCreate("zlib", "1.3.1", "_", "_", out var reference));

            var manifest = ConanManifest.Create(reference).WithRecipe(Recipe);

            Assert.Equal("zlib", manifest.Name);
            Assert.Equal("1.3.1", manifest.Version);
            Assert.Equal("A Massively Spiffy Yet Delicately Unobtrusive Compression Library (Also Free, Not to Mention Unencumbered by Patents)", manifest.Description);
            Assert.Equal("Zlib, MIT", manifest.License);
            Assert.Equal("https://zlib.net", manifest.Homepage);
            Assert.Equal("https://github.com/conan-io/conan-center-index", manifest.Url);
            Assert.Equal(["zlib", "compression"], manifest.Topics);
        }
    }

    public class Parse
    {
        [Fact]
        public void ReadsWhatToJsonStringWrites()
        {
            Assert.True(ConanReference.TryCreate("MyLib", "1.0", "Acme", "stable", out var reference));
            var manifest = ConanManifest.Create(reference).WithRecipe(Recipe);

            var parsed = ConanManifest.Parse(manifest.ToJsonString());

            Assert.Equal("MyLib/1.0@Acme/stable", parsed.Reference.ToString());
            Assert.Equal(manifest.Description, parsed.Description);
            Assert.Equal(manifest.Topics, parsed.Topics);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not json")]
        public void LeavesOutWhatCannotBeRead(string json)
        {
            var manifest = ConanManifest.Parse(json);

            Assert.Null(manifest.Reference);
            Assert.Empty(manifest.Topics);
        }
    }
}
