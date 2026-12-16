# Import repositories from Artifactory and Nexus

The `import artifactory` and `import nexus` commands copy a repository of a JFrog Artifactory or Sonatype Nexus Repository 3 server into a PaGetto feed. They read it through the server's API, so the packages don't have to be uploaded again by hand.

| Repository | Feed type | Copied |
|---|---|---|
| NuGet | [NuGet](../nuget.md) | Packages. Symbol packages are skipped |
| npm | [npm](../npm.md) | Packages, dist-tags and deprecations |
| Maven (and Gradle or sbt repositories of Artifactory) | [Maven](../maven.md) | Every file of a version, releases and snapshots. PaGetto writes the checksums and `maven-metadata.xml` itself |
| PyPI | [PyPI](../pypi.md) | Wheels and sdists, and which versions are yanked |

Versions keep their publication date: the one in the npm registry document, and for the other formats the date the file was stored on the old server.

Not copied are users, groups, permissions, download counts, and other properties of the old server. [Set up the permissions](../authentication.md) of the feed in PaGetto.

## Steps

1. Create a feed of the repository's type on **Admin > Feeds**.
2. Use an account of the old server that can read the repository. In Artifactory it must also be allowed to search with AQL, which anonymous users often are not.
3. Put its password into the environment variable `PAGETTO_IMPORT_PASSWORD`, or an access token into `PAGETTO_IMPORT_TOKEN`. They are not options of the command, because other users of the machine can see those.
4. Run the command with the same configuration as the PaGetto server, which may keep running:

```shell
export PAGETTO_IMPORT_PASSWORD='...'

# https://<server>/artifactory, then the key of the repository
dotnet PaGetto.dll import artifactory https://example.jfrog.io/artifactory npm-local --feed npm --username importer

# The URL of the Nexus server, then the name of the repository
dotnet PaGetto.dll import nexus https://nexus.example.com maven-releases --feed maven --username importer --report maven.csv
```

In Docker, pass the variable on to the running container:

```shell
docker exec -e PAGETTO_IMPORT_PASSWORD pagetto dotnet PaGetto.dll import nexus https://nexus.example.com pypi-hosted --feed pypi --username importer
```

| Option | Meaning |
|---|---|
| `--feed <slug>` | The feed to copy into. Required. It can't be a [group feed](../feeds.md#group-feeds) |
| `--username <name>` | The account, with the password in `PAGETTO_IMPORT_PASSWORD`. Leave it out to use the token in `PAGETTO_IMPORT_TOKEN`, sent as a Bearer token, or to read anonymously. For a Nexus user token, use its name code here and its pass code as the password |
| `--report <file>` | Write a CSV file with the outcome of each file. An existing file is replaced |

## Results

The command prints each file it copied and each one it didn't, and the totals at the end. The outcomes, which are also in the report, are:

| Outcome | Meaning |
|---|---|
| `Copied` | The file is now in the feed |
| `AlreadyThere` | The feed had it, for example from an earlier run. It is not downloaded again |
| `Skipped` | The file is not a package of the feed's type, or has a name PaGetto can't store |
| `Conflict` | The feed has this version or file with other content. It is kept, even if the feed allows overwriting |
| `Failed` | The file could not be downloaded or is not valid, or the tags, deprecations or yanked versions of a package could not be read |

The command exits with 1 if there were conflicts or failures, or if it could not finish.

NuGet packages the feed has are compared by size only, the others by checksum. Every download is checked against the checksum the old server lists.

## Continue or repeat an import

Run the same command again to continue an import that was interrupted or had failures. It copies only what the feed doesn't have. This also lets you copy most packages ahead of time, and run the import once more for the packages published since, right before you switch your clients over.

Every run sets the npm dist-tags, deprecations and yanked versions as they are on the old server, so a later run moves back a dist-tag that was changed in PaGetto meanwhile. A version you deleted from the feed is copied again.

## What to know

- **Repositories that combine others:** import the repositories that a virtual repository of Artifactory combines, not the virtual repository. The same is best for a group repository of Nexus.
- **Proxies:** to replace a remote (proxy) repository, give the feed a [mirror](../feeds.md#mirror-read-through-cache) instead. To keep what the proxy has cached, import `<repository>-cache` from Artifactory or the proxy repository from Nexus.
- **Limits of the feed:** like a [bundle import](../replication.md#carry-packages-to-a-disconnected-server), the command ignores the feed's size limit, storage quota and read-only mode. Its [quarantine policies](../quarantine.md) apply, and so do its [retention limits](../configuration.md#package-auto-deletion), so raise those before you import old versions.
- **Audit log:** a run that copied something is stored as one `repository_imported` event with the number of files.
