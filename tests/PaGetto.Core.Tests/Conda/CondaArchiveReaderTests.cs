using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Conda;
using PaGetto.Core.Tests.Support;
using Xunit;

namespace PaGetto.Core.Tests.Conda;

public class CondaArchiveReaderTests
{
    public class ReadAsync
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ReadsTheIndexAndAboutOfBothFormats(bool condaFormat)
        {
            var package = CondaPackageBuilder.Create("hello", "1.0.0", subdir: "linux-64", condaFormat: condaFormat, depends: ["python >=3.12"], description: "Says hello.");

            var archive = await ReadPackageAsync(package, CondaPackageBuilder.FileName("hello", "1.0.0", condaFormat: condaFormat));

            Assert.Equal("hello", archive.Index["name"]!.GetValue<string>());
            Assert.Equal("linux-64", archive.Index["subdir"]!.GetValue<string>());
            Assert.Equal("python >=3.12", archive.Index["depends"]![0]!.GetValue<string>());
            Assert.Equal("Says hello.", archive.About!["description"]!.GetValue<string>());
        }

        [Fact]
        public async Task RejectsAPackageWithoutAnIndex()
        {
            var package = CondaPackageBuilder.CreateTarBz2(new Dictionary<string, byte[]> { ["share/hello.txt"] = Encoding.UTF8.GetBytes("Hello") });

            var e = await Assert.ThrowsAsync<InvalidCondaPackageException>(() => ReadPackageAsync(package, "hello-1.0.0-0.tar.bz2"));

            Assert.Contains("info/index.json", e.Message);
        }

        [Fact]
        public async Task RejectsACondaPackageWithoutItsInfoTarball()
        {
            var package = CondaPackageBuilder.CreateConda("other-1.0.0-0", new Dictionary<string, byte[]>(), new Dictionary<string, byte[]>());

            var e = await Assert.ThrowsAsync<InvalidCondaPackageException>(() => ReadPackageAsync(package, "hello-1.0.0-0.conda"));

            Assert.Contains("info-hello-1.0.0-0.tar.zst", e.Message);
        }

        [Theory]
        [InlineData("hello-1.0.0-0.conda")]
        [InlineData("hello-1.0.0-0.tar.bz2")]
        public async Task RejectsOtherFiles(string fileName)
        {
            await Assert.ThrowsAsync<InvalidCondaPackageException>(() => ReadPackageAsync(Encoding.UTF8.GetBytes("not a package"), fileName));
        }

        private static async Task<CondaArchive> ReadPackageAsync(byte[] package, string fileName)
        {
            Assert.True(CondaFileName.TryParse(fileName, out var parsed));
            using var stream = new MemoryStream(package);
            return await CondaArchiveReader.ReadAsync(stream, parsed, CancellationToken.None);
        }
    }
}
