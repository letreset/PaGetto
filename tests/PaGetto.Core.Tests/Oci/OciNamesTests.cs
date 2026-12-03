using PaGetto.Core.Oci;
using Xunit;

namespace PaGetto.Core.Tests.Oci;

public class OciNamesTests
{
    public class IsValidRepository
    {
        [Theory]
        [InlineData("app", true)]
        [InlineData("team/app", true)]
        [InlineData("team/my-app.v2/web__ui", true)]
        [InlineData("a/b/c/d", true)]
        [InlineData("App", false)]
        [InlineData("-app", false)]
        [InlineData("app-", false)]
        [InlineData("team//app", false)]
        [InlineData("team/app/", false)]
        [InlineData("team/../app", false)]
        [InlineData("app___ui", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void AcceptsLowercaseComponentsSeparatedBySlashes(string name, bool valid)
        {
            Assert.Equal(valid, OciNames.IsValidRepository(name));
        }

        [Fact]
        public void AcceptsAtMost128Characters()
        {
            Assert.True(OciNames.IsValidRepository(new string('a', 128)));
            Assert.False(OciNames.IsValidRepository(new string('a', 129)));
        }
    }

    public class IsValidTag
    {
        [Theory]
        [InlineData("latest", true)]
        [InlineData("1.0.0-rc.1", true)]
        [InlineData("V1_x", true)]
        [InlineData("_internal", true)]
        [InlineData(".hidden", false)]
        [InlineData("-dash", false)]
        [InlineData("a:b", false)]
        [InlineData("a/b", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void AcceptsTheCharactersOfTheSpecification(string tag, bool valid)
        {
            Assert.Equal(valid, OciNames.IsValidTag(tag));
        }

        [Fact]
        public void AcceptsAtMost128Characters()
        {
            Assert.True(OciNames.IsValidTag(new string('a', 128)));
            Assert.False(OciNames.IsValidTag(new string('a', 129)));
        }
    }
}
