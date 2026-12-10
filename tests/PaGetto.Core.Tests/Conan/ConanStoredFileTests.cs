using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanStoredFileTests
{
    public class FileName
    {
        [Fact]
        public void PutsRecipeAndPackageFilesBelowTheirRevisions()
        {
            Assert.Equal("r1/export/conanfile.py", ConanStoredFile.ForRecipe("r1", "conanfile.py").FileName);
            Assert.Equal("r1/package/p1/v1/conan_package.tgz", ConanStoredFile.ForPackage("r1", "p1", "v1", "conan_package.tgz").FileName);
        }
    }

    public class TryParse
    {
        [Fact]
        public void ReadsARecipeFile()
        {
            Assert.True(ConanStoredFile.TryParse("r1/export/metadata/logs/build.log", out var file));

            Assert.False(file.IsPackageFile);
            Assert.Equal("r1", file.RecipeRevision);
            Assert.Equal("metadata/logs/build.log", file.Path);
        }

        [Fact]
        public void ReadsAPackageFile()
        {
            Assert.True(ConanStoredFile.TryParse("r1/package/p1/v1/conanmanifest.txt", out var file));

            Assert.True(file.IsPackageFile);
            Assert.True(file.IsManifest);
            Assert.Equal(("r1", "p1", "v1"), (file.RecipeRevision, file.PackageId, file.PackageRevision));
        }

        [Theory]
        [InlineData("conanfile.py")]
        [InlineData("r1/other/conanfile.py")]
        [InlineData("r1/package/p1/conanmanifest.txt")]
        public void RefusesOtherNames(string fileName)
        {
            Assert.False(ConanStoredFile.TryParse(fileName, out _));
        }
    }

    public class CountsAsDownload
    {
        [Fact]
        public void IsTheRecipeOrTheBinary()
        {
            Assert.True(ConanStoredFile.ForRecipe("r1", ConanStoredFile.RecipeFile).CountsAsDownload);
            Assert.True(ConanStoredFile.ForPackage("r1", "p1", "v1", ConanStoredFile.PackageArchive).CountsAsDownload);
            Assert.False(ConanStoredFile.ForRecipe("r1", ConanStoredFile.ManifestFile).CountsAsDownload);
            Assert.False(ConanStoredFile.ForPackage("r1", "p1", "v1", ConanStoredFile.InfoFile).CountsAsDownload);
        }
    }
}
