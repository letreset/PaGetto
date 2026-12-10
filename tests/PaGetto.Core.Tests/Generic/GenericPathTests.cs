using PaGetto.Core.Generic;
using PaGetto.Core.Maven;
using Xunit;

namespace PaGetto.Core.Tests.Generic;

public class GenericPathTests
{
    public class TryParse
    {
        [Fact]
        public void ParsesAFile()
        {
            Assert.True(GenericPath.TryParse("Tools/My Tool/1.2.0/My-Tool.tar.gz", isDirectory: false, out var path));

            Assert.False(path.IsDirectory);
            Assert.Equal("Tools/My Tool/1.2.0/My-Tool.tar.gz", path.FilePath);
            Assert.Equal("tools/my tool/1.2.0/my-tool.tar.gz", path.PackageName);
            Assert.Equal("My-Tool.tar.gz", path.FileName);
            Assert.Null(path.Checksum);
            Assert.Equal(["Tools", "Tools/My Tool", "Tools/My Tool/1.2.0"], path.ParentFolders);
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("/", false)]
        [InlineData("tools/", false)]
        [InlineData("tools", true)]
        public void ParsesAFolder(string value, bool isDirectory)
        {
            Assert.True(GenericPath.TryParse(value, isDirectory, out var path));

            Assert.True(path.IsDirectory);
            Assert.Equal(value.Trim('/'), path.FilePath);
            Assert.Null(path.PackageName);
        }

        [Theory]
        [InlineData("app.zip.sha256", MavenChecksum.Sha256)]
        [InlineData("dir/app.zip.SHA1", MavenChecksum.Sha1)]
        [InlineData("app.zip.md5", MavenChecksum.Md5)]
        [InlineData("app.zip.sha512", MavenChecksum.Sha512)]
        public void ParsesAChecksum(string value, MavenChecksum checksum)
        {
            Assert.True(GenericPath.TryParse(value, isDirectory: false, out var path));

            Assert.Equal(checksum, path.Checksum);
            Assert.Equal(value[..value.LastIndexOf('.')], path.ChecksumOf.FilePath);
        }

        [Theory]
        [InlineData("a//b")]
        [InlineData("a/../b")]
        [InlineData("./a")]
        [InlineData("a\\b")]
        [InlineData("c:/a")]
        [InlineData("a/b*")]
        [InlineData("a/b%2Fc")]
        [InlineData("a/name.")]
        [InlineData("a/name ")]
        [InlineData("a/\u0001")]
        public void RefusesPathsAStorageCantHold(string value)
        {
            Assert.False(GenericPath.TryParse(value, isDirectory: false, out _));
        }

        [Fact]
        public void RefusesAPathLongerThanTheNameColumn()
        {
            Assert.True(GenericPath.TryParse(new string('a', 128), isDirectory: false, out _));
            Assert.False(GenericPath.TryParse(new string('a', 129), isDirectory: false, out _));
        }
    }
}
