using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformSigningKeyTests
{
    public class Read
    {
        [Fact]
        public void ComputesTheKeyIdFromTheFingerprint()
        {
            var key = TerraformSigningKey.Read(TerraformTestKey.AsciiArmor);

            Assert.Equal(TerraformTestKey.KeyId, key.KeyId);
            Assert.DoesNotContain("\r", key.AsciiArmor);
            Assert.StartsWith("-----BEGIN PGP PUBLIC KEY BLOCK-----", key.AsciiArmor);
        }

        [Fact]
        public void AcceptsWindowsLineEndings()
        {
            var key = TerraformSigningKey.Read(TerraformTestKey.AsciiArmor.ReplaceLineEndings("\r\n"));

            Assert.Equal(TerraformTestKey.KeyId, key.KeyId);
            Assert.DoesNotContain("\r", key.AsciiArmor);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not a key")]
        [InlineData("-----BEGIN PGP PUBLIC KEY BLOCK-----\n\n!!!!\n-----END PGP PUBLIC KEY BLOCK-----")]
        [InlineData("-----BEGIN PGP PUBLIC KEY BLOCK-----\n\nAAAA\n-----END PGP PUBLIC KEY BLOCK-----")]
        public void RefusesWhatIsNotAPublicKey(string text)
        {
            Assert.Throws<InvalidTerraformPackageException>(() => TerraformSigningKey.Read(text));
        }
    }
}
