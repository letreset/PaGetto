# Backup and restore

To copy packages between servers rather than a whole install, see [Replication and air-gapped transfer](replication.md).

A PaGetto install has two halves: the **database** (feeds, package versions, accounts, permissions, tokens) and the **storage** (the package files, and `dataprotection/keyring.xml`, which protects sign-in cookies). Back them up together. If they are copied at different moments, a restore can end up with package versions whose files are missing, or files that nothing points at.

The rule that keeps them consistent: **back up the database first, then the storage.** PaGetto never replaces stored package content, so a storage copy taken after the database holds every file the database copy points at. Files added in between are extra, and harmless. Only a version deleted in between can be missing after a restore; the `check` command below finds it.

PaGetto has three commands for this. Run them with the same configuration as the server, like the [`import downloads`](Import/nugetorg.md) command: `dotnet PaGetto.dll <command>` from the folder of the [release zip](Installation/local.md), `dotnet run --project src/PaGetto -- <command>` from a clone, or `docker exec pagetto dotnet PaGetto.dll <command>` in Docker.

| Command | What it does |
| --- | --- |
| `backup <archive>` | Writes the database (SQLite only) and the whole storage into one zip archive. The server may keep running. |
| `restore <archive> [--overwrite]` | Restores an archive into the configured database and storage. Stop the server first. |
| `check` | Reports package versions whose content is missing from the storage, and content of no package version. |

Each command exits with 0 on success and 1 when it fails or, for `check`, when it found a problem, so you can use them in scripts and scheduled jobs.

## Back up

```shell
dotnet PaGetto.dll backup /backups/pagetto-2026-12-03.zip
```

The command refuses to overwrite an existing archive. With a SQLite database it copies the database with `VACUUM INTO`, which reads it as one snapshot while the server keeps writing, and then copies every file of the storage. The archive holds:

- `manifest.json`: when it was taken, the database type, and the number of files.
- `database/pagetto.db`: the SQLite database, when the server uses SQLite.
- `storage/...`: every file of the storage, at its path.

If a file can't be read, usually because it was deleted while the backup ran, the command skips it, logs a warning, says how many it skipped and exits with 1, since the archive is incomplete.

With SQL Server, PostgreSQL or MySQL, the archive holds the storage only: back up the database with its own tools **before** you run `backup` (see below).

## Restore

1. Stop PaGetto.
2. With a server database, restore its dump first, with the database's own tools.
3. Restore the archive:

    ```shell
    dotnet PaGetto.dll restore /backups/pagetto-2026-12-03.zip
    ```

4. Start PaGetto. It runs the database migrations, so an archive of an older version works too.
5. Run `check` (below).

The restore writes the SQLite database to the file of `Database:ConnectionString`, and every storage file of the archive into the configured storage. It refuses to replace an existing database file, and keeps storage files that exist with other content (it reports them and exits with 1). Pass `--overwrite` to replace both, for example to roll an install back:

```shell
dotnet PaGetto.dll restore /backups/pagetto-2026-12-03.zip --overwrite
```

The configured storage can be a different provider than the one the backup was taken from, so a restore also moves an install, for example from the file system to S3. The database can't change type: a SQLite backup restores to SQLite only.

## Check

```shell
dotnet PaGetto.dll check
```

The command compares the package versions in the database with the content below `packages/` in the storage, and lists:

- **Missing content**: the path of each missing file, with the feed, package and version. For a NuGet package that is the `.nupkg` or `.nuspec`, for most other ecosystems the version's archive, and for Maven, Ivy, PyPI, RubyGems, VS Code, Conan, Terraform and conda each file the database lists.
- **Orphaned content**: files of no package version, for example files added after the database backup was taken.

Quarantined versions and versions in the recycle bin count as package versions, since they keep their content. Symbols (`symbols/`) and the other files of the storage are not checked. The check only reads, so it can run while the server runs; versions pushed during the check may show up as orphaned.

Orphaned content takes space but does no harm. For missing content, push the version again, or delete it on its package page.

## Recommendations per database

| Database | Recommended backup |
| --- | --- |
| SQLite | `pagetto backup`, which includes the database. Don't copy the `.db` file of a running server by hand: with the WAL journal mode the latest changes are in the `-wal` file. |
| SQL Server | A full backup (`BACKUP DATABASE ... TO DISK`, or your managed service's automated backups), then `pagetto backup`. |
| PostgreSQL | `pg_dump --format=custom` (or your managed service's snapshots), then `pagetto backup`. |
| MySQL | `mysqldump --single-transaction` (or your managed service's snapshots), then `pagetto backup`. |

Whatever the tool, the database backup must **finish before** the storage backup starts.

## Recommendations per storage

`pagetto backup` reads the whole storage through PaGetto, which works for every provider but copies everything every time. For a large install, a provider's own copy is faster; keep the order (database first) in any case.

| Storage | Alternative to `pagetto backup` |
| --- | --- |
| File system | Copy the storage folder (in Docker, `/data`, without `/data/db` when the database is backed up separately) with `rsync` or a volume snapshot taken after the database backup. |
| Azure Blob Storage | Blob versioning and soft delete, or `azcopy sync` to another container. |
| Amazon S3 | Bucket versioning, or `aws s3 sync` to another bucket. |
| Google Cloud Storage | Object versioning, or `gcloud storage rsync` to another bucket. |
| Aliyun OSS, Tencent COS | The provider's versioning or cross-region replication. |

With versioning, a storage backup never misses a file that was deleted later, since the old version stays readable. After restoring from a provider's copy, run `check` all the same.
