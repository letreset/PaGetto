using System.Linq;
using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanVersionTests
{
    public class Compare
    {
        [Fact]
        public void OrdersAsConanDoes()
        {
            string[] expected = ["1.0-alpha", "1.0-beta", "1.0", "1.0+build", "1.2", "1.10", "2.0", "cci.20230101"];
            string[] shuffled = ["1.10", "cci.20230101", "1.0", "2.0", "1.0+build", "1.0-beta", "1.2", "1.0-alpha"];

            Assert.Equal(expected, shuffled.Order(ConanVersion.StringComparer).ToArray());
        }

        [Theory]
        [InlineData("1.2", "1.2.0")]
        [InlineData("1.2.0.0", "1.2")]
        [InlineData("01.2", "1.2")]
        public void IgnoresTrailingAndLeadingZeros(string x, string y)
        {
            Assert.Equal(0, ConanVersion.Compare(x, y));
        }
    }

    public class IsPrerelease
    {
        [Theory]
        [InlineData("1.0-rc.1", true)]
        [InlineData("1.0", false)]
        [InlineData("1.0+build-1", false)]
        public void IsADashBeforeTheBuildMetadata(string version, bool expected)
        {
            Assert.Equal(expected, ConanVersion.IsPrerelease(version));
        }
    }
}
