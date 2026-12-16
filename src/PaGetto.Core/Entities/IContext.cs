using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace PaGetto.Core.Entities;

public interface IContext
{
    DatabaseFacade Database { get; }

    DbSet<Feed> Feeds { get; set; }
    DbSet<FeedGroupMember> FeedGroupMembers { get; set; }
    DbSet<ReplicatedItem> ReplicatedItems { get; set; }
    DbSet<Package> Packages { get; set; }
    DbSet<PackageDependency> PackageDependencies { get; set; }
    DbSet<TargetFramework> TargetFrameworks { get; set; }
    DbSet<Artifact> Artifacts { get; set; }
    DbSet<ArtifactVersion> ArtifactVersions { get; set; }
    DbSet<ArtifactTag> ArtifactTags { get; set; }
    DbSet<ArtifactFile> ArtifactFiles { get; set; }
    DbSet<User> Users { get; set; }
    DbSet<PersonalAccessToken> PersonalAccessTokens { get; set; }
    DbSet<Group> Groups { get; set; }
    DbSet<UserGroup> UserGroups { get; set; }
    DbSet<FeedPermission> FeedPermissions { get; set; }
    DbSet<AuditEvent> AuditEvents { get; set; }
    DbSet<PackageVulnerability> PackageVulnerabilities { get; set; }
    DbSet<MaliciousPackage> MaliciousPackages { get; set; }
    DbSet<MaliciousPackageAllowance> MaliciousPackageAllowances { get; set; }
    DbSet<MaliciousPackageSource> MaliciousPackageSources { get; set; }

    /// <summary>
    /// Check whether a <see cref="DbUpdateException"/> is due to a SQL unique constraint violation.
    /// </summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>Whether the exception was caused to SQL unique constraint violation.</returns>
    bool IsUniqueConstraintViolationException(DbUpdateException exception);

    /// <summary>
    /// Whether this database engine supports LINQ "Take" in subqueries.
    /// </summary>
    bool SupportsLimitInSubqueries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Applies any pending migrations for the context to the database.
    /// Creates the database if it does not already exist.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the task.</param>
    /// <returns>A task that completes once migrations are applied.</returns>
    Task RunMigrationsAsync(CancellationToken cancellationToken);
}
