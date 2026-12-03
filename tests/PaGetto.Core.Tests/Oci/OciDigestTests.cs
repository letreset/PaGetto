using System.Text;
using PaGetto.Core.Oci;
using Xunit;

namespace PaGetto.Core.Tests.Oci;

public class OciDigestTests
{
    public class IsValid
    {
        [Theory]
        [InlineData("sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", true)]
        [InlineData("sha256:E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", false)]
        [InlineData("sha256:e3b0c442", false)]
        [InlineData("sha512:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", false)]
        [InlineData("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", false)]
        [InlineData("latest", false)]
        [InlineData(null, false)]
        public void AcceptsLowercaseSha256Digests(string digest, bool valid)
        {
            Assert.Equal(valid, OciDigest.IsValid(digest));
        }
    }

    public class Compute
    {
        [Fact]
        public void IsTheSha256OfTheContent()
        {
            Assert.Equal("sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", OciDigest.Compute([]));
            Assert.Equal("sha256:2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", OciDigest.Compute(Encoding.UTF8.GetBytes("hello")));
        }
    }
}
