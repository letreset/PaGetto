# Generic feeds for files

A feed of the type **Generic** stores files of any kind at a path: installers, build outputs, firmware, tool binaries, archives. Any HTTP client uploads and downloads them, such as `curl` and `wget`, and the feed can mirror another HTTP location.

A feed serves one kind of package. Its type is chosen when the feed is created and can't be changed afterwards.

## Create a generic feed

On **Admin > Feeds**, press **New feed** and choose the type **Generic** (see [Managing feeds](feeds.md#managing-feeds)). The files are below `/files/`, clear of the pages of the web UI:

```
https://your-server/feeds/releases/files/
```

The feed's **Connect** page shows the URL with the commands below filled in.

## Paths

A file is stored at the path it is uploaded to, below `files/`, for example `files/my-tool/1.2.0/my-tool-linux-x64.tar.gz`. Folders are created as needed and disappear with their last file. To keep versions of a file, put the version in its path, as in the example.

- Paths are matched regardless of case; the web UI and the listings show them as they were first uploaded.
- A path is at most 128 characters. A folder or file name can't be empty, `.` or `..`, end with a dot or a space, or contain `\ : * ? " < > |` or `%`.
- A file can't be stored where the feed has a folder, or below another file: with `a/b.zip` stored, `a` and `a/b.zip/c` are refused with `409 Conflict`.
- A name that ends with `.sha1`, `.md5`, `.sha256` or `.sha512` is the checksum of the file before it (see below), never a file of its own.

## Upload, download and delete

| Request | Effect | Permission |
|---|---|---|
| `PUT files/{path}` | Stores the request body as the file at the path; `201 Created` | push |
| `GET files/{path}`, `HEAD files/{path}` | The file, with `X-Checksum-SHA1`, `X-Checksum-MD5` and `X-Checksum-SHA256` headers, `ETag` and `Last-Modified` | pull |
| `GET files/{path}.sha256` (`.sha1`, `.md5`, `.sha512`) | The file's checksum as hex | pull |
| `GET files/{folder}/` | The folder's directory listing (see below) | pull |
| `DELETE files/{path}` | Deletes the file; `204 No Content` | delete |

```bash
# Upload; a URL that ends with a slash takes the local file's name
curl --fail-with-body -u USERNAME:YOUR_TOKEN -T my-tool-1.2.0.tar.gz \
  https://your-server/feeds/releases/files/my-tool/1.2.0/

# Download
curl -fLO -u USERNAME:YOUR_TOKEN https://your-server/feeds/releases/files/my-tool/1.2.0/my-tool-1.2.0.tar.gz

# Delete
curl --fail-with-body -u USERNAME:YOUR_TOKEN -X DELETE \
  https://your-server/feeds/releases/files/my-tool/1.2.0/my-tool-1.2.0.tar.gz
```

PaGetto checks each upload:

- A file must not be larger than the feed's **Max package size**.
- A file that the feed already has is rejected with `409 Conflict`, unless the feed's **Package overwrite policy** is **Allow all** (a file has no prerelease versions, so **Prerelease only** doesn't replace it). Uploading the same content again succeeds, since clients retry. A replaced file starts again with no downloads.
- An uploaded checksum (`PUT files/{path}.sha256`) is compared with the stored file and rejected with `400 Bad Request` when it differs; it is not stored. A checksum of a file the feed doesn't have is accepted and ignored.
- A read-only feed refuses every upload and delete with `403 Forbidden`, and the storage quota applies as on every feed.

Errors are plain text, so `curl --fail-with-body` prints them.

A deleted file goes to the [recycle bin](configuration.md#recycle-bin) when it is on, like a deleted version on other feeds.

### Directory listings

A path that ends with a slash is the listing of a folder: `files/` is the root, `files/my-tool/` a folder. A folder without its slash redirects to it. The listing is HTML by default, with links relative to the folder, so `wget -r -np` can download a whole folder:

```bash
wget -r -np -nH --cut-dirs=3 --user USERNAME --password YOUR_TOKEN \
  https://your-server/feeds/releases/files/my-tool/1.2.0/
```

With `Accept: application/json`, or `?format=json` in the URL, it is JSON:

```json
{
  "path": "my-tool/",
  "entries": [
    { "name": "1.2.0", "path": "my-tool/1.2.0/", "type": "folder", "size": 1048576, "lastModified": "2026-12-10T08:00:00Z" },
    { "name": "README.md", "path": "my-tool/README.md", "type": "file", "size": 512, "lastModified": "2026-12-09T15:30:00Z", "downloads": 3 }
  ]
}
```

Folders come first, then files, each by name. A folder's size and date are those of all the files below it. A folder that has no files is `404 Not Found`, except the root.

### Authentication

With `Authentication:Mode` set to `Local`, `Entra` or `Hybrid`, send a username and a [personal access token](authentication.md#personal-access-tokens-pats) with Basic authentication (`curl -u`, `wget --user --password`); a local account's own password works too. An anonymous request is challenged with `WWW-Authenticate: Basic realm="PaGetto"`. The account needs the **pull** permission on the feed to download and list, **push** to upload and **delete** to delete (see [Feed permissions](authentication.md#feed-permissions)).

With the `Legacy` mode, a feed without configured credentials needs no password to download. Uploading and deleting need one of the configured API keys, as the Basic password or in the `X-NuGet-ApiKey` header.

## Mirror another HTTP location

A generic feed can mirror other HTTP locations, such as a download server or another generic feed. On the feed's settings page, add a mirror with its URL, for example `https://downloads.example.com/releases` (see [Mirror](feeds.md#mirror-read-through-cache) for the settings every mirror has). Then:

- A file the feed doesn't have is requested from the mirror at the same path below the mirror's URL: `files/my-tool/1.2.0/tool.zip` is `https://downloads.example.com/releases/my-tool/1.2.0/tool.zip`. It is checked against the mirror's `.sha1` of the file when the mirror has one, stored in the feed and served from there afterwards.
- A file uploaded to the feed hides the mirror's file at the same path.
- Listings only show the files stored in the feed, not the mirror's.
- With several mirrors, the first one that has a file serves it. A mirror that is unreachable is skipped.

## In the web UI

A generic feed's **Files** page shows the folders and files of its root, with their size, date and downloads; folders open their own page. A file's page shows its path, size, date, downloads and the mirror it came from, its SHA-256, SHA-1, MD5 and SHA-512 (each a link to the checksum's URL), a **Download** button and the `curl` line to download it. Files that are only available from a mirror appear once they have been downloaded.

Users with the **push** permission can upload files to the shown folder, or to a subfolder of it, from the browser. Users with the **delete** permission can delete a file on its page.

## Feed settings and limits

Most [feed settings](feeds.md#feed-settings) apply to generic feeds as to any other feed. These differ:

| | Generic feeds |
|---|---|
| Retention | Version limits don't apply, as a file has one content at a time. Unused mirrored files are removed as on other feeds. See [auto-deletion](configuration.md#package-auto-deletion) |
| Vulnerability scanning | Not available: files have no ecosystem to look them up in |
| SBOM | A document with the file's package URL (`pkg:generic/{folder}/{name}@latest`) and checksums |
| Upload from the browser | On the folder's page |
