using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using PaGetto.Core.Terraform;
using Xunit;

namespace PaGetto.Core.Tests.Terraform;

public class TerraformGitHubArchiveTests
{
    public class RepackAsync
    {
        [Fact]
        public async Task StripsTheTopFolderAndKeepsTheModulesFolder()
        {
            using var repository = TerraformArchives.TarGz(
                ("modules-abc123/", null),
                ("modules-abc123/README.md", "# Repository"),
                ("modules-abc123/network/", null),
                ("modules-abc123/network/main.tf", "variable \"x\" {}"),
                ("modules-abc123/network/README.md", "# Network"),
                ("modules-abc123/storage/main.tf", "variable \"y\" {}"));
            using var module = new MemoryStream();

            await TerraformGitHubArchive.RepackAsync(repository, "network", module, default);

            module.Position = 0;
            Assert.Equal(["main.tf", "README.md"], await ReadNamesAsync(module));
        }

        [Fact]
        public async Task KeepsTheFoldersOfTheRepositoryRoot()
        {
            using var repository = TerraformArchives.TarGz(
                ("label-abc123/", null),
                ("label-abc123/.github/", null),
                ("label-abc123/main.tf", "variable \"x\" {}"));
            using var module = new MemoryStream();

            await TerraformGitHubArchive.RepackAsync(repository, null, module, default);

            module.Position = 0;
            Assert.Equal([".github/", "main.tf"], await ReadNamesAsync(module));
        }

        [Fact]
        public async Task RefusesAFolderTheRepositoryLacks()
        {
            using var repository = TerraformArchives.TarGz(("modules-abc123/main.tf", "variable \"x\" {}"));

            await Assert.ThrowsAsync<InvalidTerraformPackageException>(
                () => TerraformGitHubArchive.RepackAsync(repository, "missing", new MemoryStream(), default));
        }

        private static async Task<string[]> ReadNamesAsync(Stream tarGz)
        {
            await using var gzip = new GZipStream(tarGz, CompressionMode.Decompress);
            await using var reader = new TarReader(gzip);
            var names = new List<string>();
            while (await reader.GetNextEntryAsync() is { } entry)
            {
                names.Add(entry.Name);
            }

            return names.ToArray();
        }
    }
}
