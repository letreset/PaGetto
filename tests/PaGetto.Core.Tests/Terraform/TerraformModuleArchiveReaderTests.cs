using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformModuleArchiveReaderTests
{
    public class ReadAsync
    {
        [Fact]
        public async Task ReadsTheReadmeOfATarGz()
        {
            using var archive = TerraformArchives.TarGz(("./main.tf", "variable \"x\" {}"), ("./README.md", "# Network"));

            var (extension, readme) = await TerraformModuleArchiveReader.ReadAsync(archive, requireConfiguration: true, default);

            Assert.Equal(".tar.gz", extension);
            Assert.Equal("# Network", readme);
            Assert.Equal(0, archive.Position);
        }

        [Fact]
        public async Task ReadsAZip()
        {
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("main.tf").Open());
                await writer.WriteAsync("output \"y\" { value = 1 }");
            }

            var (extension, readme) = await TerraformModuleArchiveReader.ReadAsync(archive, requireConfiguration: true, default);

            Assert.Equal(".zip", extension);
            Assert.Null(readme);
        }

        [Fact]
        public async Task RefusesAnArchiveWithoutConfiguration()
        {
            using var archive = TerraformArchives.TarGz(("README.md", "# Nothing"));

            var e = await Assert.ThrowsAsync<InvalidTerraformPackageException>(
                () => TerraformModuleArchiveReader.ReadAsync(archive, requireConfiguration: true, default));
            Assert.Contains("no Terraform configuration", e.Message);
        }

        [Fact]
        public async Task RefusesWhatIsNotAnArchive()
        {
            using var archive = new MemoryStream(Encoding.UTF8.GetBytes("variable \"x\" {}"));

            await Assert.ThrowsAsync<InvalidTerraformPackageException>(
                () => TerraformModuleArchiveReader.ReadAsync(archive, requireConfiguration: false, default));
        }
    }
}
