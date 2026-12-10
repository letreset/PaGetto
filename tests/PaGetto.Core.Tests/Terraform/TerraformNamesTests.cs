using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformNamesTests
{
    public class Addresses
    {
        [Fact]
        public void StoresModulesAndProvidersLowercased()
        {
            Assert.Equal("acme/network/aws", TerraformNames.GetModuleName("Acme", "Network", "AWS"));
            Assert.Equal("hashicorp/aws", TerraformNames.GetProviderName("HashiCorp", "aws"));
            Assert.True(TerraformNames.IsModule("acme/network/aws"));
            Assert.False(TerraformNames.IsModule("hashicorp/aws"));
        }

        [Theory]
        [InlineData("acme", true)]
        [InlineData("my_org-1", true)]
        [InlineData("-acme", false)]
        [InlineData("acme_", false)]
        [InlineData("ac/me", false)]
        public void ChecksModuleParts(string part, bool valid)
        {
            Assert.Equal(valid, TerraformNames.IsValidModulePart(part));
        }

        [Theory]
        [InlineData("aws", true)]
        [InlineData("azurerm", true)]
        [InlineData("my-cloud", false)]
        public void ChecksTheSystemOfAModule(string system, bool valid)
        {
            Assert.Equal(valid, TerraformNames.IsValidSystem(system));
        }

        [Theory]
        [InlineData("hashicorp", true)]
        [InlineData("my-provider", true)]
        [InlineData("my--provider", false)]
        [InlineData("my_provider", false)]
        [InlineData("-aws", false)]
        public void ChecksProviderParts(string part, bool valid)
        {
            Assert.Equal(valid, TerraformNames.IsValidProviderPart(part));
        }

        [Theory]
        [InlineData("1.0.0", true)]
        [InlineData("2.1.0-beta.1", true)]
        [InlineData("v1.0.0", false)]
        [InlineData("1.0", false)]
        public void TakesSemanticVersionsWithoutAV(string version, bool valid)
        {
            Assert.Equal(valid, TerraformNames.IsValidVersion(version));
        }
    }

    public class TryParseProviderZipName
    {
        [Fact]
        public void ReadsThePlatform()
        {
            Assert.True(TerraformNames.TryParseProviderZipName("terraform-provider-example_1.0.0_linux_amd64.zip", "example", "1.0.0", out var os, out var arch));

            Assert.Equal("linux", os);
            Assert.Equal("amd64", arch);
        }

        [Theory]
        [InlineData("terraform-provider-other_1.0.0_linux_amd64.zip")]
        [InlineData("terraform-provider-example_1.0.1_linux_amd64.zip")]
        [InlineData("terraform-provider-example_1.0.0_linux.zip")]
        [InlineData("terraform-provider-example_1.0.0_linux_amd64.tar.gz")]
        public void RefusesAFileOfAnotherVersionOrKind(string fileName)
        {
            Assert.False(TerraformNames.TryParseProviderZipName(fileName, "example", "1.0.0", out _, out _));
        }
    }
}
