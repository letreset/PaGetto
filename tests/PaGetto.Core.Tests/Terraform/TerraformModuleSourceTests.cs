using System;
using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformModuleSourceTests
{
    private static readonly Uri DownloadUrl = new("https://registry.example.com/v1/modules/acme/network/aws/1.0.0/download");

    public class TryParse
    {
        [Fact]
        public void DownloadsAGitHubRepositoryAsItsArchive()
        {
            var source = TerraformModuleSource.TryParse(
                "git::https://github.com/terraform-aws-modules/terraform-aws-vpc?ref=v5.1.0", DownloadUrl);

            Assert.Equal("https://codeload.github.com/terraform-aws-modules/terraform-aws-vpc/tar.gz/v5.1.0", source.ArchiveUrl.AbsoluteUri);
            Assert.True(source.IsGitHubArchive);
            Assert.Null(source.Subdirectory);
            Assert.Equal(".tar.gz", source.Extension);
        }

        [Fact]
        public void KeepsTheFolderOfAModuleInARepository()
        {
            var source = TerraformModuleSource.TryParse("github.com/acme/modules.git//network/aws?ref=1.0.0", DownloadUrl);

            Assert.Equal("https://codeload.github.com/acme/modules/tar.gz/1.0.0", source.ArchiveUrl.AbsoluteUri);
            Assert.Equal("network/aws", source.Subdirectory);
        }

        [Theory]
        [InlineData("https://downloads.example.com/network-1.0.0.tar.gz", "https://downloads.example.com/network-1.0.0.tar.gz", ".tar.gz")]
        [InlineData("/files/token/network.zip", "https://registry.example.com/files/token/network.zip", ".zip")]
        [InlineData("https://downloads.example.com/get?id=1&archive=tgz", "https://downloads.example.com/get?id=1", ".tar.gz")]
        public void DownloadsAnArchiveOverHttp(string location, string expectedUrl, string expectedExtension)
        {
            var source = TerraformModuleSource.TryParse(location, DownloadUrl);

            Assert.Equal(expectedUrl, source.ArchiveUrl.AbsoluteUri);
            Assert.Equal(expectedExtension, source.Extension);
            Assert.False(source.IsGitHubArchive);
        }

        [Theory]
        [InlineData("git::https://gitlab.com/acme/network.git?ref=1.0.0")]
        [InlineData("git::https://github.com/acme/network")]
        [InlineData("git::ssh://git@github.com/acme/network.git?ref=1.0.0")]
        [InlineData("s3::https://s3.amazonaws.com/bucket/network.zip")]
        [InlineData("https://example.com/acme/network")]
        [InlineData("")]
        public void PassesOtherLocationsOn(string location)
        {
            Assert.Null(TerraformModuleSource.TryParse(location, DownloadUrl));
        }
    }
}
