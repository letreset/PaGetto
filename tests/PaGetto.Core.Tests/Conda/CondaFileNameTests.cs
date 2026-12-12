using PaGetto.Core.Conda;
using Xunit;

namespace PaGetto.Core.Tests.Conda;

public class CondaFileNameTests
{
    public class TryParse
    {
        [Theory]
        [InlineData("numpy-2.0.0-py312h1_0.conda", "numpy", "2.0.0", "py312h1_0", true)]
        [InlineData("ca-certificates-2024.2.2-hbcca054_0.tar.bz2", "ca-certificates", "2024.2.2", "hbcca054_0", false)]
        [InlineData("_openmp_mutex-4.5-2_gnu.tar.bz2", "_openmp_mutex", "4.5", "2_gnu", false)]
        [InlineData("python-3.12.1-hab00c5b_1_cpython.conda", "python", "3.12.1", "hab00c5b_1_cpython", true)]
        public void ReadsTheNameVersionAndBuild(string fileName, string name, string version, string build, bool isCondaFormat)
        {
            Assert.True(CondaFileName.TryParse(fileName, out var parsed));

            Assert.Equal(name, parsed.Name);
            Assert.Equal(version, parsed.Version.Text);
            Assert.Equal(build, parsed.Build);
            Assert.Equal(isCondaFormat, parsed.IsCondaFormat);
            Assert.Equal(fileName[..fileName.LastIndexOf(isCondaFormat ? ".conda" : ".tar.bz2", System.StringComparison.Ordinal)], parsed.Stem);
        }

        [Theory]
        [InlineData("numpy-2.0.0.conda")]
        [InlineData("numpy-2.0.0-0.zip")]
        [InlineData("NumPy-2.0.0-0.conda")]
        [InlineData("numpy-2 0-0.conda")]
        [InlineData("../numpy-2.0.0-0.conda")]
        [InlineData("-2.0.0-0.conda")]
        public void RejectsOtherNames(string fileName)
        {
            Assert.False(CondaFileName.TryParse(fileName, out _));
        }
    }

    public class GetNameAndVersionOrNull
    {
        [Fact]
        public void SplitsAtTheLastTwoDashes()
        {
            Assert.Equal("ca-certificates/2024.2.2", CondaFileName.GetNameAndVersionOrNull("ca-certificates-2024.2.2-hbcca054_0.conda"));
            Assert.Null(CondaFileName.GetNameAndVersionOrNull("broken.conda"));
        }
    }
}
