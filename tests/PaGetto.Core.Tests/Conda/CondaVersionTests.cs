using System.Linq;
using PaGetto.Core.Conda;
using Xunit;

namespace PaGetto.Core.Tests.Conda;

public class CondaVersionTests
{
    public class CompareTo
    {
        [Fact]
        public void OrdersAsCondaDoes()
        {
            // The order of conda's own documentation of VersionOrder.
            string[] expected =
            [
                "0.4.1.rc", "0.4.1", "0.5a1", "0.5b3", "0.5c1", "0.5", "0.9.6", "0.960923", "1.0",
                "1.1dev1", "1.1_", "1.1a1", "1.1.0dev1", "1.1.a1", "1.1.0rc1", "1.1.0", "1.1.0post1", "1.1post1",
                "1996.07.12", "1!0.4.1", "1!3.1.1.6", "2!0.4.1",
            ];
            var shuffled = expected.Reverse().ToArray();

            Assert.Equal(expected, shuffled.Order(CondaVersion.StringComparer).ToArray());
        }

        [Theory]
        [InlineData("1.1", "1.1.0")]
        [InlineData("0.4", "0.4.0")]
        [InlineData("0.4.1.rc", "0.4.1.RC")]
        [InlineData("01.2", "1.2")]
        [InlineData("1.2-3", "1.2_3")]
        public void AreEqual(string x, string y)
        {
            Assert.Equal(0, CondaVersion.Parse(x).CompareTo(CondaVersion.Parse(y)));
        }

        [Fact]
        public void ComparesTheLocalVersionLast()
        {
            Assert.True(CondaVersion.Parse("1.0+2").CompareTo(CondaVersion.Parse("1.0+10")) < 0);
            Assert.True(CondaVersion.Parse("1.0+abc").CompareTo(CondaVersion.Parse("1.0.1")) < 0);
        }
    }

    public class TryParse
    {
        [Theory]
        [InlineData("")]
        [InlineData("1.0 beta")]
        [InlineData("1..0")]
        [InlineData("+1.0")]
        [InlineData("a!1.0")]
        [InlineData("1.0+a+b")]
        [InlineData("1.0-a_b")]
        public void RejectsInvalidVersions(string version)
        {
            Assert.False(CondaVersion.TryParse(version, out _));
        }

        [Theory]
        [InlineData("1.0rc1", true)]
        [InlineData("2.0.0a1", true)]
        [InlineData("1.0.dev0", true)]
        [InlineData("1.1.1w", false)]
        [InlineData("2024.1.1", false)]
        [InlineData("1.0.post1", false)]
        public void KnowsPrereleases(string version, bool expected)
        {
            Assert.Equal(expected, CondaVersion.Parse(version).IsPrerelease);
        }
    }
}
