using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Entities.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PaGetto.Core.Entities;

public abstract class AbstractContext<TContext> : DbContext, IContext where TContext : DbContext
{
    public const int DefaultMaxStringLength = 4000;
    public const int MaxWebhookSecretLength = 256;

    /// <summary>
    /// The length of a feed's replication URL, token and result. Shorter than the other texts, since
    /// the columns of a MySQL row may not have more than 65535 bytes together.
    /// </summary>
    public const int MaxReplicationTextLength = 1000;

    public const int MaxPackageIdLength = 128;
    public const int MaxPackageVersionLength = 64;
    public const int MaxPackageMinClientVersionLength = 44;
    public const int MaxPackageLanguageLength = 20;
    public const int MaxPackageTitleLength = 256;
    public const int MaxPackageTypeNameLength = 512;
    public const int MaxPackageTypeVersionLength = 64;
    public const int MaxRepositoryTypeLength = 100;
    public const int MaxTargetFrameworkLength = 256;
    public const int MaxLicenseExpressionLength = 500;

    public const int MaxPackageDependencyVersionRangeLength = 256;

    public const int MaxArtifactVersionLength = 128;
    public const int MaxArtifactTagLength = 128;
    public const int MaxContentHashLength = 128;
    public const int MaxArtifactFileNameLength = 256;

    public const int MaxAdvisoryIdLength = 128;
    public const int MaxAdvisorySummaryLength = 1000;
    public const int MaxEcosystemLength = 32;
    public const int MaxMaliciousPackageNameLength = 256;

    public const int MaxUsernameLength = 256;
    public const int MaxDisplayNameLength = 256;
    public const int MaxEntraObjectIdLength = 128;
    public const int MaxEmailLength = 256;
    public const int MaxPasswordHashLength = 256;
    public const int MaxTokenNameLength = 256;
    public const int MaxTokenHashLength = 128;
    public const int MaxTokenPrefixLength = 8;
    public const int MaxGroupNameLength = 256;
    public const int MaxAppRoleValueLength = 128;
    public const int MaxFeedIdLength = 128;
    public const int MaxAuditEventNameLength = 128;
    public const int MaxIpAddressLength = 64;

    /// <summary>
    /// The name suffix of the migration that adds the normalized username and group name columns.
    /// </summary>
    public const string NormalizedNamesMigrationSuffix = "_AddNormalizedUserAndGroupNames";

    /// <summary>
    /// The name suffix of the migration that creates the Users and Groups tables.
    /// </summary>
    public const string AuthEntitiesMigrationSuffix = "_AddAuthEntities";

    protected AbstractContext(DbContextOptions<TContext> efOptions)
        : base(efOptions)
    { }

    public DbSet<Feed> Feeds { get; set; }
    public DbSet<FeedMirror> FeedMirrors { get; set; }
    public DbSet<FeedGroupMember> FeedGroupMembers { get; set; }
    public DbSet<ReplicatedItem> ReplicatedItems { get; set; }
    public DbSet<Package> Packages { get; set; }
    public DbSet<PackageDependency> PackageDependencies { get; set; }
    public DbSet<PackageType> PackageTypes { get; set; }
    public DbSet<TargetFramework> TargetFrameworks { get; set; }
    public DbSet<Artifact> Artifacts { get; set; }
    public DbSet<ArtifactVersion> ArtifactVersions { get; set; }
    public DbSet<ArtifactTag> ArtifactTags { get; set; }
    public DbSet<ArtifactFile> ArtifactFiles { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<PersonalAccessToken> PersonalAccessTokens { get; set; }
    public DbSet<Group> Groups { get; set; }
    public DbSet<UserGroup> UserGroups { get; set; }
    public DbSet<FeedPermission> FeedPermissions { get; set; }
    public DbSet<AuditEvent> AuditEvents { get; set; }
    public DbSet<PackageVulnerability> PackageVulnerabilities { get; set; }
    public DbSet<MaliciousPackage> MaliciousPackages { get; set; }
    public DbSet<MaliciousPackageAllowance> MaliciousPackageAllowances { get; set; }
    public DbSet<MaliciousPackageSource> MaliciousPackageSources { get; set; }

    public Task<int> SaveChangesAsync() => SaveChangesAsync(default);

    public virtual async Task RunMigrationsAsync(CancellationToken cancellationToken)
    {
        // The migration that makes usernames and group names unique regardless of case fills the
        // normalized columns with SQL UPPER(), which only folds ASCII on some databases. Names that
        // differ only in case are reported before it runs, and the columns are normalized in .NET after.
        // Both steps need the Users and Groups tables, which a database from before AddAuthEntities
        // doesn't have yet; it has no names to check either.
        var pending = await Database.GetPendingMigrationsAsync(cancellationToken);
        var addsNormalizedNames = pending.Any(m => m.EndsWith(NormalizedNamesMigrationSuffix, StringComparison.Ordinal))
            && (await Database.GetAppliedMigrationsAsync(cancellationToken))
                .Any(m => m.EndsWith(AuthEntitiesMigrationSuffix, StringComparison.Ordinal));

        if (addsNormalizedNames)
        {
            await ThrowOnNamesDifferingOnlyInCaseAsync(cancellationToken);
        }

        await Database.MigrateAsync(cancellationToken);

        if (addsNormalizedNames)
        {
            await NormalizeNamesAsync(cancellationToken);
        }
    }

    private async Task ThrowOnNamesDifferingOnlyInCaseAsync(CancellationToken cancellationToken)
    {
        var usernames = await Users.Select(u => u.Username).ToListAsync(cancellationToken);
        var groupNames = await Groups.Select(g => g.Name).ToListAsync(cancellationToken);

        var conflicts = FindConflicts("Usernames", usernames, User.NormalizeUsername)
            .Concat(FindConflicts("Group names", groupNames, Group.NormalizeName))
            .ToList();

        if (conflicts.Count > 0)
        {
            throw new InvalidOperationException(
                "Usernames and group names must be unique regardless of case. Rename or delete all but one of each of these, " +
                "then start PaGetto again: " + string.Join("; ", conflicts) + ".");
        }
    }

    private static IEnumerable<string> FindConflicts(string kind, IEnumerable<string> names, Func<string, string> normalize)
    {
        return names
            .GroupBy(normalize)
            .Where(g => g.Count() > 1)
            .Select(g => $"{kind} {string.Join(", ", g.Select(n => $"'{n}'"))}");
    }

    private async Task NormalizeNamesAsync(CancellationToken cancellationToken)
    {
        foreach (var user in await Users.ToListAsync(cancellationToken))
        {
            var normalized = User.NormalizeUsername(user.Username);
            if (user.NormalizedUsername != normalized) user.NormalizedUsername = normalized;
        }

        foreach (var group in await Groups.ToListAsync(cancellationToken))
        {
            var normalized = Group.NormalizeName(group.Name);
            if (group.NormalizedName != normalized) group.NormalizedName = normalized;
        }

        await SaveChangesAsync(cancellationToken);
    }

    public abstract bool IsUniqueConstraintViolationException(DbUpdateException exception);

    public virtual bool SupportsLimitInSubqueries => true;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Feed>(BuildFeedEntity);
        builder.Entity<FeedMirror>(BuildFeedMirrorEntity);
        builder.Entity<FeedGroupMember>(BuildFeedGroupMemberEntity);
        builder.Entity<ReplicatedItem>(BuildReplicatedItemEntity);
        builder.Entity<Package>(BuildPackageEntity);
        builder.Entity<PackageDependency>(BuildPackageDependencyEntity);
        builder.Entity<PackageType>(BuildPackageTypeEntity);
        builder.Entity<TargetFramework>(BuildTargetFrameworkEntity);
        builder.Entity<Artifact>(BuildArtifactEntity);
        builder.Entity<ArtifactVersion>(BuildArtifactVersionEntity);
        builder.Entity<ArtifactTag>(BuildArtifactTagEntity);
        builder.Entity<ArtifactFile>(BuildArtifactFileEntity);
        builder.Entity<User>(BuildUserEntity);
        builder.Entity<PersonalAccessToken>(BuildPersonalAccessTokenEntity);
        builder.Entity<Group>(BuildGroupEntity);
        builder.Entity<UserGroup>(BuildUserGroupEntity);
        builder.Entity<FeedPermission>(BuildFeedPermissionEntity);
        builder.Entity<AuditEvent>(BuildAuditEventEntity);
        builder.Entity<PackageVulnerability>(BuildPackageVulnerabilityEntity);
        builder.Entity<MaliciousPackage>(BuildMaliciousPackageEntity);
        builder.Entity<MaliciousPackageAllowance>(BuildMaliciousPackageAllowanceEntity);
        builder.Entity<MaliciousPackageSource>(BuildMaliciousPackageSourceEntity);
    }

    private void BuildFeedEntity(EntityTypeBuilder<Feed> feed)
    {
        feed.HasKey(f => f.Id);
        feed.HasIndex(f => f.Slug).IsUnique();

        feed.Property(f => f.Slug)
            .HasMaxLength(MaxFeedIdLength)
            .IsRequired();

        feed.Property(f => f.Name)
            .HasMaxLength(MaxPackageTitleLength)
            .IsRequired();

        feed.Property(f => f.Description)
            .HasMaxLength(DefaultMaxStringLength);

        feed.Property(f => f.WebhookUrl)
            .HasMaxLength(DefaultMaxStringLength);

        feed.Property(f => f.WebhookSecret)
            .HasMaxLength(MaxWebhookSecretLength);

        feed.Property(f => f.ReplicationUrl)
            .HasMaxLength(MaxReplicationTextLength);

        feed.Property(f => f.ReplicationUsername)
            .HasMaxLength(MaxUsernameLength);

        feed.Property(f => f.ReplicationToken)
            .HasMaxLength(MaxReplicationTextLength);

        feed.Property(f => f.ReplicationWebhookSecret)
            .HasMaxLength(MaxWebhookSecretLength);

        feed.Property(f => f.ReplicationLastResult)
            .HasMaxLength(MaxReplicationTextLength);

        feed.Property(f => f.ReplicationLastFailed).IsRequired().HasDefaultValue(false);

        feed.Property(f => f.SortOrder).IsRequired().HasDefaultValue(0);
        feed.Property(f => f.Type).IsRequired().HasDefaultValue(FeedType.NuGet);

        feed.Property(f => f.CreatedAtUtc).IsRequired();
        feed.Property(f => f.UpdatedAtUtc).IsRequired();

        feed.HasMany(f => f.Packages)
            .WithOne(p => p.Feed)
            .HasForeignKey(p => p.FeedId)
            .OnDelete(DeleteBehavior.Restrict);

        feed.HasMany(f => f.Mirrors)
            .WithOne(m => m.Feed)
            .HasForeignKey(m => m.FeedId)
            .OnDelete(DeleteBehavior.Cascade);

        feed.HasMany<Artifact>()
            .WithOne(a => a.Feed)
            .HasForeignKey(a => a.FeedId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildFeedMirrorEntity(EntityTypeBuilder<FeedMirror> mirror)
    {
        mirror.HasKey(m => m.Id);
        mirror.HasIndex(m => new { m.FeedId, m.SortOrder });

        mirror.Property(m => m.PackageSource).IsRequired();
    }

    private void BuildFeedGroupMemberEntity(EntityTypeBuilder<FeedGroupMember> member)
    {
        member.HasKey(m => m.Id);
        member.HasIndex(m => new { m.GroupFeedId, m.MemberFeedId }).IsUnique();
        member.HasIndex(m => m.MemberFeedId);

        member.HasOne(m => m.GroupFeed)
            .WithMany(f => f.GroupMembers)
            .HasForeignKey(m => m.GroupFeedId)
            .OnDelete(DeleteBehavior.Cascade);

        // Not cascaded by the database: SQL Server refuses a second cascade path to the same
        // table. FeedService removes a deleted feed's memberships itself.
        member.HasOne(m => m.MemberFeed)
            .WithMany()
            .HasForeignKey(m => m.MemberFeedId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private void BuildReplicatedItemEntity(EntityTypeBuilder<ReplicatedItem> item)
    {
        item.HasKey(i => i.Key);
        item.HasIndex(i => i.FeedId);

        item.Property(i => i.Name).HasMaxLength(MaxPackageIdLength).IsRequired();
        item.Property(i => i.Item).HasMaxLength(MaxArtifactVersionLength).IsRequired();
        item.Property(i => i.Value).HasMaxLength(MaxArtifactVersionLength).IsRequired();

        item.HasOne<Feed>()
            .WithMany()
            .HasForeignKey(i => i.FeedId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildPackageEntity(EntityTypeBuilder<Package> package)
    {
        package.HasKey(p => p.Key);
        package.HasIndex(p => new { p.FeedId, p.Id });
        package.HasIndex(p => new { p.FeedId, p.Id, p.NormalizedVersionString })
            .IsUnique();
        package.HasIndex(p => p.VulnerabilitiesScannedAtUtc);
        package.Property(p => p.QuarantineReason).HasMaxLength(DefaultMaxStringLength);
        package.Property(p => p.DeletedBy).HasMaxLength(DefaultMaxStringLength);
        package.HasIndex(p => p.DeletedAtUtc);

        // A quarantined version and a version in the recycle bin are neither served nor listed;
        // code that must see them says IgnoreQueryFilters.
        package.HasQueryFilter(p => p.QuarantinedAtUtc == null && p.DeletedAtUtc == null);

        package.Property(p => p.Id)
            .HasMaxLength(MaxPackageIdLength)
            .IsRequired();

        package.Property(p => p.NormalizedVersionString)
            .HasColumnName("Version")
            .HasMaxLength(MaxPackageVersionLength)
            .IsRequired();

        package.Property(p => p.OriginalVersionString)
            .HasColumnName("OriginalVersion")
            .HasMaxLength(MaxPackageVersionLength);

        package.Property(p => p.ReleaseNotes)
            .HasColumnName("ReleaseNotes");

        package.Property(p => p.Authors)
            .HasMaxLength(DefaultMaxStringLength)
            .HasConversion(StringArrayToJsonConverter.Instance)
            .Metadata.SetValueComparer(StringArrayComparer.Instance);

        package.Property(p => p.IconUrl)
            .HasConversion(UriToStringConverter.Instance)
            .HasMaxLength(DefaultMaxStringLength);

        package.Property(p => p.LicenseUrl)
            .HasConversion(UriToStringConverter.Instance)
            .HasMaxLength(DefaultMaxStringLength);

        package.Property(p => p.ProjectUrl)
            .HasConversion(UriToStringConverter.Instance)
            .HasMaxLength(DefaultMaxStringLength);

        package.Property(p => p.RepositoryUrl)
            .HasConversion(UriToStringConverter.Instance)
            .HasMaxLength(DefaultMaxStringLength);

        package.Property(p => p.Tags)
            .HasMaxLength(DefaultMaxStringLength)
            .HasConversion(StringArrayToJsonConverter.Instance)
            .Metadata.SetValueComparer(StringArrayComparer.Instance);

        package.Property(p => p.Description).HasMaxLength(DefaultMaxStringLength);
        package.Property(p => p.Language).HasMaxLength(MaxPackageLanguageLength);
        package.Property(p => p.MinClientVersion).HasMaxLength(MaxPackageMinClientVersionLength);
        package.Property(p => p.Summary).HasMaxLength(DefaultMaxStringLength);
        package.Property(p => p.Title).HasMaxLength(MaxPackageTitleLength);
        package.Property(p => p.Copyright).HasMaxLength(DefaultMaxStringLength);
        package.Property(p => p.LicenseExpression).HasMaxLength(MaxLicenseExpressionLength);
        package.Property(p => p.RepositoryType).HasMaxLength(MaxRepositoryTypeLength);
        package.Property(p => p.CachedFrom).HasMaxLength(DefaultMaxStringLength);

        package.Ignore(p => p.Version);
        package.Ignore(p => p.IconUrlString);
        package.Ignore(p => p.LicenseUrlString);
        package.Ignore(p => p.ProjectUrlString);
        package.Ignore(p => p.RepositoryUrlString);

        // TODO: This is needed to make the dependency to package relationship required.
        // Unfortunately, this would generate a migration that drops a foreign key, which
        // isn't supported by SQLite. The migrations will be need to be recreated for this.
        // Consumers will need to recreate their database and reindex all their packages.
        //package.HasMany(p => p.Dependencies)
        //    .WithOne(d => d.Package)
        //    .IsRequired();

        package.HasMany(p => p.PackageTypes)
            .WithOne(d => d.Package)
            .IsRequired();

        package.HasMany(p => p.TargetFrameworks)
            .WithOne(d => d.Package)
            .IsRequired();

        package.Property(p => p.RowVersion).IsRowVersion();
    }

    private void BuildArtifactEntity(EntityTypeBuilder<Artifact> artifact)
    {
        artifact.HasKey(a => a.Key);
        artifact.HasIndex(a => new { a.FeedId, a.Name }).IsUnique();

        artifact.Property(a => a.Name)
            .HasMaxLength(MaxPackageIdLength)
            .IsRequired();

        artifact.Property(a => a.CreatedAtUtc).IsRequired();

        artifact.HasMany(a => a.Versions)
            .WithOne(v => v.Artifact)
            .HasForeignKey(v => v.ArtifactKey)
            .OnDelete(DeleteBehavior.Cascade);

        artifact.HasMany(a => a.Tags)
            .WithOne(t => t.Artifact)
            .HasForeignKey(t => t.ArtifactKey)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildArtifactTagEntity(EntityTypeBuilder<ArtifactTag> tag)
    {
        tag.HasKey(t => t.Key);
        tag.HasIndex(t => new { t.ArtifactKey, t.Name }).IsUnique();

        tag.Property(t => t.Name)
            .HasMaxLength(MaxArtifactTagLength)
            .IsRequired();

        tag.Property(t => t.Version)
            .HasMaxLength(MaxArtifactVersionLength)
            .IsRequired();
    }

    private void BuildArtifactVersionEntity(EntityTypeBuilder<ArtifactVersion> version)
    {
        version.HasKey(v => v.Key);
        version.HasIndex(v => new { v.ArtifactKey, v.NormalizedVersion }).IsUnique();

        version.Property(v => v.Version)
            .HasMaxLength(MaxArtifactVersionLength)
            .IsRequired();

        version.Property(v => v.NormalizedVersion)
            .HasMaxLength(MaxArtifactVersionLength)
            .IsRequired();

        version.Property(v => v.Description).HasMaxLength(DefaultMaxStringLength);
        version.Property(v => v.ContentHash).HasMaxLength(MaxContentHashLength);
        version.Property(v => v.CachedFrom).HasMaxLength(DefaultMaxStringLength);
        version.HasIndex(v => v.VulnerabilitiesScannedAtUtc);
        version.Property(v => v.QuarantineReason).HasMaxLength(DefaultMaxStringLength);
        version.Property(v => v.DeletedBy).HasMaxLength(DefaultMaxStringLength);
        version.HasIndex(v => v.DeletedAtUtc);

        // A quarantined version and a version in the recycle bin are neither served nor listed;
        // code that must see them says IgnoreQueryFilters.
        version.HasQueryFilter(v => v.QuarantinedAtUtc == null && v.DeletedAtUtc == null);

        version.HasMany(v => v.Files)
            .WithOne(f => f.ArtifactVersion)
            .HasForeignKey(f => f.ArtifactVersionKey)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildArtifactFileEntity(EntityTypeBuilder<ArtifactFile> file)
    {
        file.HasKey(f => f.Key);
        file.HasIndex(f => new { f.ArtifactVersionKey, f.FileName }).IsUnique();

        file.Property(f => f.FileName)
            .HasMaxLength(MaxArtifactFileNameLength)
            .IsRequired();

        file.Property(f => f.Sha1).HasMaxLength(40).IsRequired();
        file.Property(f => f.Md5).HasMaxLength(32).IsRequired();
        file.Property(f => f.Sha256).HasMaxLength(64).IsRequired();
        file.Property(f => f.Sha512).HasMaxLength(128).IsRequired();
        file.Property(f => f.CreatedAtUtc).IsRequired();

        // Matches the filter of its version, so a quarantined or deleted version's files are left out with it.
        file.HasQueryFilter(f => f.ArtifactVersion.QuarantinedAtUtc == null && f.ArtifactVersion.DeletedAtUtc == null);
    }

    private void BuildPackageDependencyEntity(EntityTypeBuilder<PackageDependency> dependency)
    {
        dependency.HasKey(d => d.Key);
        dependency.HasIndex(d => d.Id);

        dependency.Property(d => d.Id).HasMaxLength(MaxPackageIdLength);
        dependency.Property(d => d.VersionRange).HasMaxLength(MaxPackageDependencyVersionRangeLength);
        dependency.Property(d => d.TargetFramework).HasMaxLength(MaxTargetFrameworkLength);
    }

    private void BuildPackageTypeEntity(EntityTypeBuilder<PackageType> type)
    {
        type.HasKey(d => d.Key);
        type.HasIndex(d => d.Name);

        type.Property(d => d.Name).HasMaxLength(MaxPackageTypeNameLength);
        type.Property(d => d.Version).HasMaxLength(MaxPackageTypeVersionLength);

        // Matches the filter of its package (see BuildPackageEntity).
        type.HasQueryFilter(d => d.Package.QuarantinedAtUtc == null && d.Package.DeletedAtUtc == null);
    }

    private void BuildTargetFrameworkEntity(EntityTypeBuilder<TargetFramework> targetFramework)
    {
        targetFramework.HasKey(f => f.Key);
        targetFramework.HasIndex(f => f.Moniker);

        targetFramework.Property(f => f.Moniker).HasMaxLength(MaxTargetFrameworkLength);

        // Matches the filter of its package (see BuildPackageEntity).
        targetFramework.HasQueryFilter(f => f.Package.QuarantinedAtUtc == null && f.Package.DeletedAtUtc == null);
    }

    private void BuildUserEntity(EntityTypeBuilder<User> user)
    {
        user.HasKey(u => u.Id);
        user.HasIndex(u => u.NormalizedUsername).IsUnique();
        user.HasIndex(u => u.EntraObjectId).IsUnique();

        user.Property(u => u.Username)
            .HasMaxLength(MaxUsernameLength)
            .IsRequired();

        user.Property(u => u.NormalizedUsername)
            .HasMaxLength(MaxUsernameLength);

        user.Property(u => u.DisplayName)
            .HasMaxLength(MaxDisplayNameLength)
            .IsRequired();

        user.Property(u => u.AuthProvider)
            .IsRequired();

        user.Property(u => u.EntraObjectId)
            .HasMaxLength(MaxEntraObjectIdLength);

        user.Property(u => u.Email)
            .HasMaxLength(MaxEmailLength);

        user.Property(u => u.PasswordHash)
            .HasMaxLength(MaxPasswordHashLength);

        user.Property(u => u.IsEnabled)
            .IsRequired()
            .HasDefaultValue(true);

        user.Property(u => u.IsAdmin)
            .IsRequired()
            .HasDefaultValue(false);

        user.Property(u => u.CanLoginToUI)
            .IsRequired();

        user.Property(u => u.MustChangePassword)
            .IsRequired()
            .HasDefaultValue(false);

        user.Property(u => u.FailedLoginCount)
            .IsRequired()
            .HasDefaultValue(0);

        user.Property(u => u.CreatedAtUtc).IsRequired();
        user.Property(u => u.UpdatedAtUtc).IsRequired();

        user.HasOne(u => u.CreatedByUser)
            .WithMany()
            .HasForeignKey(u => u.CreatedByUserId)
            .OnDelete(DeleteBehavior.ClientSetNull);

        user.HasMany(u => u.PersonalAccessTokens)
            .WithOne(t => t.User)
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        user.HasMany(u => u.UserGroups)
            .WithOne(ug => ug.User)
            .HasForeignKey(ug => ug.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildPersonalAccessTokenEntity(EntityTypeBuilder<PersonalAccessToken> token)
    {
        token.HasKey(t => t.Id);
        token.HasIndex(t => t.TokenHash).IsUnique();
        token.HasIndex(t => new { t.UserId, t.Name }).IsUnique();

        token.Property(t => t.Name)
            .HasMaxLength(MaxTokenNameLength)
            .IsRequired();

        token.Property(t => t.TokenHash)
            .HasMaxLength(MaxTokenHashLength)
            .IsRequired();

        token.Property(t => t.TokenPrefix)
            .HasMaxLength(MaxTokenPrefixLength)
            .IsRequired();

        token.Property(t => t.ExpiresAtUtc).IsRequired();
        token.Property(t => t.CreatedAtUtc).IsRequired();
        token.Property(t => t.IsRevoked).IsRequired().HasDefaultValue(false);
    }

    private void BuildGroupEntity(EntityTypeBuilder<Group> group)
    {
        group.HasKey(g => g.Id);
        group.HasIndex(g => g.NormalizedName).IsUnique();

        group.Property(g => g.Name)
            .HasMaxLength(MaxGroupNameLength)
            .IsRequired();

        group.Property(g => g.NormalizedName)
            .HasMaxLength(MaxGroupNameLength);

        group.Property(g => g.AppRoleValue)
            .HasMaxLength(MaxAppRoleValueLength);

        group.HasIndex(g => g.AppRoleValue)
            .IsUnique();

        group.Property(g => g.Description)
            .HasMaxLength(DefaultMaxStringLength);

        group.Property(g => g.CreatedAtUtc).IsRequired();

        group.HasMany(g => g.UserGroups)
            .WithOne(ug => ug.Group)
            .HasForeignKey(ug => ug.GroupId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildUserGroupEntity(EntityTypeBuilder<UserGroup> userGroup)
    {
        userGroup.HasKey(ug => new { ug.UserId, ug.GroupId });
    }

    private void BuildFeedPermissionEntity(EntityTypeBuilder<FeedPermission> permission)
    {
        permission.HasKey(p => p.Id);
        permission.HasIndex(p => new { p.FeedId, p.PrincipalType, p.PrincipalId }).IsUnique();

        permission.Property(p => p.FeedId).IsRequired();
        permission.Property(p => p.PrincipalType).IsRequired();
        permission.Property(p => p.PrincipalId).IsRequired();
        permission.Property(p => p.CanPush).IsRequired().HasDefaultValue(false);
        permission.Property(p => p.CanPull).IsRequired().HasDefaultValue(false);
        permission.Property(p => p.CanDelete).IsRequired().HasDefaultValue(false);
        permission.Property(p => p.Source).IsRequired().HasDefaultValue(PermissionSource.Manual);

        permission.HasOne(p => p.Feed)
            .WithMany(f => f.Permissions)
            .HasForeignKey(p => p.FeedId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildAuditEventEntity(EntityTypeBuilder<AuditEvent> auditEvent)
    {
        auditEvent.HasKey(e => e.Id);
        auditEvent.HasIndex(e => e.TimestampUtc);

        auditEvent.Property(e => e.TimestampUtc).IsRequired();
        auditEvent.Property(e => e.Event).HasMaxLength(MaxAuditEventNameLength).IsRequired();
        auditEvent.Property(e => e.Actor).HasMaxLength(MaxUsernameLength);
        auditEvent.Property(e => e.IpAddress).HasMaxLength(MaxIpAddressLength);
        auditEvent.Property(e => e.Feed).HasMaxLength(MaxFeedIdLength);
        auditEvent.Property(e => e.Target).HasMaxLength(MaxUsernameLength);
        auditEvent.Property(e => e.Detail).HasMaxLength(DefaultMaxStringLength);
        auditEvent.Property(e => e.PackageId).HasMaxLength(MaxPackageIdLength);
        auditEvent.Property(e => e.PackageVersion).HasMaxLength(MaxPackageVersionLength);
    }

    private void BuildPackageVulnerabilityEntity(EntityTypeBuilder<PackageVulnerability> vulnerability)
    {
        vulnerability.HasKey(v => v.Key);
        vulnerability.HasIndex(v => new { v.FeedId, v.Severity });
        vulnerability.HasIndex(v => new { v.PackageKey, v.AdvisoryId }).IsUnique();
        vulnerability.HasIndex(v => new { v.ArtifactVersionKey, v.AdvisoryId }).IsUnique();

        vulnerability.Property(v => v.PackageName).HasMaxLength(MaxPackageIdLength).IsRequired();
        vulnerability.Property(v => v.PackageVersion).HasMaxLength(MaxArtifactVersionLength).IsRequired();
        vulnerability.Property(v => v.AdvisoryId).HasMaxLength(MaxAdvisoryIdLength).IsRequired();
        vulnerability.Property(v => v.Aliases).HasMaxLength(MaxAdvisorySummaryLength);
        vulnerability.Property(v => v.Summary).HasMaxLength(MaxAdvisorySummaryLength);
        vulnerability.Property(v => v.AffectedVersions).HasMaxLength(MaxAdvisorySummaryLength);
        vulnerability.Property(v => v.FixedVersion).HasMaxLength(MaxArtifactVersionLength);
        vulnerability.Property(v => v.FoundAtUtc).IsRequired();

        vulnerability.HasOne(v => v.Package)
            .WithMany()
            .HasForeignKey(v => v.PackageKey)
            .OnDelete(DeleteBehavior.Cascade);

        vulnerability.HasOne(v => v.ArtifactVersion)
            .WithMany()
            .HasForeignKey(v => v.ArtifactVersionKey)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private void BuildMaliciousPackageEntity(EntityTypeBuilder<MaliciousPackage> package)
    {
        package.HasKey(p => p.Key);
        package.HasIndex(p => new { p.Ecosystem, p.Name });
        package.HasIndex(p => new { p.Ecosystem, p.AdvisoryId });

        package.Property(p => p.Ecosystem).HasMaxLength(MaxEcosystemLength).IsRequired();
        package.Property(p => p.Name).HasMaxLength(MaxMaliciousPackageNameLength).IsRequired();
        package.Property(p => p.AdvisoryId).HasMaxLength(MaxAdvisoryIdLength).IsRequired();
        package.Property(p => p.Summary).HasMaxLength(MaxAdvisorySummaryLength);
        package.Property(p => p.ModifiedUtc).IsRequired();
    }

    private void BuildMaliciousPackageAllowanceEntity(EntityTypeBuilder<MaliciousPackageAllowance> allowance)
    {
        allowance.HasKey(a => a.Key);
        allowance.HasIndex(a => new { a.Ecosystem, a.Name });

        allowance.Property(a => a.Ecosystem).HasMaxLength(MaxEcosystemLength).IsRequired();
        allowance.Property(a => a.Name).HasMaxLength(MaxMaliciousPackageNameLength).IsRequired();
        allowance.Property(a => a.Version).HasMaxLength(MaxArtifactVersionLength);
        allowance.Property(a => a.Reason).HasMaxLength(MaxAdvisorySummaryLength);
        allowance.Property(a => a.CreatedBy).HasMaxLength(MaxUsernameLength);
        allowance.Property(a => a.CreatedAtUtc).IsRequired();
    }

    private void BuildMaliciousPackageSourceEntity(EntityTypeBuilder<MaliciousPackageSource> source)
    {
        source.HasKey(s => s.Ecosystem);

        source.Property(s => s.Ecosystem).HasMaxLength(MaxEcosystemLength);
        source.Property(s => s.LastError).HasMaxLength(MaxAdvisorySummaryLength);
    }
}
