using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using PaGetto.Core.Backup;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.Extensions;
using PaGetto.Core.Storage;
using PaGetto.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// A backup of a running server restored into an empty install, and the check of the database
/// against the storage.
/// </summary>
public class BackupIntegrationTests : IDisposable
{
    private const string NpmFeed = "npm";
    private const string NpmPackage = "backed-up-pkg";
    private const string NuGetPath = "packages/default/testdata/1.2.3/testdata.1.2.3.nupkg";
    private const string NuGetDownloadUrl = "v3/package/testdata/1.2.3/testdata.1.2.3.nupkg";
    private const string Username = "backup-user";

    private readonly ITestOutputHelper _output;
    private readonly PaGettoApplication _source;
    private readonly string _targetPath;
    private PaGettoApplication _target;

    public BackupIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        _source = new PaGettoApplication(output);
        _targetPath = Path.Combine(Path.GetTempPath(), "PaGettoTests", Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task RestoresTheFeedsPackagesAndAccountsOfARunningServer()
    {
        await SeedSourceAsync();

        using var archive = new MemoryStream();
        BackupManifest manifest;
        using (var scope = _source.Services.CreateScope())
        {
            manifest = await scope.ServiceProvider.GetRequiredService<BackupService>().CreateAsync(archive, CancellationToken.None);
        }

        Assert.True(manifest.IncludesDatabase);
        Assert.Equal("Sqlite", manifest.DatabaseType);
        Assert.True(manifest.StorageFileCount >= 3);
        Assert.Equal(0, manifest.SkippedStorageFileCount);

        archive.Position = 0;
        var result = await CreateTargetBackupService().RestoreAsync(archive, overwrite: false, CancellationToken.None);

        Assert.True(result.DatabaseRestored);
        Assert.Equal(manifest.StorageFileCount, result.StorageFileCount);
        Assert.Empty(result.ConflictingFiles);

        // The restored install starts like any other.
        _target = new PaGettoApplication(_output, inMemoryConfiguration: dict =>
        {
            dict["Database:ConnectionString"] = $"Data Source={TargetDatabasePath}";
            dict["Storage:Path"] = TargetStoragePath;
        });
        using var client = _target.CreateClient();

        using (var download = await client.GetAsync(NuGetDownloadUrl))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        using (var tarball = await client.GetAsync($"feeds/{NpmFeed}/npm/{NpmPackage}/-/{NpmPackage}-1.0.0.tgz"))
        {
            Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        }

        using (var scope = _target.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IContext>();
            Assert.True(await context.Feeds.AnyAsync(f => f.Slug == NpmFeed));
            Assert.True(await context.Users.AnyAsync(u => u.Username == Username));

            var report = await scope.ServiceProvider.GetRequiredService<StorageConsistencyChecker>().CheckAsync(CancellationToken.None);
            Assert.True(report.IsConsistent, string.Join(Environment.NewLine, report.MissingContent.Concat(report.OrphanedContent)));
        }
    }

    [Fact]
    public async Task RestoreRefusesToReplaceAnExistingDatabase()
    {
        await SeedSourceAsync();

        using var archive = new MemoryStream();
        using (var scope = _source.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<BackupService>().CreateAsync(archive, CancellationToken.None);
        }

        Directory.CreateDirectory(_targetPath);
        await File.WriteAllTextAsync(TargetDatabasePath, "existing");

        archive.Position = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateTargetBackupService().RestoreAsync(archive, overwrite: false, CancellationToken.None));
        Assert.Equal("existing", await File.ReadAllTextAsync(TargetDatabasePath));

        archive.Position = 0;
        var result = await CreateTargetBackupService().RestoreAsync(archive, overwrite: true, CancellationToken.None);
        Assert.True(result.DatabaseRestored);
        Assert.NotEqual("existing", await File.ReadAllTextAsync(TargetDatabasePath));
    }

    [Fact]
    public async Task RestoreRefusesAnArchiveThatIsNoBackup()
    {
        using var archive = new MemoryStream();
        using (new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
        }

        archive.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => CreateTargetBackupService().RestoreAsync(archive, overwrite: false, CancellationToken.None));
    }

    [Fact]
    public async Task CheckFindsMissingAndOrphanedContent()
    {
        await SeedSourceAsync();

        using var scope = _source.Services.CreateScope();
        var checker = scope.ServiceProvider.GetRequiredService<StorageConsistencyChecker>();
        var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();

        var report = await checker.CheckAsync(CancellationToken.None);
        Assert.True(report.IsConsistent, string.Join(Environment.NewLine, report.MissingContent.Concat(report.OrphanedContent)));

        const string npmArchive = $"packages/{NpmFeed}/{NpmPackage}/1.0.0/archive";
        const string orphan = "packages/default/ghost/1.0.0/ghost.1.0.0.nupkg";
        await storage.DeleteAsync(NuGetPath);
        await storage.DeleteAsync(npmArchive);
        using (var content = new MemoryStream([1, 2, 3]))
        {
            await storage.PutAsync(orphan, content, "binary/octet-stream");
        }

        report = await checker.CheckAsync(CancellationToken.None);

        Assert.Equal(2, report.MissingContent.Count);
        Assert.Contains(report.MissingContent, m => m.StartsWith(NuGetPath, StringComparison.Ordinal));
        Assert.Contains(report.MissingContent, m => m.StartsWith(npmArchive, StringComparison.Ordinal));
        Assert.Equal(orphan, Assert.Single(report.OrphanedContent));
    }

    public void Dispose()
    {
        _target?.Dispose();
        _source.Dispose();

        // Release the restored database file before removing it.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_targetPath))
        {
            Directory.Delete(_targetPath, recursive: true);
        }
    }

    private string TargetDatabasePath => Path.Combine(_targetPath, "restored.db");

    private string TargetStoragePath => Path.Combine(_targetPath, "storage");

    private async Task SeedSourceAsync()
    {
        await _source.AddPackageAsync(TestResources.GetResourceStream(TestResources.Package));

        await _source.CreateNpmFeedAsync(NpmFeed);
        using var client = _source.CreateClient();
        using (var publish = await client.PublishAsync(NpmFeed, NpmPackage, "1.0.0"))
        {
            publish.EnsureSuccessStatusCode();
        }

        using var scope = _source.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IContext>();
        context.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Username = Username,
            DisplayName = Username,
            AuthProvider = AuthProvider.Local,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        });
        await context.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>
    /// The restore runs while the server is stopped, so it gets only the configuration.
    /// </summary>
    private BackupService CreateTargetBackupService()
    {
        var database = new DatabaseOptions { Type = "Sqlite", ConnectionString = $"Data Source={TargetDatabasePath}" };
        var storage = new FileStorageService(
            Mock.Of<IOptionsSnapshot<FileSystemStorageOptions>>(o => o.Value == new FileSystemStorageOptions { Path = TargetStoragePath }));

        return new BackupService(
            Mock.Of<IContext>(),
            storage,
            Mock.Of<IOptionsSnapshot<DatabaseOptions>>(o => o.Value == database),
            new SystemTime(),
            NullLogger<BackupService>.Instance);
    }
}
