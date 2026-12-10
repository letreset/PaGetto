using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformShaSumsTests
{
    private const string Sum = "5f3b21a0c1d2e3f405162738495a6b7c8d9e0f1a2b3c4d5e6f708192a3b4c5d6";

    public class Parse
    {
        [Fact]
        public void ReadsTheChecksumOfEachFile()
        {
            var sums = TerraformShaSums.Parse(
                $"{Sum}  terraform-provider-example_1.0.0_linux_amd64.zip\n{Sum.ToUpperInvariant()}  terraform-provider-example_1.0.0_darwin_arm64.zip\r\n");

            Assert.Equal(2, sums.Count);
            Assert.Equal(Sum, sums["terraform-provider-example_1.0.0_linux_amd64.zip"]);
            Assert.Equal(Sum, sums["terraform-provider-example_1.0.0_darwin_arm64.zip"]);
        }

        [Theory]
        [InlineData("abc  file.zip")]
        [InlineData(Sum + " *file.zip")]
        [InlineData(Sum)]
        [InlineData("zz3b21a0c1d2e3f405162738495a6b7c8d9e0f1a2b3c4d5e6f708192a3b4c5d6  file.zip")]
        public void RefusesALineThatIsNotAChecksumAndAFileName(string line)
        {
            Assert.Throws<InvalidTerraformPackageException>(() => TerraformShaSums.Parse(line));
        }
    }
}
