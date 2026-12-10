using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanReferenceTests
{
    public class TryCreate
    {
        [Fact]
        public void TakesTheUnderscoreForAMissingUserAndChannel()
        {
            Assert.True(ConanReference.TryCreate("zlib", "1.3.1", "_", "_", out var reference));

            Assert.Null(reference.User);
            Assert.Null(reference.Channel);
            Assert.Equal("zlib", reference.PackageName);
            Assert.Equal("zlib/1.3.1", reference.ToString());
            Assert.Equal("zlib/1.3.1@_/_", reference.ToSearchResult());
            Assert.Equal("zlib/1.3.1/_/_", reference.ToPath());
        }

        [Fact]
        public void StoresAUserAndChannelInTheNameLowercased()
        {
            Assert.True(ConanReference.TryCreate("MyLib", "2.0-beta+build.1", "Acme", "stable", out var reference));

            Assert.Equal("mylib@acme:stable", reference.PackageName);
            Assert.Equal("MyLib/2.0-beta+build.1@Acme/stable", reference.ToString());
        }

        [Theory]
        [InlineData("a", "1.0", "_", "_")]
        [InlineData("zlib", "", "_", "_")]
        [InlineData("zlib", "1.0", "user", "_")]
        [InlineData("zlib", "1.0", "_", "stable")]
        [InlineData("zl/ib", "1.0", "_", "_")]
        [InlineData("-zlib", "1.0", "_", "_")]
        [InlineData("zlib", "[>1.0]", "_", "_")]
        [InlineData("zlib", "1.0", "us er", "stable")]
        public void RefusesWhatConanRefuses(string name, string version, string user, string channel)
        {
            Assert.False(ConanReference.TryCreate(name, version, user, channel, out _));
        }

        [Fact]
        public void AcceptsASingleCharacterVersion()
        {
            Assert.True(ConanReference.TryCreate("zlib", "1", "_", "_", out _));
        }
    }

    public class TryParse
    {
        [Theory]
        [InlineData("zlib/1.3.1", "zlib/1.3.1")]
        [InlineData("zlib/1.3.1@_/_", "zlib/1.3.1")]
        [InlineData("pkg/1.0@user/stable", "pkg/1.0@user/stable")]
        public void ParsesASearchResult(string text, string expected)
        {
            Assert.True(ConanReference.TryParse(text, out var reference));

            Assert.Equal(expected, reference.ToString());
        }

        [Theory]
        [InlineData("")]
        [InlineData("zlib")]
        [InlineData("zlib/1.0/extra")]
        [InlineData("zlib/1.0@user")]
        public void RefusesAnythingElse(string text)
        {
            Assert.False(ConanReference.TryParse(text, out _));
        }
    }

    public class FormatStored
    {
        [Theory]
        [InlineData("zlib", "1.3.1", "zlib/1.3.1")]
        [InlineData("mylib@acme:stable", "2.0", "mylib/2.0@acme/stable")]
        public void WritesTheReferenceOfAStoredName(string packageName, string version, string expected)
        {
            Assert.Equal(expected, ConanReference.FormatStored(packageName, version));
        }
    }

    public class IsValidId
    {
        [Theory]
        [InlineData("cac0f6daea041b0ccf42934163defb20", true)]
        [InlineData("c81087b06d1a5beef0ad711fc32d45f7a425a8f3", true)]
        [InlineData("CAC0F6DA", false)]
        [InlineData("../etc", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void AcceptsLowercaseHex(string id, bool expected)
        {
            Assert.Equal(expected, ConanReference.IsValidId(id));
        }
    }

    public class IsValidFilePath
    {
        [Theory]
        [InlineData("conanfile.py", true)]
        [InlineData("conan_package.tgz", true)]
        [InlineData("metadata/logs/build.log", true)]
        [InlineData("", false)]
        [InlineData("../conanfile.py", false)]
        [InlineData("metadata//build.log", false)]
        [InlineData("C:\\conanfile.py", false)]
        public void AcceptsRelativePaths(string path, bool expected)
        {
            Assert.Equal(expected, ConanReference.IsValidFilePath(path));
        }
    }
}
