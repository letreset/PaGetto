# Replication and air-gapped transfer

There are two ways to have the same packages on several PaGetto servers:

- **Replication** keeps a feed in sync with a feed on another server over the network, for example to have packages close to every site.
- **Bundles** carry packages in a file to a server that has no connection to the first one.

Both copy versions as they are stored, for every [feed type](feeds.md#feed-types): the content and its hashes, the metadata, the publish date, whether the version is listed, and tags (npm dist-tags and OCI tags). Images come with their layers. Download counts, permissions, feed settings and NuGet symbol files are not copied. A [quarantined](quarantine.md) version is not copied, and the quarantine policies of the receiving feed apply to every version it gets.

## Replicate a feed

A feed is replicated with one feed of the same type on another server. Both servers must run a version of PaGetto with the same replication format; otherwise the replication fails with a message that says so. Open the feed's settings on **Admin > Feeds**, and fill in the **Replication** section:

| Setting | Value |
|---|---|
| Direction | **Pull**: this feed follows the other one. **Push**: the changes of this feed are sent to the other one. Set it up on one of the two servers only |
| The other feed's URL | The feed's URL, such as `https://packages.example.com/feeds/internal`. The service index URL that **Admin > Feeds** copies works too |
| Token | A [personal access token](authentication.md#personal-access-tokens-pats) of the other server, best of an account of its own. Pull needs the **pull** permission on the other feed; push needs **pull**, **push** and **delete**. For a server in `Legacy` mode, its API key |
| Username | Only to sign in with a username and the token as the password, e.g. the credentials of a server in `Legacy` mode |
| Full comparison every | How often the two feeds are compared even if nothing says that they changed, 60 minutes by default |
| Webhook secret (pull) | Lets the other feed's webhook start a replication, see [below](#replicate-right-after-a-change) |

The section shows when the feed was last replicated and what that did, or why it failed. **Admin > Background jobs** has the job **Feed replication** with **Run now**, which replicates every feed. A version that could not be copied is tried again by the next replication.

### What is kept in sync

Each replication compares the source (the other feed for pull, this feed for push) with what it had the last time, and applies what changed:

- New versions, and versions with other content or metadata, are copied. A version the target has with other content is replaced, whatever the target's overwrite setting is.
- Versions that were unlisted or relisted, and tags that were set, moved or removed, change at the target too.
- Versions deleted or quarantined at the source are deleted at the target. They go to its [recycle bin](configuration.md#recycle-bin) if that is on.

The target keeps what is its own:

- Packages that only the target has stay. A replication never deletes a version that the source didn't have before.
- A version deleted at the target, by a user or by its retention limits, stays deleted until it changes at the source. Check **Copy everything again** and save to copy those once more.

Versions the source stored from its mirrors are replicated like the others, as packages of the target: they aren't removed by the target's [cleanup of unused mirrored versions](configuration.md#package-auto-deletion). A version of which the source has only a part, such as a mirrored image whose layers nobody has downloaded, is reported as failed and copied once the rest is there.

To let people only download from a site's feed that pulls, make it read-only: replication still writes to it. A feed that receives a push can't be read-only, and refuses versions beyond its storage quota; a feed that pulls always stores what it gets. [Group feeds](feeds.md#group-feeds) have no packages of their own, so replicate their members.

### Replicate right after a change

A feed that **pushes** sends a change a few seconds after it is made through a client or the web UI. Changes by retention rules are sent with the next full comparison.

A feed that **pulls** hears of a change from the [webhook](feeds.md#webhook) of the feed it follows:

1. In the pulling feed's settings, set a **Webhook secret** in the **Replication** section.
2. In the settings of the feed it follows, set the webhook's **URL** to the pulling feed's URL followed by `/api/v1/replication/notify`, such as `https://site.example.com/feeds/internal/api/v1/replication/notify`, and its **Secret** to the same secret.

A feed has one webhook. When several feeds follow it, the others notice changes at their own interval. They can also follow each other in a chain, since a feed that got changes sends the event `feed_replicated` to its webhook.

Changes a feed pulled are stored in its audit log as one `feed_replicated` event of the actor `replication`, with the number of changes. A feed that receives a push logs each change with the same events as a client's, under the name of the token's account.

## Carry packages to a disconnected server

A **bundle** is a zip archive with package versions and a `manifest.json` that lists them with the SHA-256 of every file. Export one on a server with a connection, carry it over, and import it. To bring in packages from the internet, give the feeds of the connected server [mirrors](feeds.md#mirror-read-through-cache): everything that is downloaded through them is stored, and can be exported.

Administrators export and import on **Admin > Export & import**. For large bundles use the commands below, since a browser upload is limited by `MaxPackageSizeMiB` and by reverse proxies. Run them with the same configuration as the server, which may keep running:

```shell
# On the connected server: everything, some feeds or packages, or what changed since a date (UTC)
dotnet PaGetto.dll bundle export /transfer/packages.zip
dotnet PaGetto.dll bundle export /transfer/packages.zip --feed npm --feed internal --package left-pad
dotnet PaGetto.dll bundle export /transfer/december.zip --since 2026-12-01

# On the disconnected server
dotnet PaGetto.dll bundle import /transfer/packages.zip
```

| Option | Meaning |
|---|---|
| `bundle export --feed <slug>` | A feed to export; can be repeated. Every feed by default |
| `bundle export --package <name>` | A package to export; can be repeated. Every package by default |
| `bundle export --since <date>` | Only versions stored, listed, unlisted or otherwise changed since this date or time in UTC, such as `2026-12-01` or `2026-12-01T08:00`. Versions stored before the upgrade to the first PaGetto with bundles count as changed at the upgrade |
| `bundle import --create-feeds` | Create the feeds of the bundle this server doesn't have. Grant permissions on them afterwards |
| `bundle import --overwrite` | Replace versions a feed has with other content. They are kept and reported otherwise |

Both commands exit with 1 when something was left out, kept or failed, and list it.

An import stores the versions in the feeds with the same slug, which must have the same type. The checksum of every file is checked, and a version with a damaged file is not stored. Versions that are there already are skipped, so a bundle can be imported again after a failure, and bundles may overlap. An import only adds and changes versions: deletions are not part of a bundle.

The checksums find damage, not tampering: whoever can change the bundle can change them too. Protect the bundle on its way like the packages themselves.

Each feed that got versions has a `bundle_imported` event in the audit log with their number, and an export on the admin page is logged as `bundle_exported`.
