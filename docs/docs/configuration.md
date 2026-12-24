
# Configuration

You can modify PaGetto's configurations by editing the `appsettings.json` file. The shipped file only turns on what a SQLite install with local accounts needs (`Database`, `Storage`, `Search` and `Authentication:Mode`); every other setting is listed in it as a comment with its default value and a short description.

## Machine-wide config file

PaGetto also reads an optional `appsettings.json` from a fixed location outside the app folder, so IIS, Windows service and systemd installs can keep their settings when the app files are replaced:

- Windows, where `%ProgramData%` is usually `C:\ProgramData`:

  ```text
  %ProgramData%\PaGetto\appsettings.json
  ```

- Linux and macOS:

  ```text
  /etc/pagetto/appsettings.json
  ```

The file uses the same format as `appsettings.json`. It is reloaded when it changes, as long as its folder existed when PaGetto started; if you create the folder later, restart PaGetto once. Later sources override earlier ones:

1. `appsettings.json` and `appsettings.{Environment}.json` in the app folder (or in `PAGETTO_CONFIG_ROOT`, if set)
2. User secrets (Development only)
3. The machine-wide config file
4. Environment variables
5. Command line arguments
6. [Secrets from files](#load-secrets-from-files) under `/run/secrets`

Make sure the account PaGetto runs as can read the file.

## Require an API key

:::note

`ApiKeys` and `Credentials` (see [Private feeds](#private-feeds)) only apply when `Authentication:Mode` is `Legacy` (formerly `Config`). In the `Local`, `Entra`, `Oidc`, `Saml` and `Hybrid` modes they are ignored, and clients push and restore with a personal access token or their credentials instead. See [Authentication](authentication.md).

:::

You can require that users provide a password, called an API key, to publish packages. Put one or more keys, for example one per team, in the `Authentication:ApiKeys` array:

```json
{
    "Authentication": {
        "Mode": "Legacy",
        "ApiKeys": [
            {
                "Key" : "NUGET-SERVER-API-KEY-1"
            },
            {
                "Key" : "NUGET-SERVER-API-KEY-2"
            }
        ]
        ...
    }
    ...
}
```

Any of the keys is accepted. The top-level `ApiKey` setting of older versions and of BaGetter was removed: PaGetto refuses to start while it is set, so move the key into `ApiKeys` (as the environment variable `Authentication__ApiKeys__0__Key`).

Users will now have to provide the API key to publish, unlist or delete packages. A NuGet client sends it as its API key:

```shell
dotnet nuget push -s http://localhost:5000/v3/index.json -k NUGET-SERVER-API-KEY package.1.0.0.nupkg
```

Other clients send it as their token or password; the page of each [package format](Index.md#package-formats) says where.

## Hosting on a different path

By default, PaGetto is hosted at the root path `/` (e.g. `pagetto.your-company.org`). You can host PaGetto at a different path (e.g. `pagetto.your-company.org/pagetto`) by setting the `PathBase` field:

```json
{
    ...
    "PathBase": "/pagetto",
    ...
}
```

## Trusted reverse proxies

PaGetto reads the `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` headers, so it sees the client's address and the public scheme and host behind a reverse proxy. By default it accepts them from every client. When PaGetto is reachable directly as well as through the proxy, list the proxies so nobody else can fake these headers:

```json
{
    "ForwardedHeaders": {
        "KnownProxies": [ "10.0.0.5" ],
        "KnownNetworks": [ "10.1.0.0/16" ]
    }
}
```

Once either list is set, only those addresses are trusted. Startup fails if an entry isn't an IP address or a network in CIDR notation.

## Enable read-through caching

Read-through caching lets a feed serve packages from an upstream registry, such as nuget.org, registry.npmjs.org or Maven Central, and keep a copy of each package it serves. You can use read-through caching to:

1. Speed up your builds if downloads from the public registries are slow
2. Keep builds working when the upstream is unreachable

Mirrors are configured per [feed](feeds.md) on **Admin > Feeds > Settings**, not in configuration: a feed can mirror one or more upstream registries of its type, with optional upstream authentication and a download timeout. See [Mirror (read-through cache)](feeds.md#mirror-read-through-cache).

The global `Mirror` section of older versions and of BaGetter is no longer read. PaGetto logs a warning at startup while it is present; add the mirror to the feed instead and remove the section.

## Enable package hard deletions

To prevent the ["left pad" problem](https://blog.npmjs.org/post/141577284765/kik-left-pad-and-npm),
PaGetto's default configuration doesn't let NuGet clients delete packages. Whenever a NuGet feed receives a package deletion
request (`dotnet nuget delete`), it will instead "unlist" the package. An unlisted package is undiscoverable but can still be
downloaded if you know the package's id and version. You can override this behavior by setting the
`PackageDeletionBehavior`:

```json
{
    ...

    "PackageDeletionBehavior": "HardDelete",

    ...
}
```

The other feed types have no such setting: their clients' own delete, unpublish or yank commands decide, and the page of each [package format](Index.md#package-formats) describes what they do. Deleting a version on the web UI's package page always removes it.

## Recycle bin

A deleted version is removed at once by default, so a mistaken delete can only be undone from a backup. `RecycleBinRetentionDays` keeps deleted versions in a recycle bin for that many days instead, from where an administrator can restore them:

```json
{
    ...
    "RecycleBinRetentionDays": 30
    ...
}
```

- These deletions move a version to the recycle bin: `dotnet nuget delete` on a NuGet feed whose deletion behavior is `HardDelete`, **Delete** on the web UI's package page of any feed type, `npm unpublish` (and the versions an npm package document drops), and the [retention limits](#package-auto-deletion) of every feed type.
- These still remove a version at once: [unused mirrored packages](#unused-mirrored-packages) (they are mirrored again when requested), a version replaced by an [overwrite](#enable-package-overwrites), a version deleted from [quarantine](quarantine.md) and the source of a moving promotion.
- A version in the recycle bin keeps its row and content, but it is neither served nor listed, and the vulnerability scan skips it. It still counts toward the feed's [storage quota](#storage-quota) until it is purged.
- It doesn't count as existing for a push: pushing or mirroring the same version again purges the deleted one first, whatever the overwrite policy says.
- **Admin > Recycle bin** lists the deleted versions of every feed with who deleted them (a username, or `retention`), when, and when they will be purged. **Restore** brings a version back with its content and metadata (a quarantined version comes back quarantined); **Purge** removes it now. Both are stored in the audit log as `package_restore_succeeded` and `package_purge_succeeded` and sent to the feed's webhook.
- Versions are purged once they have been in the recycle bin for `RecycleBinRetentionDays`. The check runs a minute after startup and then every hour. The default, `0`, turns the recycle bin off: deleted versions are removed at once, and the next check purges what is still in the recycle bin.

## Package auto-deletion

If your build server publishes many package versions, your PaGetto server can quickly run out of space. PaGetto leverages [SemVer 2](https://semver.org/) and has logic to keep a history of packages based on the version numbering such as `<major>.<minor>.<patch>-<prerelease tag>.<prerelease build number>`.

There is an optional config section for `Retention` and the following parameters can be enabled to limit history for each level of the version. If none of these are set, there are no cleaning rules enforced. Each parameter is optional, e.g. if you specify only a `MaxPatchVersions`, the package limit will only enforced within each major and minor version combination.
Packages deleted are always the oldest based on version numbers. The version that is currently being pushed or mirrored is never deleted by its own retention run, even if it falls outside the limits (for example, mirroring `1.0.0` when `3.0.0` is cached and `MaxMajorVersions` is `1`). It will be cleaned up the next time a version of that package is indexed.

- MaxMajorVersions: Maximum number of major versions for each package
- MaxMinorVersions: Maximum number of minor versions for each major version
- MaxPatchVersions: Maximum number of patch versions for each major + minor version
- MaxPrereleaseVersions: Maximum number of prerelease builds for each major + minor + patch version and prerelease type. If you have `beta` and `alpha` this will keep `MaxPrereleaseVersions` versions for both `beta` and `alpha`. Suffixes incompatible with [SemVer 2](https://semver.org/) will be treated as a separate type.
- DeletePrereleasesOfOlderMajors: If `true`, every prerelease whose major version is lower than the latest stable major version of the package is deleted. For example, once `3.0.0` is published, `2.1.0-beta.1` and `1.0.0-alpha` are deleted, while `3.1.0-beta.1` and `4.0.0-alpha.1` are kept. A package without a stable version keeps all its prereleases. Defaults to `false`. It works on its own or together with the limits above, and only ever deletes more versions.

```json
{
    ...
    "Retention": {
        "MaxMajorVersions": 5,
        "MaxMinorVersions": 5,
        "MaxPatchVersions": 5,
        "MaxPrereleaseVersions": 5,
        "DeletePrereleasesOfOlderMajors": true
    }
    ...
}
```

`MaxVersionsPerPackage`, a retention setting of older versions, is no longer read; use the `Retention` settings instead.

The `Retention` section is the default of NuGet feeds. Feeds of the other types only apply the limits set on their own settings page, so a server that already limits its NuGet feeds doesn't start removing versions of its other feeds. There the limits are applied within an hour rather than on push: the major, minor and patch of a version are its first three numbers (`v1.2.3`, `1.2-3` and `1.2` all qualify), prereleases are those the ecosystem calls prereleases and are limited per patch in the ecosystem's version order, a version that doesn't start with a number (such as Composer's `dev-main`) is never removed, and neither is the newest version of a package.

To see what a feed's settings would remove before the cleanup does, use **Preview** in the Retention section of the feed's settings page. It lists what the next cleanup would remove, versions beyond the limits and unused mirrored versions alike, without saving the settings or removing anything.

### Unused mirrored packages

A feed with a mirror stores every package version a client downloads through it, and keeps it. `MirrorCacheRetentionDays` removes the versions stored from a mirror that haven't been downloaded for that many days; a removed version is mirrored again when it is next requested. Packages published to the feed are never removed by it. The default, `0`, keeps them forever, and a feed can set its own value under **Unused mirrored versions** on its settings page. The check runs a minute after startup and then every hour; versions mirrored before this setting existed count from the first check.

```json
{
    ...
    "MirrorCacheRetentionDays": 90
    ...
}
```

## Enable package overwrites

Normally, PaGetto will reject a package upload if the id and version are already taken. This is to maintain the [immutability of semantically versioned packages](https://learn.microsoft.com/azure/devops/artifacts/artifacts-key-concepts?view=azure-devops#immutability).

:::warning

Package clients cache packages on multiple levels, and many lock files record a package's hash, so overwriting a package can lead to unexpected behavior.
A client may have a cached version of the package that is different from the one on the server.
Make sure that everyone involved is aware of the implications of overwriting packages.

:::

You can configure PaGetto to overwrite the already existing package by setting `AllowPackageOverwrites`:

```json
{
    ...

    "AllowPackageOverwrites": "true",

    ...
}
```

To allow pre-release versions to be overwritten but not stable releases, set `AllowPackageOverwrites` to `PrereleaseOnly`.

Pushing a package with a pre-release version like "3.1.0-SNAPSHOT" will overwrite the existing "3.1.0-SNAPSHOT" package, but pushing a "3.1.0" package will fail if a "3.1.0" package already exists.

What counts as a prerelease follows each ecosystem's version rules. Some formats add their own exceptions, such as Maven and Ivy snapshots and Composer development versions, which can always be replaced; their pages say so.

## Read-only mode

Set `IsReadOnlyMode` to `true` to reject publishing, deleting, unlisting and relisting packages, in every client and in the web UI. Downloads and installs keep working. The default is `false`.

```json
{
    ...

    "IsReadOnlyMode": true,

    ...
}
```

Like `AllowPackageOverwrites` and `PackageDeletionBehavior`, this is the default for feeds that don't set their own value. See [Feed settings](feeds.md#feed-settings).

## Private feeds

A private feed requires users to authenticate before accessing packages.

The `Credentials` list below only applies in the `Legacy` authentication mode. With user accounts (`Local`, `Entra`, `Oidc`, `Saml` or `Hybrid`), access is controlled per feed through groups and permissions instead; see [Authentication](authentication.md).

You can require that users provide a username and password to access the feeds.
To do so, you can insert the credentials in the `Authentication` section.

```json
{
    "Authentication": {
        "Credentials": [
            {
                "Username": "username",
                "Password": "password"
            }
        ]
        ...
    }
    ...
}
```

Users will now have to provide the username and password to fetch and download packages, in every feed. Clients send them with Basic authentication. A few clients can only send a token, so they can't use every combination of credentials and API keys; the page of each [package format](Index.md#package-formats) says what works in the `Legacy` mode. For the NuGet commands, see [NuGet packages](nuget.md#configure-the-client).

## Single sign-on

Users can sign in through Microsoft Entra ID (`Authentication:Entra`, see [Azure Entra ID setup](authentication.md#azure-entra-id-setup)), through any OpenID Connect provider such as Keycloak, Okta or GitLab (`Authentication:Oidc`, see [OpenID Connect single sign-on](oidc.md)), or through a SAML 2.0 identity provider such as Keycloak, Okta or AD FS (`Authentication:Saml`, see [SAML single sign-on](saml.md)). `Authentication:Mode` `Oidc` accepts only the OpenID Connect provider and `Saml` only the SAML identity provider; `Hybrid` adds local accounts, and uses the OpenID Connect provider when `Authentication:Oidc` is set, the SAML identity provider when `Authentication:Saml` is set, Entra ID otherwise.

| Setting | Default | Description |
|---|---|---|
| `Authentication:Oidc:Authority` | | Required. The provider's issuer URL. |
| `Authentication:Oidc:ClientId` | | Required. The client id registered at the provider. |
| `Authentication:Oidc:ClientSecret` | | The client secret. Keep it in an environment variable or a [secret file](#load-secrets-from-files). |
| `Authentication:Oidc:Scopes` | `openid profile email` | The scopes to request, separated by spaces. Must include `openid`. |
| `Authentication:Oidc:CallbackPath` | `/signin-oidc` | The path of the redirect URI registered at the provider. |
| `Authentication:Oidc:RoleClaim` | `groups` | The ID token claim whose values link users to role-linked groups; `Admin` makes a user an administrator. |
| `Authentication:Oidc:DisplayName` | `SSO` | The provider's name on the sign-in button. |
| `Authentication:Oidc:RequireHttpsMetadata` | `true` | Whether the authority has to use `https`. |

| `Authentication:Saml:MetadataUrl` | | Required. The URL of the identity provider's metadata. |
| `Authentication:Saml:EntityId` | | Required. PaGetto's entity id at the identity provider. |
| `Authentication:Saml:CallbackPath` | `/signin-saml` | The path of the assertion consumer service URL registered at the identity provider. |
| `Authentication:Saml:RoleAttribute` | `groups` | The attribute whose values link users to role-linked groups; `Admin` makes a user an administrator. |
| `Authentication:Saml:DisplayName` | `SSO` | The identity provider's name on the sign-in button. |
| `Authentication:Saml:RequireHttpsMetadata` | `true` | Whether the metadata URL has to use `https`. |

As environment variables: `Authentication__Oidc__Authority`, `Authentication__Saml__MetadataUrl` and so on. PaGetto refuses to start when a required setting is missing or invalid.

## LDAP and Active Directory

In the `Local` and `Hybrid` modes, the users of an LDAP directory or Active Directory sign in with their directory username and password next to local accounts, in the web UI and from client tools (`Authentication:Ldap`, see [LDAP and Active Directory](ldap.md)).

| Setting | Default | Description |
|---|---|---|
| `Authentication:Ldap:Server` | | Required. The host name of the LDAP server. |
| `Authentication:Ldap:Port` | `0` | The port, or `0` for 636 with `Ssl` and 389 otherwise. |
| `Authentication:Ldap:Security` | `Ssl` | `Ssl`, `StartTls` or `None`. |
| `Authentication:Ldap:BindDn` | | The DN of the search account, or empty to search anonymously. |
| `Authentication:Ldap:BindPassword` | | The search account's password. Keep it in an environment variable or a [secret file](#load-secrets-from-files). |
| `Authentication:Ldap:SearchBase` | | Required. The DN users are searched under. |
| `Authentication:Ldap:UserFilter` | `(&(objectClass=person)(uid={0}))` | The filter that finds a user; `{0}` is the typed username. |
| `Authentication:Ldap:UsernameAttribute` | `uid` | The attribute with the PaGetto username. |
| `Authentication:Ldap:IdAttribute` | `entryUUID` | The attribute with the user's permanent id (`objectGUID` in Active Directory). |
| `Authentication:Ldap:DisplayNameAttribute` | `displayName` | The display name; `cn` without it. |
| `Authentication:Ldap:EmailAttribute` | `mail` | The email address. |
| `Authentication:Ldap:GroupAttribute` | `memberOf` | The attribute that lists the DNs of the user's groups. |
| `Authentication:Ldap:GroupSearchFilter` | | A filter that finds the user's groups instead; `{0}` is the user's DN. |
| `Authentication:Ldap:GroupSearchBase` | `SearchBase` | Where `GroupSearchFilter` searches. |
| `Authentication:Ldap:DisplayName` | `LDAP` | The directory's name on the sign-in page. |
| `Authentication:Ldap:CacheSeconds` | `60` | How long a successful sign-in is remembered; `0` checks every request. |
| `Authentication:Ldap:TimeoutSeconds` | `10` | How long to wait for the server. |

## Database configuration

PaGetto supports multiple database engines for storing package information:

- MySQL: `MySql`
- SQLite: `Sqlite`
- SQL Server: `SqlServer`
- PostgreSQL: `PostgreSql`

Each database engine requires a connection string to configure the connection. Please refer to [ConnectionStrings.com](https://www.connectionstrings.com/) to learn how to create the proper connection string for each database engine.

You may configure the chosen database engine either using environment variables or by editing the `appsettings.json` file.

:::info

Database migrations are applied automatically on application startup. To skip them, for example because you apply migrations with your own tooling, set `RunMigrationsAtStartup` to `false` (default `true`). PaGetto then expects the database schema to be up to date.

:::

### Environment Variables

These environment variables are related to database configuration:

- **Database__Type**: The database engine to use, this should be one of the strings from the above list such as `PostgreSql` or `Sqlite`.
- **Database__ConnectionString**: The connection string for your database engine.
- **Database__ServerVersion**: MySQL only, optional. The version of your MySQL or MariaDB server, see [MySQL server version](#mysql-server-version).
- **Database__JournalMode**: SQLite only, optional. The SQLite journal mode, see [SQLite journal mode](#sqlite-journal-mode).

### `appsettings.json`

The database settings are located under the `Database` key in the `appsettings.json` configuration file:

```json
{
    ...

    "Database": {
        "Type": "Sqlite",
        "ConnectionString": "Data Source=pagetto.db"
    },

    ...
}
```

These settings are related to the database configuration:

- **Type**: The database engine to use, this should be one of the strings from the above list such as `PostgreSql` or `Sqlite`.
- **ConnectionString**: The connection string for your database engine.
- **ServerVersion**: MySQL only, optional. The version of your MySQL or MariaDB server, see [MySQL server version](#mysql-server-version).
- **JournalMode**: SQLite only, optional. The SQLite journal mode, see [SQLite journal mode](#sqlite-journal-mode).

### MySQL server version

The MySQL provider needs to know the server version to generate the right SQL. By default PaGetto detects it by connecting to the server. Detection happens once per connection string and the result is reused by every request; if detection fails (for example because the server is not reachable yet), the next request tries again.

You can skip detection entirely by setting `ServerVersion` to your server's version, followed by `-mysql` or `-mariadb`:

```json
{
    ...

    "Database": {
        "Type": "MySql",
        "ConnectionString": "Server=mysql;Database=pagetto;User=pagetto;Password=...",
        "ServerVersion": "8.0.36-mysql"
    },

    ...
}
```

As an environment variable: `Database__ServerVersion=8.0.36-mysql` (for MariaDB, e.g. `11.4.2-mariadb`). PaGetto refuses to start if the value can't be parsed.

Why it helps under load: detecting the version takes a connection from the server's connection limit, and requests that arrive while detection is running (for example a burst of CI builds restoring at once) wait for it. If the server is struggling, a failed detection is retried by the next request. With `ServerVersion` set, PaGetto never opens a connection just to find out the version, so none of this applies.

### SQLite journal mode

`JournalMode` sets the SQLite [journal mode](https://www.sqlite.org/pragma.html#pragma_journal_mode). PaGetto runs `PRAGMA journal_mode=<value>;` after the migrations on every startup and logs the mode the database reports. SQLite stores the mode in the database file. Allowed values (case-insensitive): `DELETE`, `TRUNCATE`, `PERSIST`, `MEMORY`, `WAL`, `OFF`. PaGetto refuses to start with any other value.

When `JournalMode` is not set, PaGetto leaves the database as it is. Note that a database file that PaGetto creates from scratch is already in `WAL` mode (the Entity Framework Core default), while a database created by an older version or another tool usually uses `DELETE`.

```json
{
    ...

    "Database": {
        "Type": "Sqlite",
        "ConnectionString": "Data Source=/data/pagetto.db",
        "JournalMode": "WAL"
    },

    ...
}
```

As an environment variable: `Database__JournalMode=WAL`.

`WAL` lets readers and a writer work at the same time, which avoids most `database is locked` errors under concurrent pushes and restores. It creates two extra files next to the database (`pagetto.db-wal` and `pagetto.db-shm`). They belong to the database: never delete them while PaGetto runs, and note that copying only `pagetto.db` of a running instance can miss the most recent writes.

:::warning

WAL is not safe on network filesystems (NFS, SMB/CIFS and many Kubernetes `ReadWriteMany` volumes such as Azure Files or EFS) when processes on different hosts share the database file. WAL relies on shared memory, which only works between processes on the same host, so the database can be corrupted. If the SQLite file lives on such a volume, set `JournalMode` to `DELETE`, or better, run a single replica on a local (`ReadWriteOnce`) volume or use a server database such as PostgreSQL.

:::

## Storage configuration

The `Storage` section is required and selects where package files, symbols and the [Data Protection keys](upgrading.md#data-protection-keys) are stored. `Storage:Type` is one of:

| `Type` | Storage | Setup |
|---|---|---|
| `FileSystem` | A local folder or volume | [Docker](Installation/docker.md), [Local](Installation/local.md) |
| `AzureBlobStorage` | Azure Blob Storage | [Azure](Installation/azure.md) |
| `AwsS3` | Amazon S3 | [AWS](Installation/aws.md) |
| `GoogleCloud` | Google Cloud Storage | [Google Cloud](Installation/gcp.md) |
| `AliyunOss` | Alibaba Cloud OSS | [Alibaba Cloud](Installation/aliyun.md) |
| `TencentCos` | Tencent Cloud COS | [Tencent Cloud](Installation/tencent.md) |
| `Null` | Nothing is stored | For testing only |

For `Filesystem`, `Storage:Path` is the folder to store files in. When it is empty, PaGetto uses its current working directory.

```json
{
    ...

    "Storage": {
        "Type": "FileSystem",
        "Path": "/data"
    },

    ...
}
```

## Search configuration

The `Search` section is required. `Search:Type` is `Database` (search runs as queries against the configured database) or `Null` (search returns no results). The validator also accepts `AzureSearch`, but Azure Search is not currently supported.

```json
{
    ...

    "Search": {
        "Type": "Database"
    },

    ...
}
```

## IIS server options

IIS Server options can be configured under the `IISServerOptions` key. The available options are detailed at [docs.microsoft.com](https://docs.microsoft.com/dotnet/api/microsoft.aspnetcore.builder.iisserveroptions)

:::note

If not specified, PaGetto sets `MaxRequestBodySize` from [`MaxPackageSizeMiB`](#maximum-package-size) (8 GiB by default), rather than using the ASP.NET Core default of 30MB. You only need `IISServerOptions` to set a lower cap, as in the example below (250MB).

:::

```json
{
    ...

    "IISServerOptions": {
        "MaxRequestBodySize": 262144000
    },

    ...
}
```

## Health Endpoint

A health endpoint is exposed at `HealthCheck:Path` (`/health` in the shipped `appsettings.json`) that returns 200 OK or 503 Service Unavailable and always includes a json object listing the current status of the application:

```json
{
  "Status": "Healthy",
  "Sqlite": "Healthy",
  ...
}
```

The check covers the database only: package storage isn't checked, so a healthy response doesn't prove that packages can be read or written.

The services can be omitted by setting the `Statistics:ListConfiguredServices` to false, in which case only the `Status` property is returned in the json object.

The path and the name of the "Status" property are configurable. `Path` is required and must start with `/`; PaGetto refuses to start otherwise.

```json
{
    ...

    "HealthCheck": {
        "Path": "/healthz",
        "StatusPropertyName": "Status"
    },

    ...
}
```

## Metrics

PaGetto has OpenTelemetry metrics, which it can send over OTLP and serve for [Prometheus](#prometheus) to scrape. Both are off by default, and then no metrics are collected.

They are exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, as an environment variable or a configuration key. The exporter reads the other standard settings too, such as `OTEL_EXPORTER_OTLP_PROTOCOL` (`grpc` by default, or `http/protobuf`), `OTEL_EXPORTER_OTLP_HEADERS` and `OTEL_METRIC_EXPORT_INTERVAL`, and `OTEL_SERVICE_NAME` names the service (`pagetto` by default).

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317
```

The metrics of ASP.NET Core and Kestrel (requests, durations, connections), HttpClient (`http.client.*`, the requests to mirrors, by host), the .NET runtime and EF Core are exported, and PaGetto's own:

| Metric | Tags | What it counts |
|---|---|---|
| `pagetto.upstream.listing.lookups` | `pagetto.cache.result` (`hit`, `miss`) | Lookups of mirrors' package listings, and whether the [upstream listing cache](#upstream-listing-cache) had them |
| `pagetto.upstream.failures` | | Mirror requests that failed or answered with an error other than 404 |
| `pagetto.upstream.retries` | `server.address` | Mirror requests sent again after a passing failure (see [retries](feeds.md#retries-and-unavailable-upstreams)) |
| `pagetto.upstream.skipped` | `server.address` | Mirror requests not sent because their host failed repeatedly and is skipped for a while |
| `pagetto.upstream.unavailable` | `server.address` | Upstream hosts that are skipped right now (an up-down counter) |
| `pagetto.index.lookups` | `pagetto.cache.result` | Lookups of indexes built from a whole feed (RubyGems `/versions`, CRAN `PACKAGES`, the VSIX gallery, …) |
| `pagetto.packages.stored` | `pagetto.feed.type`, `pagetto.package.source` (`published`, `mirrored`) | Package versions stored |
| `pagetto.packages.removed` | `pagetto.removal.reason` (`retention`, `unused_mirror`) | Package versions removed by the [retention cleanup](#package-auto-deletion) |

### Prometheus

Set `Prometheus:Enabled` to serve the same metrics in the Prometheus format:

```json
{
    ...

    "Prometheus": {
        "Enabled": true,
        "Path": "/metrics",
        "Port": 9090,
        "Token": "..."
    },

    ...
}
```

| Setting | Default | Description |
|---|---|---|
| `Enabled` | `false` | Serves the scrape endpoint |
| `Path` | `/metrics` | Its path, which must start with `/` |
| `Port` | | A separate HTTP port for the endpoint. PaGetto listens on it next to its other addresses, and the endpoint answers 404 on those |
| `Token` | | The token a scrape must send as `Authorization: Bearer <token>`; others get a 401 |

:::warning

Without `Port` and `Token`, everyone who can reach PaGetto can read the metrics, which include the host names of your mirrors. The endpoint doesn't use PaGetto's accounts. Set a token, or a port that only Prometheus can reach.

:::

With `Port`, the rest of PaGetto answers on that port as well, so don't publish it. PaGetto can't open the port itself when it runs in IIS or when its addresses are set in the `Kestrel:Endpoints` configuration: add a binding or an endpoint with that port there.

Prometheus replaces the dots in metric names with underscores and adds `_total` to counters: `pagetto.packages.stored` becomes `pagetto_packages_stored_total`. A scrape configuration for the settings above:

```yaml
scrape_configs:
  - job_name: pagetto
    metrics_path: /metrics
    authorization:
      credentials: <token>
    static_configs:
      - targets: ["pagetto:9090"]
```

On Kubernetes, the Helm chart can create a [`ServiceMonitor`](Installation/kubernetes.md#prometheus).

## Maximum package size

The max package size defaults to 8192 MiB (8 GiB) and can be configured in MiB with the `MaxPackageSizeMiB` setting. The NuGet gallery currently has a 250 MB limit, which is enough for most packages. The older `MaxPackageSizeGiB` setting is still read when `MaxPackageSizeMiB` isn't set, with a warning at startup.
This can be useful if you are hosting a private feed and need to host large packages that include chocolatey installers, machine learning models, etc.

```json
{
    ...

    "MaxPackageSizeMiB": 8192,

    ...
}
```

A [feed](feeds.md#feed-settings) can set its own, lower limit. The server-wide value still caps every request, because it applies before PaGetto knows which feed a push is for, so a feed can't raise it. Pushes over a feed's limit are rejected with `413 Payload Too Large`.

## Storage quota

`StorageQuotaMiB` limits how much storage the packages of a feed may use in total, so one feed can't fill the disk for every other. The default, `0`, means no quota; a feed can set its own value, `0` included, under **Storage quota** on its settings page.

```json
{
    ...
    "StorageQuotaMiB": 10240
    ...
}
```

- A feed's usage is the size of its NuGet packages and of the versions of every other feed type, published and mirrored ones, quarantined ones and those in the [recycle bin](#recycle-bin) too. Symbol packages are not counted.
- A push is refused with `413 Payload Too Large` and a message in the client's own format ("The push would exceed the feed's storage quota of … MiB") when the feed is full, or when the length of the request would take it over the quota. A chunked request without a length is only refused once the feed is full. Promoting a version to a full feed is refused too.
- Versions stored from a mirror count toward the usage but are never refused, so a full feed keeps serving its mirrors. [Unused mirrored packages](#unused-mirrored-packages) frees their space.
- Deleting is never refused for the quota. On a NuGet feed whose [deletion behavior](#enable-package-hard-deletions) is unlist, an unlisted package keeps its space.
- Admin > Feeds shows each feed's usage, and its settings page shows the usage next to the quota. Both mark a feed **nearly full** from 90% of its quota and **full** at 100%, and every push that leaves a feed at 90% or more logs a warning (category `PaGetto.Core.Feeds.FeedStorageQuota`).

## Registration page size

On NuGet feeds, packages with many versions are served as a paged [registration index](https://learn.microsoft.com/nuget/api/registration-base-url-resource).
If a package has more versions than `RegistrationPageSize` (default `64`), the registration index only links to its pages, and the NuGet client fetches each page separately.
Packages with fewer versions are returned in a single response, as before. The value must be at least `1`.

```json
{
    ...

    "RegistrationPageSize": 64,

    ...
}
```

## Upstream listing cache

Mirrored feeds keep upstream version lists and package metadata in memory for `UpstreamListingCacheSeconds` seconds (default `300`) instead of asking the upstream on every request. `0` turns the cache off; negative values are refused at startup. This is the default for feeds that don't set their own value. See [Upstream listing cache](feeds.md#upstream-listing-cache).

`UpstreamIndexCacheSeconds` sets a separate duration for the whole indexes some mirrors publish (the RubyGems `/versions`, a CRAN `PACKAGES.gz`, a VSIX gallery feed, the CocoaPods index shards, the discovery document of a Terraform registry, the `repodata.json` of each subdir of a conda channel) and for the feed indexes built from them. When it is not set (the default), they use the listing cache duration. `0` turns their cache off; negative values are refused at startup.

```json
{
    ...

    "UpstreamListingCacheSeconds": 300,
    "UpstreamIndexCacheSeconds": 3600,

    ...
}
```

## Extensions

[Extensions](Advanced/extensions.md) add feed types. They are loaded at startup from the `extensions` folder in the application's folder, if it exists, or from the folder `ExtensionsPath` names, which must exist. A relative path is below the application's folder.

```json
{
    ...

    "ExtensionsPath": "/opt/pagetto/extensions",

    ...
}
```

Extensions run with all of PaGetto's rights, so only administrators may be able to write to the folder.

## Terraform registry host

Terraform and OpenTofu find a registry through the host name in a module or provider address, by reading `/.well-known/terraform.json` at the root of the host, so the host can point at one [Terraform feed](terraform.md#the-registry-host). `TerraformRegistryFeed` names it by its slug; when it is not set, the host points at the only Terraform feed, if there is exactly one. Clients reach the other Terraform feeds through a `host` block of their CLI configuration.

```json
{
    ...

    "TerraformRegistryFeed": "infra",

    ...
}
```

## CORS

By default, PaGetto allows cross-origin requests from any origin.
To restrict this, list the allowed origins in `Cors:AllowedOrigins`.
Set `AllowCredentials` to `true` only if a browser application on one of those origins must send cookies or an `Authorization` header. It requires `AllowedOrigins` to be set.

```json
{
    ...

    "Cors": {
        "AllowedOrigins": [ "https://portal.example.com" ],
        "AllowCredentials": false
    },

    ...
}
```

## Security headers

PaGetto adds the `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `X-Permitted-Cross-Domain-Policies` and `Permissions-Policy` headers to every response.
Set `SecurityHeaders:Enabled` to `false` if your reverse proxy already sets them.

`EnableHsts` sends the `Strict-Transport-Security` header (outside the Development environment).
Only enable it when PaGetto is always served over HTTPS, because browsers will then refuse plain HTTP for `HstsMaxAgeDays` days.

```json
{
    ...

    "SecurityHeaders": {
        "Enabled": true,
        "EnableHsts": false,
        "HstsMaxAgeDays": 365
    },

    ...
}
```

## Request rate limiting

PaGetto can limit how many requests each client makes, to slow down brute-force attempts and misbehaving or misconfigured clients.
It is off by default. When enabled, every client gets `PermitLimit` requests per fixed window of `WindowSeconds` seconds:

- Authenticated requests are counted per user name.
- Anonymous requests (including ones with invalid credentials) are counted per client IP address.

A request over the limit gets `429 Too Many Requests` with a `Retry-After` header (in seconds).
`QueueLimit` lets that many extra requests wait for the next window instead of being rejected.
The liveness probe (`/livez`) and the [health endpoint](#health-endpoint) are never limited.

```json
{
    ...

    "RequestRateLimit": {
        "Enabled": true,
        "PermitLimit": 600,
        "WindowSeconds": 60,
        "QueueLimit": 0
    },

    ...
}
```

A single `dotnet restore` of a large solution can send hundreds of requests in a few seconds, so don't set `PermitLimit` too low.

:::warning

Behind a reverse proxy, PaGetto sees the proxy's address unless it reads the client IP from the `X-Forwarded-For` header.
PaGetto currently trusts that header from any sender, so a client that can reach PaGetto directly (or through a proxy that passes the header through unchanged) can set it to any value and get a fresh budget for each fake address.
Make sure PaGetto is only reachable through your proxy and that the proxy overwrites `X-Forwarded-For`, or treat the anonymous limit as best effort.

:::

## HTTP caching

PaGetto sets caching headers on a few endpoints. There is nothing to configure.

- On NuGet feeds, registration responses (`/v3/registration/...`) and package version lists (`/v3/package/{id}/index.json`) are sent with `Cache-Control: private, no-cache` and an `ETag` derived from the response content. A client that repeats the request with a matching `If-None-Match` header gets `304 Not Modified` without the body.
- Package icons are sent with `Cache-Control: private, max-age=3600`, so browsers reuse them for an hour.
- Index files that clients poll, such as the RubyGems compact index, the Hex registry and the CocoaPods index files, have an `ETag` too; see the page of each [package format](Index.md#package-formats).

Responses are never marked `public` or `immutable`: feeds can require authentication, and a feed that allows package overwrites can change the content of an existing version. Make sure your reverse proxy doesn't cache these responses in a shared cache.

## Response compression

PaGetto compresses JSON, CSS, JavaScript and SVG responses with Brotli or gzip, whichever the client accepts, over HTTP and HTTPS. There is nothing to configure. This makes the JSON API responses (such as NuGet search and registrations, or npm package documents) much smaller.

HTML pages aren't compressed on purpose: compressing pages that carry anti-forgery tokens over HTTPS enables [BREACH](https://en.wikipedia.org/wiki/BREACH)-style attacks. Package downloads (`.nupkg`, `.tgz`, `.jar`, wheels and the other archives) are already compressed and are sent as they are.

## Vulnerability scanning

Stored package versions are matched against the [OSV](https://osv.dev) vulnerability database in the background, which needs access to `https://api.osv.dev/`. On servers without it, turn scanning off or point it at a mirror:

```json
{
    ...

    "VulnerabilityScanning": {
        "Enabled": true,
        "ApiUrl": "https://api.osv.dev/",
        "RescanIntervalHours": 24,
        "TimeoutSeconds": 30
    },

    ...
}
```

See [Vulnerability scanning](vulnerabilities.md#configuration) for what each setting does and what is sent to the database.

## Malicious packages

Feeds that mirror refuse the versions that the [OpenSSF malicious packages](https://github.com/ossf/malicious-packages) data lists, from a local copy refreshed in the background from `https://osv-vulnerabilities.storage.googleapis.com/`. On servers without access to it, turn it off or point it at a copy:

```json
{
    ...

    "MaliciousPackages": {
        "Enabled": true,
        "DataUrl": "https://osv-vulnerabilities.storage.googleapis.com/",
        "RefreshIntervalHours": 1,
        "TimeoutSeconds": 900
    },

    ...
}
```

See [Malicious packages](malicious-packages.md#configuration) for what each setting does. Each feed can override `Enabled` in its settings.

## Release check

PaGetto looks up its latest release on GitHub (`https://api.github.com/repos/letreset/PaGetto/releases/latest`) at startup and then once a day. When that release is newer than the running version, the **Admin** pages show a notice with a link to its release notes (see [Web UI](web-ui.md#administration)). Prereleases are not offered. The request sends nothing about the server: no version, no credentials and no cookies, only the user agent `PaGetto` that GitHub requires.

Without network access the check fails silently (a `Debug` line in the log) and no notice is shown. To turn it off, for example on air-gapped servers or to never contact GitHub:

```json
{
    ...

    "UpdateCheck": {
        "Enabled": false
    },

    ...
}
```

Each replica checks on its own and keeps the result in memory.

## Audit log

PaGetto writes one log line for every package upload, unlist, delete and relist, from the clients of every package format and from the web UI, including denied attempts, and one for every change on the **Admin** pages. The lines go to the normal logs, so you can collect them with whatever already reads PaGetto's output.

The successful events (the `Information` lines) are also stored in the database and listed on **Admin > Audit log** (see [Web UI](web-ui.md#audit-log)). Denied and failed attempts are only logged, so a misbehaving client can't fill the table.

### Audit retention

The database keeps audit events for `Audit:RetentionDays` days (default `30`). Older events are deleted at startup and then once a day. `0` keeps them forever; negative values are refused at startup. The log lines are not affected.

```json
{
    ...

    "Audit": {
        "RetentionDays": 30
    },

    ...
}
```

### Package events

```
AUDIT package_upload_succeeded feed=default package_id=Contoso.Utils package_version=1.2.0 actor=alice ip=10.0.0.12
```

| Field | Value |
|---|---|
| Event | Client APIs: `package_upload_{succeeded,unauthorized,read_only}`, plus `package_upload_already_exists`, `package_upload_invalid_package` and `package_upload_too_large`, for a publish of any package format. The commands that unlist, yank, retract, retire, unpublish or delete a version log `package_{unlist,relist,delete}_{succeeded,unauthorized,read_only,not_found}` (on NuGet feeds `dotnet nuget delete` logs `package_delete_*`, following the deletion behavior). npm also logs `package_update_*` for a changed package document, such as a deprecation, and `package_tag_*` and `package_untag_*` for dist-tags. A symbol package over the feed's size limit logs `symbol_upload_too_large` (with `feed`, `actor` and `ip` only). Web UI (the package page's **Manage** section and **Relist** links): `package_{unlist,relist,delete}_{succeeded,unauthorized,read_only,not_found}`, where `package_delete_*` is a hard delete. Browser uploads on the **Upload** page log the same `package_upload_*` events as the API, and `symbol_upload_{succeeded,unauthorized,read_only,invalid_package,package_not_found,too_large}` for symbol packages, with the package id and version. [Quarantine and promotion](quarantine.md#audit-and-webhook-events) store `package_quarantined`, `package_released`, `package_quarantine_deleted` and `package_promoted`, with the reason or source feed as the detail. The [recycle bin](#recycle-bin) stores `package_restore_succeeded` and `package_purge_succeeded`. A [replication](replication.md) that changed a feed stores one `feed_replicated`, a bundle import one `bundle_imported` for each feed, and an [import from Artifactory or Nexus](Import/artifactory-nexus.md) one `repository_imported`, all without a package |
| `feed` | The feed slug |
| `package_id`, `package_version` | Empty for uploads that are denied before the package is read |
| `actor` | The user name (the token owner for personal access tokens), `api-key` for the shared API key in `Legacy` mode, or `anonymous` |
| `ip` | The client IP address. Behind a reverse proxy it comes from `X-Forwarded-For`, with the same caveat as [rate limiting](#request-rate-limiting). |

The `*_unauthorized` events cover all denial responses: `401 Unauthorized` for missing or wrong credentials, `403 Forbidden` for a signed-in user without the push or delete permission, and `404 Not Found` for a signed-in user with no permission on the feed.

### Administration events

```
AUDIT account_disabled target=bob detail= actor=admin ip=10.0.0.12
```

| Event | `target` | `detail` |
|---|---|---|
| `account_created` | Username | `web_sign_in=True` or `False` |
| `account_enabled`, `account_disabled` | Username | |
| `account_web_access_granted`, `account_web_access_revoked` | Username | |
| `account_admin_granted`, `account_admin_revoked` | Username | |
| `account_unlocked`, `account_password_reset`, `account_deleted` | Username | |
| `account_token_created` | Username | Token prefix and expiry date |
| `token_revoked` | Username of the token's owner | `token=<name> prefix=<prefix>` |
| `tokens_revoked_all` | Username of the tokens' owner | `count=<number of revoked tokens>` |
| `group_created`, `group_deleted` | Group name | |
| `group_updated` | The group's old name | `name=<new name>` |
| `group_member_added`, `group_member_removed` | Group name | `user=<username>` |
| `feed_permission_set` | Group name | `feed=<slug> pull=… push=… delete=…` |
| `feed_permission_revoked` | Group name | `feed=<slug>` |
| `feed_created`, `feed_deleted` | Feed slug | |
| `feeds_reordered` | `feeds` | |
| `feed_settings_updated` | Feed slug | Number of mirrors, and the replication direction |
| `bundle_exported` | Feed slug, if only one was chosen | `versions=… skipped=…` |
| `feed_mirror_credentials_changed` | Feed slug | Mirror source and which secret changed (`password` or `token`), never the value |
| `background_job_started` | The job, e.g. `retention-cleanup` | |
| `webhook_delivery_retried` | Feed slug | `event=… package=… version=…` |

`actor` and `ip` are the same as for package events.

### Log categories

Successful operations are logged at `Information`, denials and failures at `Warning`. All lines, from the client APIs and the web UI, use the `PaGetto.Web.Audit.WebAuditLog` log category (NuGet API lines used `PaGetto.Web.Controllers.PackagePublishController` before the audit page was added). The default `appsettings.json` logs it at `Information`. If you override the `Logging` section, keep it at `Information` or the successful operations won't be logged. The audit page doesn't depend on the log level:

```json
{
    ...

    "Logging": {
        "Console": {
            "LogLevel": {
                "PaGetto.Web.Audit.WebAuditLog": "Information",
                "Default": "Warning"
            }
        }
    },

    ...
}
```

## Statistics

The statistics page shows, for the current feed, the number of packages and versions, total downloads, the stored size, the most downloaded and the most recently published packages, and optionally the services in use.
You can hide or show this page by modifying the `EnableStatisticsPage` configuration (default `true`).
`ListConfiguredServices` controls whether the services in use for database and storage (such as `Sqlite`) are listed on the stats page and in the [health endpoint](#health-endpoint) response. It defaults to `false`, but the shipped `appsettings.json` sets it to `true`:

```json
{
    ...

    "Statistics": {
        "EnableStatisticsPage": true,
        "ListConfiguredServices": false
    },

    ...
}
```



## Email

PaGetto can send emails. This is currently used for [personal access token expiry notifications](authentication.md#expiry-notifications).

Email is **disabled by default**. Enable it by adding an `Email` section and setting `Type` to a backend:

| Backend | `Type` | Notes |
|---------|--------|-------|
| SMTP | `Smtp` | Delivers over SMTP using MailKit. |
| Microsoft Graph | `Graph` | Sends via `users/{id}/sendMail`. Requires the `Mail.Send` application permission on the identity used. Works with any storage provider. |
| Disabled | `Null` (or the section omitted) | Drops all messages. The default. |

### SMTP

```json
{
    ...

    "Email": {
        "Type": "Smtp",
        "FromAddress": "packages@example.com",
        "FromName": "PaGetto",
        "Host": "smtp.example.com",
        "Port": 587,
        "UseStartTls": true,
        "Username": "",
        "Password": ""
    },

    ...
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `FromAddress` | -- | Address messages are sent from. |
| `FromName` | -- | Display name messages are sent from. |
| `Host` | -- | SMTP server host name. |
| `Port` | `587` | SMTP server port. |
| `UseStartTls` | `true` | When `true`, upgrade the connection with STARTTLS; otherwise MailKit auto-negotiates the most secure option the server supports. |
| `Username` | -- | Optional. When empty, no authentication is attempted. |
| `Password` | -- | Optional SMTP password. |

:::warning

PaGetto refuses to send SMTP credentials over an unencrypted connection. When `Username` is set, either keep `UseStartTls` enabled or use a server that supports TLS, otherwise sending fails.

:::

### Microsoft Graph

Requires the Azure provider (`app.AddGraphEmail()`, wired up by default in the PaGetto host). The message is sent from the `SenderUserId` mailbox; `FromAddress`/`FromName` apply to SMTP only.

```json
{
    ...

    "Email": {
        "Type": "Graph",
        "SenderUserId": "packages@example.com",
        // Optional client-secret auth (e.g. local dev). Omit all three to use the
        // deployed managed identity (DefaultAzureCredential).
        "TenantId": "",
        "ClientId": "",
        "ClientSecret": ""
    },

    ...
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `SenderUserId` | -- | The mailbox to send as: a user's object id or user principal name. |
| `TenantId` | -- | Optional tenant id for client-secret authentication. |
| `ClientId` | -- | Optional client (application) id for client-secret authentication. |
| `ClientSecret` | -- | Optional client secret. |

When `TenantId`, `ClientId`, and `ClientSecret` are all set, a client-secret credential is used; otherwise `DefaultAzureCredential` (the deployed managed identity) is used.

:::info

All email settings can be provided via environment variables (`Email__Type`, `Email__Host`, ...) or [Docker secrets](#load-secrets-from-files) (e.g. `/run/secrets/Email__Password`).

:::

## Load secrets from files

Mostly useful when running containerised (e.g. using Docker, Podman, Kubernetes, etc), the application will look for files named in the same pattern as environment variables under `/run/secrets`.

```shell
/run/secrets/Database__ConnectionString
```

This allows for sensitive values to be provided individually to the application, typically by bind-mounting files.

### Docker Compose example

```yaml
services:
  pagetto:
    image: letreset/pagetto:latest
    volumes:
      # Single file mounted for API key
      - ./secrets/api-key.txt:/run/secrets/Authentication__ApiKeys__0__Key:ro
      - ./data:/srv/pagetto
    ports:
      - "5000:8080"
    environment:
      - Database__ConnectionString=Data Source=/srv/pagetto/pagetto.db
      - Database__Type=Sqlite
      - Authentication__Mode=Legacy
      - Storage__Type=FileSystem
      - Storage__Path=/srv/pagetto/packages
```

The specified file `./secrets/api-key.txt` contains the clear text api key only.

The port mapping will make available the service at `http://localhost:5000`. (To make it available using `https` you should use an additional reverse proxy service, like "apache" or "nginx".)

Instead of targeting the `latest` version you may also refer to tags for major, minor and fixed releases, e.g. `1`, `1.0` or `1.0.0`. See [Image tags](Installation/docker.md#image-tags).

Aditional documentation for secrets:

- [How to use secrets in Docker Compose](https://docs.docker.com/compose/use-secrets)
- [Docker Swarm secrets](https://docs.docker.com/engine/swarm/secrets)
- [Kubernetes secrets](https://kubernetes.io/docs/concepts/configuration/secret)
- [ASP.NET Core Documentation](https://docs.microsoft.com/aspnet/core/fundamentals/configuration/#key-per-file-configuration-provider)
