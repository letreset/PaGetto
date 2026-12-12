# Conda feeds

A feed of the type **Conda** is a [conda](https://docs.conda.io/) channel: `conda install`, `mamba install`, `micromamba install` and `pixi add` work against it, packages are uploaded to it with `curl` or `rattler-build upload`, and it can mirror conda-forge or another channel.

A feed serves one kind of package. Its type is chosen when the feed is created and can't be changed afterwards.

## Create a conda feed

On **Admin > Feeds**, press **New feed** and choose the type **Conda** (see [Managing feeds](feeds.md#managing-feeds)). The channel is below `/conda`, clear of the pages of the web UI:

```
https://your-server/feeds/science/conda
```

The feed's **Connect** page shows the URL with the commands below filled in.

## Install packages

With user accounts (`Local`, `Entra`, `Oidc`, `Saml` or `Hybrid` mode), the clients send a username and a personal access token (PAT) from **My Tokens** as the password; the username can be `__token__`. conda and mamba take the credentials from the channel URL:

```bash
conda install -c https://__token__:YOUR_TOKEN@your-server/feeds/science/conda mypackage
mamba install -c https://__token__:YOUR_TOKEN@your-server/feeds/science/conda mypackage
```

or from `.condarc`:

```yaml
channels:
  - https://__token__:YOUR_TOKEN@your-server/feeds/science/conda
  - conda-forge
channel_priority: strict
```

pixi keeps the credentials per host name, apart from the channel URL; the name is without a port, since pixi looks the credentials up by the host name alone:

```bash
pixi auth login your-server --username __token__ --password YOUR_TOKEN
pixi workspace channel add https://your-server/feeds/science/conda
pixi add mypackage
```

A token is also accepted as a bearer token (`pixi auth login your-server --token YOUR_TOKEN`). In the `Legacy` mode the credentials are a configured username and password, or a username and an API key.

The channel serves, for each subdir conda knows (`noarch`, `linux-64`, `linux-aarch64`, `osx-64`, `osx-arm64`, `win-64` and the others), its index as `repodata.json`, `repodata.json.zst` (which conda, mamba and pixi read) and `repodata.json.bz2`, and the package files. A subdir without packages has an empty index, since conda needs one for `noarch`. The clients revalidate the index with its `ETag` before every solve. `current_repodata.json`, sharded indexes and JLAP patches are not served, so the clients read `repodata.json.zst`.

## Upload packages

Uploads take a `PUT` of the package file to its subdir, the path Artifactory uses:

```bash
curl --fail-with-body -u __token__:YOUR_TOKEN -T mypackage-1.0.0-h0_0.conda \
  https://your-server/feeds/science/conda/noarch/

rattler-build upload artifactory --url https://your-server/feeds/science --channel conda \
  --username __token__ --password YOUR_TOKEN mypackage-1.0.0-h0_0.conda
```

Uploads need the push permission (see [Feed permissions](authentication.md#feed-permissions)); the answer is `201 Created`.

- Both package formats are accepted: `.conda` (a zip with zstandard-compressed tarballs) and `.tar.bz2`. The file name is `{name}-{version}-{build}` with its extension, and the name is lowercase.
- The package's `info/index.json` must have the name, version and build of the file name and the subdir it is uploaded to. Its fields, with the file's `md5`, `sha256` and `size`, are the package's entry in the index; `info/about.json` gives the summary, license, links and readme of the package page.
- A version is one package version of the feed, with every build for every subdir as one of its files. Versions are ordered as conda orders them (`1.0rc1` before `1.0`, `1.1` the same as `1.1.0`); a version with `rc`, `a`, `b` or `dev` is a prerelease.
- The same file again changes nothing. A file of the same name with other content is refused with `409 Conflict` unless the feed's **Package overwrite policy** allows it.
- A file must not be larger than the feed's **Max package size**, and the storage quota and read-only mode apply as on every feed.

Unlisting a version in the web UI removes all its builds from the index; they can still be downloaded. Deleting a version goes to the [recycle bin](configuration.md#recycle-bin) when it is on.

## Mirror conda-forge

A conda feed can mirror other conda channels: conda-forge (`https://conda.anaconda.org/conda-forge`), another channel of anaconda.org or prefix.dev, or the channel URL of another conda feed. Add them on the feed's settings page under **Mirrors**:

- Each mirror's index of a subdir (`repodata.json.zst`, or `repodata.json` when the mirror has no compressed one) is read whole and merged into the feed's index, so the clients see the feed's packages and the mirrors' in one channel. Of the mirrors, the first that has a file serves it.
- A package file is stored in the feed on its first download, checked against the SHA-256 of the mirror's index, and served from the feed afterwards, also when the mirror is down. It keeps the mirror's index entry, which may differ from the package's own `index.json`: conda-forge patches the dependencies of packages found to be wrong.
- The mirrors' packages of a name that has a version uploaded to the feed are not served, so an internal package can't be replaced by a package of the same name on conda-forge.
- A mirror's index is kept for the feed's **Upstream index cache** duration (or its **Upstream listing cache** duration when that is not set) and then revalidated with its `ETag`. conda-forge's index of `linux-64` is several hundred megabytes, so it and the merged index are kept as temporary files on the server, built again when a package of the feed or a mirror's index changes.

To get every package through the feed, list only the feed as a channel:

```yaml
channels:
  - https://__token__:YOUR_TOKEN@your-server/feeds/forge/conda
```

## The web UI

The feed's page lists its packages. The page of a version shows the summary, license and links of its `info/about.json`, the install commands for conda, mamba and pixi, the dependencies of its builds, and its **Files**: each build with its subdir, build string, size and SHA-256. Packages that only a mirror has appear once they were downloaded.
