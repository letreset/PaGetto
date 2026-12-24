using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using PaGetto.Core.Quarantine;
using PaGetto.Core.Upstream;

namespace PaGetto.Core.Migration;

/// <summary>
/// Copies the packages of a repository of Artifactory or Nexus into a feed. What the feed has is
/// not copied again, so a run that was interrupted is continued by running it again. Scoped.
/// </summary>
public partial class RepositoryImporter
{
    /// <summary>
    /// The audit event of a repository imported into a feed.
    /// </summary>
    public const string ImportedEvent = "repository_imported";

    // After this many downloads in a row that fail this way, the server is taken for unavailable.
    private const int MaxFailedDownloads = 10;

    private static readonly FeedType[] _supportedTypes = [FeedType.NuGet, FeedType.Npm, FeedType.Maven, FeedType.PyPI];

    private readonly IContext _context;
    private readonly IUpstreamClientFactory _clients;
    private readonly QuarantinePolicy _events;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RepositoryImporter> _logger;

    public RepositoryImporter(
        IContext context,
        IUpstreamClientFactory clients,
        QuarantinePolicy events,
        IServiceScopeFactory scopeFactory,
        ILogger<RepositoryImporter> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Copies the repository. Versions and files the feed has are kept, whatever its overwrite setting is.
    /// </summary>
    /// <param name="options">The repository and the feed.</param>
    /// <param name="report">Called with each file once it is done.</param>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>The number of reports by outcome.</returns>
    /// <exception cref="RepositoryImportException">The import can't start, or the server stopped answering.</exception>
    public async Task<IReadOnlyDictionary<ImportOutcome, int>> ImportAsync(RepositoryImportOptions options, Action<ImportedFile> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(report);

        var feed = await GetFeedAsync(options.Feed, cancellationToken);
        var baseUrl = GetBaseUrl(options.Url);
        IRepositoryReader reader = options.Manager == RepositoryManager.Artifactory
            ? new ArtifactoryReader(baseUrl, options.Repository)
            : new NexusReader(baseUrl, options.Repository);

        var authentication = CreateAuthentication(options);
        var source = CreateSource(options.Repository, feed.Type, reader.GetIndexUrl(feed.Type), authentication);
        using var client = _clients.CreateHttpClient(
            new MirrorOptions { Enabled = true, PackageSource = options.Url, Authentication = authentication },
            source.Id,
            authenticate: true);

        var files = (await reader.ListFilesAsync(client, feed.Type, cancellationToken))
            .Where(f => !RepositoryFileStore.IsComputed(feed.Type, f))
            .ToList();
        if (files.Count == 0)
        {
            throw new RepositoryImportException($"The server lists no packages in '{options.Repository}': it is empty, doesn't exist, or the account may not read it.");
        }

        var counts = Enum.GetValues<ImportOutcome>().ToDictionary(o => o, _ => 0);
        void Count(ImportedFile file)
        {
            counts[file.Outcome]++;
            report(file);
        }

        try
        {
            await ImportFilesAsync(client, feed, source, files, Count, cancellationToken);
        }
        finally
        {
            // What an interrupted run copied stays, so it is recorded as well.
            if (counts[ImportOutcome.Copied] > 0)
            {
                await _events.RecordAsync(
                    ImportedEvent,
                    feed.Slug,
                    null,
                    null,
                    options.Actor,
                    FormattableString.Invariant($"Copied {counts[ImportOutcome.Copied]} files from the {options.Manager} repository {options.Repository}."),
                    null,
                    CancellationToken.None);
            }
        }

        return counts;
    }

    private async Task ImportFilesAsync(HttpClient client, Feed feed, Feed source, List<RepositoryFile> files, Action<ImportedFile> report, CancellationToken cancellationToken)
    {
        var failedDownloads = 0;

        // The files of a package together, so what the repository's index knows is read once for all.
        foreach (var package in files.GroupBy(f => RepositoryFileStore.GetIndexedNameOrNull(feed.Type, f)))
        {
            var stored = false;
            foreach (var file in package.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();

                ImportedFile imported;
                try
                {
                    imported = await ImportFileAsync(client, feed, source, file, cancellationToken);
                    failedDownloads = 0;
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogImportFailed(e, file.Path, feed.Slug);
                    imported = new ImportedFile(file.Path, ImportOutcome.Failed, e.Message);
                    failedDownloads = IsServerUnavailable(e) ? failedDownloads + 1 : 0;
                }

                report(imported);
                stored |= imported.Outcome is ImportOutcome.Copied or ImportOutcome.AlreadyThere;

                if (failedDownloads >= MaxFailedDownloads)
                {
                    throw new RepositoryImportException($"The last {MaxFailedDownloads} downloads failed. Run the import again once the server answers; it continues where it stopped.");
                }
            }

            if (stored && package.Key != null)
            {
                await CopyIndexAsync(feed, source, package.Key, report, cancellationToken);
            }
        }
    }

    private async Task<ImportedFile> ImportFileAsync(HttpClient client, Feed feed, Feed source, RepositoryFile file, CancellationToken cancellationToken)
    {
        if (RepositoryFileStore.GetSkipReasonOrNull(feed.Type, file) is { } reason)
        {
            return new ImportedFile(file.Path, ImportOutcome.Skipped, reason);
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<RepositoryFileStore>();
        if (await store.FindOrNullAsync(feed, file, cancellationToken) is { } found)
        {
            return found;
        }

        using var content = await DownloadAsync(client, file, cancellationToken);

        return await store.StoreAsync(feed, source, file, content, cancellationToken);
    }

    private async Task CopyIndexAsync(Feed feed, Feed source, string name, Action<ImportedFile> report, CancellationToken cancellationToken)
    {
        string failure;
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            failure = await scope.ServiceProvider.GetRequiredService<RepositoryFileStore>().CopyIndexAsync(feed, source, name, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogImportFailed(e, name, feed.Slug);
            failure = e.Message;
        }

        if (failure != null)
        {
            report(new ImportedFile(name, ImportOutcome.Failed, failure));
        }
    }

    private static async Task<ArtifactFileContent> DownloadAsync(HttpClient client, RepositoryFile file, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var content = await ArtifactFileContent.ReadAsync(body, long.MaxValue, cancellationToken);
        if (!file.Matches(content.Sha1, content.Sha256))
        {
            content.Dispose();
            throw new InvalidDataException("The download doesn't match the checksum the server lists.");
        }

        return content;
    }

    /// <summary>
    /// Whether the next download is likely to fail as well: the server can't be reached or no
    /// longer accepts the credentials. Any other answer is about the one file.
    /// </summary>
    private static bool IsServerUnavailable(Exception exception)
    {
        return exception is TaskCanceledException or HttpRequestException { StatusCode: null or HttpStatusCode.Unauthorized };
    }

    private async Task<Feed> GetFeedAsync(string slug, CancellationToken cancellationToken)
    {
        var feed = await _context.Feeds.AsNoTracking().FirstOrDefaultAsync(f => f.Slug == slug, cancellationToken)
            ?? throw new RepositoryImportException($"There is no feed '{slug}'. Create it on Admin > Feeds, with the type of the repository.");
        if (feed.IsGroup)
        {
            throw new RepositoryImportException($"Feed '{slug}' is a group, which has no packages of its own; import into one of its members.");
        }

        if (!_supportedTypes.Contains(feed.Type))
        {
            throw new RepositoryImportException($"Feed '{slug}' is a {FeedTypeRegistry.GetKey(feed.Type)} feed. Repositories can be imported into feeds of these types: {string.Join(", ", _supportedTypes)}.");
        }

        return feed;
    }

    private static string GetBaseUrl(Uri url)
    {
        if (url is not { IsAbsoluteUri: true } || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            throw new RepositoryImportException("The server's URL must start with http:// or https://.");
        }

        return url.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>
    /// The repository as a feed that mirrors it, which is how the upstream clients read its index.
    /// It is never stored.
    /// </summary>
    private static Feed CreateSource(string repository, FeedType type, string indexUrl, MirrorAuthenticationOptions authentication)
    {
        return new Feed
        {
            Id = Guid.NewGuid(),
            Slug = repository,
            Type = type,

            // Every version of a package asks for the package's listing.
            UpstreamListingCacheSeconds = 300,
            Mirrors =
            [
                new FeedMirror
                {
                    Enabled = true,
                    PackageSource = indexUrl,
                    AuthType = authentication?.Type,
                    AuthUsername = authentication?.Username,
                    AuthPassword = authentication?.Password,
                    AuthToken = authentication?.Token,
                },
            ],
        };
    }

    private static MirrorAuthenticationOptions CreateAuthentication(RepositoryImportOptions options)
    {
        if (!string.IsNullOrEmpty(options.Token))
        {
            return new MirrorAuthenticationOptions { Type = MirrorAuthenticationType.Bearer, Token = options.Token };
        }

        return string.IsNullOrEmpty(options.Username)
            ? null
            : new MirrorAuthenticationOptions { Type = MirrorAuthenticationType.Basic, Username = options.Username, Password = options.Password };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to import {Path} into feed {FeedSlug}")]
    private partial void LogImportFailed(Exception exception, string path, string feedSlug);
}
