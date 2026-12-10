# Conan feeds for C and C++

A feed of the type **Conan** is a [Conan 2](https://docs.conan.io/2/) remote: `conan upload`, `conan install`, `conan search`, `conan list` and `conan remove` work against it, and it can mirror ConanCenter or another Conan remote.

A feed serves one kind of package. Its type is chosen when the feed is created and can't be changed afterwards.

## Create a Conan feed

On **Admin > Feeds**, press **New feed** and choose the type **Conan** (see [Managing feeds](feeds.md#managing-feeds)). The remote is below `/conan`, clear of the pages of the web UI:

```
https://your-server/feeds/cpp/conan
```

The feed's **Connect** page shows the URL with the commands below filled in.

## Add the remote and sign in

```bash
conan remote add cpp https://your-server/feeds/cpp/conan
conan remote login cpp USERNAME -p YOUR_TOKEN
```

With user accounts (`Local`, `Entra`, `Oidc`, `Saml` or `Hybrid` mode), Conan signs in with your username and a personal access token (PAT) from **My Tokens** as the password. The server answers with the token, which Conan keeps for the remote and sends as a bearer token from then on, so it stays valid until the token expires or is revoked. A password is refused: Conan shows `Wrong user or password` for it.

In CI, set the credentials in the environment instead; Conan signs in when the server asks it to:

```bash
export CONAN_LOGIN_USERNAME_CPP=USERNAME
export CONAN_PASSWORD_CPP=YOUR_TOKEN
```

In the `Legacy` mode an API key is the password. The `Legacy` mode with configured `Credentials` is not supported, since Conan sends its token as a bearer token, which that mode doesn't accept.

## Upload, install, search and remove

```bash
# Build the package and upload the recipe with its binaries
conan create .
conan upload "mylib/1.0" -r cpp

# Install it in a project with conanfile.txt ([requires] mylib/1.0)
conan install . -r cpp --build=missing

# Search and list
conan search "mylib" -r cpp
conan list "mylib/1.0:*" -r cpp

# Remove a binary, a recipe revision or the whole version
conan remove "mylib/1.0:*" -r cpp
conan remove "mylib/1.0" -r cpp
```

Uploads need the push permission, removals the delete permission (see [Feed permissions](authentication.md#feed-permissions)).

- A recipe version (`name/version` or `name/version@user/channel`) is one package version of the feed, with all its recipe revisions and binaries. Names are matched regardless of case.
- Conan uploads the files of a revision one by one, `conanmanifest.txt` last. A revision is listed once its manifest is stored, and it was created at that time.
- A file must not be larger than the feed's **Max package size**, and the storage quota and read-only mode apply as on every feed.
- A revision is named by the hash of its manifest, so uploading it again normally changes nothing; Conan skips revisions the server has. A file of a complete revision with other content (`conan upload --force` compresses the files again) is refused with `409 Conflict` unless the feed's **Package overwrite policy** allows it; a version with a `-` before any `+`, such as `1.0-rc.1`, is a prerelease.
- Removing a whole recipe version goes to the [recycle bin](configuration.md#recycle-bin) when it is on, and so does removing its last recipe revision. Removing a binary, or one of several recipe revisions, deletes those files at once.
- `conan search` without a slash matches names (`conan search "zlib"`, `conan search "zl*"`); with a slash it matches references (`conan search "zlib/1.3*"`).

Each download of a recipe (`conanfile.py`) or of a binary (`conan_package.tgz`) counts as a download of the version.

## Mirror ConanCenter

A Conan feed can mirror other Conan 2 remotes: ConanCenter (`https://center2.conan.io`), a Conan remote of Artifactory, or the remote URL of another Conan feed. Add them on the feed's settings page under **Mirrors**:

- The first mirror that has a recipe version lists its revisions; `latest` is the newest revision of the feed and the mirror together. Searches combine the feed's recipes with every mirror's.
- A recipe or binary revision is stored in the feed with all its files on its first download, and served from the feed afterwards, also when the mirror is down.
- A recipe version uploaded to the feed hides that version of the mirrors, so an internal package can't be replaced by one of the same name and version on ConanCenter.
- Listings of the mirrors are cached for the feed's **Upstream listing cache** duration.

To get every dependency through the feed, disable the default remote on the clients:

```bash
conan remote disable conancenter
```

## The web UI

The feed's page lists its recipe versions. The page of a version shows the description, license, homepage and topics of its latest `conanfile.py`, the install commands, its **Revisions** with the number of binaries of each, and its **Binaries**: the binaries of the latest recipe revision with their settings, options and size. Versions that only a mirror has appear once they were downloaded.

## REST API

The remote implements the parts of the Conan REST API that Conan 2 uses, below `/feeds/{slug}/conan`:

| Request | Effect |
|---|---|
| `GET v1/ping` | `X-Conan-Server-Capabilities: revisions` |
| `GET v2/users/authenticate` | The token for Basic credentials (see above) |
| `GET v2/users/check_credentials` | The signed-in username |
| `GET v2/conans/search?q=` | `{"results": ["name/version@_/_", ...]}` |
| `GET v2/conans/{name}/{version}/{user}/{channel}/latest`, `/revisions` | The latest or every recipe revision with its time |
| `GET .../revisions/{rrev}/files`, `GET`/`PUT .../files/{path}` | A recipe revision's files |
| `GET .../revisions/{rrev}/search` | The binaries of a recipe revision with their `conaninfo.txt` |
| `GET .../revisions/{rrev}/packages/{package_id}/latest`, `/revisions` | The latest or every revision of a binary |
| `GET .../packages/{package_id}/revisions/{prev}/files`, `GET`/`PUT .../files/{path}` | A package revision's files |
| `DELETE` of a recipe, a recipe revision, `.../packages`, a binary or a package revision | Removes it |

A missing user and channel are `_` in paths. Errors are plain text, which Conan shows.
