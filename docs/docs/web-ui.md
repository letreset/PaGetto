# Web UI

PaGetto has a web UI for browsing packages, connecting clients, uploading packages and managing the server. Open the server's root URL (`https://your-server/`) for the default [feed](feeds.md), or `https://your-server/feeds/{slug}/` for another feed.

What a user sees depends on their [permissions](authentication.md#feed-permissions). In the `Local`, `Entra`, `Oidc`, `Saml` and `Hybrid` modes, users sign in with **Sign in** in the top bar, and anonymous visitors see a **Sign in required** page. Feeds a user can't pull from are hidden, and a signed-in user who can't pull from any feed sees **No feeds available**.

## Navigation

![The package list of the Internal feed, with the feed switcher open](./assets/web-ui/packages.png)

The top bar shows these items for the current feed:

| Item | Shown when | Contents |
|---|---|---|
| Feed switcher | The user can pull from more than one feed | Jumps to another feed. Feeds are listed in the order set on **Admin > Feeds**, each with its description |
| Packages | Always | The package list and search |
| Connect | The user can pull from the feed | The feed's URL, the client configuration for its type and how to authenticate |
| Upload | The user can push to the feed, and it is a NuGet feed | Upload from the browser, and commands to publish packages |
| Statistics | The page is [enabled](configuration.md#statistics) and the user can pull from the feed | Counts, downloads, stored size and the most downloaded and recently published packages |

A **Docs** link opens this documentation. Signed-in users also get a user menu with **My Tokens** and **Sign out**, and administrators find the **Accounts**, **Groups** and **Feeds** admin pages there.

The button next to the user menu switches between the light and the dark theme. Until you pick one, the UI follows the system setting; your choice is remembered per browser.

The globe button next to it picks the language of the UI: English or Turkish. Until you pick one, the UI follows your browser's language, and English is shown for a language without a translation; your choice is remembered per browser. Only the text is translated: dates, numbers, package names and commands look the same in every language. [Translating the web UI](Advanced/translations.md) explains how to add a language. On screens narrower than 760 px, the links and the user menu move into a menu behind the menu button.

In the `Local`, `Entra`, `Oidc`, `Saml` and `Hybrid` modes, a signed-in user who opens the root URL lands on the first feed, in the order set on **Admin > Feeds**, that they can pull from. A feed they can't pull from returns `404 Not Found`, the same as a feed that doesn't exist.

## Search and filters

The **Packages** tab lists the feed's packages, 20 per page, with numbered pages at the bottom. Type in the search box to search the feed (press `/` on any page to jump to it). The search is case-insensitive, and name matches are listed first: exact, then prefix, then anywhere in the name.

- On a NuGet feed it matches the package id, title, description, authors and tags (a tag matches when it starts with the search term), and NuGet clients (`dotnet package search`, the Visual Studio browse tab) get the same results.
- On feeds of the other types it matches the package name and the description of its versions. Packages that are only available from a mirror appear once a version has been downloaded.

A NuGet feed also has filters below the search box:

| Filter | Effect |
|---|---|
| Type | Dependencies, .NET tools or .NET templates |
| Framework | Only packages that support the chosen target framework |
| Tag | Only packages with the chosen tag. Type in the dropdown to find a tag |
| Prerelease | Show or hide prerelease versions |

The filter values come from the packages in the current feed, so each NuGet feed offers only its own frameworks and tags.

The buttons at the end of the filter row switch between a list and a grid view; the choice is remembered per browser. Each package has an **Install** button that copies its install command (the first snippet on the package page). On screens narrower than 760 px (phones) the list view hides it; switch to the grid view to use it there.

Users who can delete from the feed also see unlisted packages in the list, so they can find and relist them. Everyone else only sees listed packages, as clients do.

## Package page

![A package page with the install tabs, the readme, and the stats, About, Tags and Manage cards in the sidebar](./assets/web-ui/package.png)

A package page shows the package's readme, versions, install commands for the feed's clients, and the actions for users who may change it. What else it shows depends on the feed type: the page of each [package format](Index.md#package-formats) describes its own under **In the web UI**. On a NuGet feed it shows:

- Badges for the lowest target framework per family (for example ".NET 6.0" and ".NET Standard 2.0"; the package works on that framework or higher), and a **Frameworks** tab with every target framework.
- Install snippets in tabs, with a **Copy** button: .NET CLI, Package Manager console, `PackageReference`, Central Package Management, Paket CLI, `#r` for scripts and notebooks, `#:package` for file-based apps, and Cake. .NET tools get global and local install commands, and .NET templates a single .NET CLI tab with `dotnet new --install {id}::{version}`.
- Notes for prerelease versions, a minimum NuGet client version and required license acceptance, and the package's title and summary when they differ from the id.
- The readme (or the description when there is none) on the **Readme** tab, and the release notes on the **Release notes** tab when the package has them.
- Dependencies grouped by target framework on the **Dependencies** tab, and up to 20 packages in this feed that depend on it on the **Used by** tab (not shown for .NET tools and templates).
- The version history on the **Versions** tab, with dates, and an **Include prerelease** switch when there are prereleases. It shows the newest 5 versions until you select **Show all N versions**. The version you are viewing is marked **current** there, and the heading of the page marks it **latest** when it is the newest listed stable version. Versions stored in the feed have a downloads bar and a **Download** link; mirror-only versions have neither. Unlisted versions are only listed for users with the **Delete** permission. On a feed with a [mirror](feeds.md#mirror-read-through-cache), versions that are only available from the mirror are marked **mirror**; they are stored in the feed the first time someone downloads them. A link to a version that doesn't exist says so instead of showing another version.
- In the sidebar, the total downloads, the downloads of the shown version and the average per day since the first version was stored in the feed.
- An **About** card with the last update, the license (named after the license expression, e.g. "MIT license", when the package has one), the size, the authors, links to the project website and source repository, the copyright, and a **Download .nupkg** button. Packages stored before PaGetto recorded copyright, license expression and size get them from a one-time background task after the upgrade, which re-reads their stored `.nupkg`.
- A link to the package's [Atom feed](#atom-feed), in the **About** card.
- A **Tags** card; a tag opens the package list filtered by that tag.

On every feed type, a stored version with known vulnerabilities shows them in a card above the install commands: each advisory with its severity, a link to it on osv.dev, the affected versions and the version that fixes it. See [Vulnerability scanning](vulnerabilities.md).

### Atom feed

Every package has an Atom feed of its listed versions, newest first (at most 20), at `/packages/{id}/atom.xml`, or `/feeds/{slug}/packages/{id}/atom.xml` for a named feed. The package page links to it, so feed readers can find it from the page URL. Versions that are only available from a mirror are included, unlisted versions aren't.

Feed readers can't use the web UI's sign-in. In the `Local`, `Entra`, `Oidc`, `Saml` and `Hybrid` modes they authenticate with Basic auth: your user name and a [personal access token](#my-tokens) as the password. Users without pull permission on the feed get a 404, as on the package page.

## Unlist, relist and delete

Users with the **Delete** permission on the feed can manage versions on the package page, in the **Manage** section of the sidebar. Unlist and delete ask for confirmation first:

- **Unlist** (the button names the version, e.g. **Unlist 2.0.0**) hides a version from search and listings, but keeps it. Clients that already reference that exact version can still restore it.
- **Relist** makes an unlisted version visible again. Unlisted versions are struck through on the **Versions** tab and marked **unlisted**, with a **Relist** link; only users with the **Delete** permission see them. While you view an unlisted version, the **Manage** section offers only **Delete**; relist it from the **Versions** tab.
- **Delete** (e.g. **Delete 2.0.0**) permanently removes the version and its files, whatever the feed's [deletion behavior](feeds.md#feed-settings) is. It can't be undone, unless the [recycle bin](configuration.md#recycle-bin) is on: then the version goes there, and an administrator can restore it until it is purged.

On a feed in [read-only mode](feeds.md#feed-settings) the **Manage** section and the **Relist** links are hidden, and the actions are refused. The same goes for versions that are only available from a mirror.

Feeds of the other types name these actions after their ecosystem: **Yank** on Python, Rust and Ruby feeds, **Retract** on Dart feeds, **Deprecate** on npm feeds and **Retire** on Hex feeds. The feed's deletion behavior only applies to deletes from NuGet clients (`dotnet nuget delete`). The actions on the package page are written to the [audit log](configuration.md#audit-log) as `package_unlist_*`, `package_relist_*` and `package_delete_*` lines, and so are all changes on the **Admin** pages.

## Connect

![The Connect page of the Internal feed](./assets/web-ui/connect.png)

The **Connect** tab shows the feed's URL with a copy button, the client configuration for the feed's type, and how to authenticate for the server's [authentication mode](authentication.md#authentication-modes): which user name and password or token to use. On a NuGet feed it has commands for the .NET CLI, the NuGet CLI, `nuget.config` and Paket; on the other feeds those of their clients, as on the page of each [package format](Index.md#package-formats). In the `Local`, `Entra`, `Oidc`, `Saml` and `Hybrid` modes, users must sign in to see it. See also [Connecting a client](feeds.md#connecting-a-client).

## Upload

The **Upload** tab publishes packages to the current NuGet feed. It only appears on NuGet feeds, for users who can push to the feed, and opening it directly without push permission returns 404. Feeds of the other types are published to with their own clients; their **Connect** page shows the commands.

**Upload from browser** takes `.nupkg` and `.snupkg` files, several at a time: pick them with **browse** or drop them on the card. Before anything is sent, each file shows a preview read from its `.nuspec`: id, version, authors, license, description and the dependencies per target framework. The preview also warns when:

- the version already exists in the feed, or will replace the existing one if the feed [allows overwrites](configuration.md#enable-package-overwrites)
- the package of a symbol package isn't in the feed yet
- a file is larger than the feed's [size limit](configuration.md#maximum-package-size)

**Upload** then sends the files one at a time, packages before symbol packages, and shows a progress bar, the result and a link to the published package for each.

Browser uploads follow the same rules as `dotnet nuget push`: the push permission, the feed's [read-only mode](configuration.md#read-only-mode), its size limit and duplicate versions. They also write the same [audit](configuration.md#audit-log) lines. In the `Legacy` [authentication mode](authentication.md#authentication-modes), the card asks for the API key when one is configured. On a read-only feed, a note replaces the card.

Below the card, the tab shows the commands to publish with the .NET CLI, the NuGet CLI, Paket and PowerShellGet.

## Statistics

The **Statistics** tab (`/stats`, or `/feeds/{slug}/stats`) shows, for the current feed, how many packages and versions it has (with the unlisted, stable and prerelease counts), the total downloads, the stored size of the package files, the server version, and lists of the 10 most downloaded and the 10 most recently published packages. When `Statistics:ListConfiguredServices` is `true` (as in the shipped `appsettings.json`), it also lists the database and storage in use. Turn the page off with `Statistics:EnableStatisticsPage`, see [Statistics](configuration.md#statistics). The page returns `404` when it is turned off, and to signed-in users without pull permission on the feed.

## My Tokens

**My Tokens** in the user menu lists the signed-in user's [personal access tokens](authentication.md#personal-access-tokens-pats), and lets them create (**Create token**) and revoke (**Revoke**) tokens. A new token is shown only once. The page is available to Entra and local users; administrators create tokens for local accounts without web sign-in on **Admin > Accounts**.

## Administration

Administrators open these pages from the user menu. They share a tab row, so you can switch between them. When a newer PaGetto release exists, a notice under the tabs names it and links to its release notes (see [Release check](configuration.md#release-check)).

| Page | Contents |
|---|---|
| Accounts | Create, enable and disable [local accounts](authentication.md#local-accounts), allow or block web sign-in, make or remove administrators, unlock locked accounts, reset passwords, create tokens, and see Entra users who have signed in. A disabled account can be deleted. Each row shows whether the account is Local or Entra, its email address, and its groups: role-synced groups and manual memberships have different chips |
| Groups & permissions | Manage [groups](authentication.md#groups), their members, and their [permissions](authentication.md#feed-permissions) on each feed |
| Feeds | Create, reorder and delete [feeds](feeds.md#managing-feeds), copy each feed's service index URL, and open each feed's [settings](feeds.md#feed-settings) (including its display name, description and mirrors) |
| Vulnerabilities | The stored versions with known vulnerabilities across feeds, with filters and an export |
| Malicious packages | The local copy of the malicious packages data, a lookup of a package in it, and the packages allowed although it lists them |
| Quarantine | The versions that fail their feed's quarantine policy, to release or delete |
| Export & import | Export package versions into a [bundle](replication.md#carry-packages-to-a-disconnected-server) and import one, for servers without a connection between them |
| Background jobs | The jobs the server runs on its own with their last run, **Run now** for some of them, and the failed webhook deliveries to send again |
| Audit log | The successful package actions and administration changes, with who made them, when and from which IP address |

### Feeds

![Admin > Feeds with four feeds](./assets/web-ui/admin-feeds.png)

Drag a feed by its handle to change the order. The order is saved right away, and is used by the feed switcher and to pick the feed a user lands on.

### Accounts

![Admin > Accounts with five local accounts](./assets/web-ui/admin-accounts.png)

**New account** opens the form for a local account. The other actions are in the **Actions** menu (⋮) at the end of each row; **Edit account…**, **Reset password…**, **New token…** and **Delete account…** open a dialog. Entra accounts only have the enable, web sign-in and delete actions. See [Local accounts](authentication.md#local-accounts).

**Tokens** in the same menu, for every account, lists the account's [personal access tokens](authentication.md#personal-access-tokens-pats) with their prefix, creation and last use, expiry and state (active, expired or revoked); the token itself is never shown. **Revoke** revokes one token and **Revoke all** every active one, after a confirmation. Both are written to the [audit log](configuration.md#audit-log).

### Groups & permissions

![Admin > Groups & permissions with three groups, and the permissions of the Developers group on each feed](./assets/web-ui/admin-groups.png)

**New group** opens the form for a group, with an optional **App role value** that links it to an Entra app role, an [OpenID Connect](oidc.md) or [SAML](saml.md) group, or an [LDAP](ldap.md) group (its common name or DN); it can't be changed afterwards. The pencil button next to a group edits its name and description; members, permissions and the app role link are kept. Add members to a group with **Add member**, and remove one with the x on its chip. Single sign-on users (Entra ID, OpenID Connect or SAML) and LDAP users can't be added to or removed from a role-linked group by hand: their membership follows their roles or groups at the provider or in the directory. **Delete group** removes the group with its memberships and permissions. Open **Feed permissions** under a group to set its **Pull**, **Push** and **Delete** permissions on each feed, then select **Save permissions**; the button is enabled once a box changes. Clearing all three removes the group's access to that feed.

### Vulnerabilities

**Vulnerabilities** lists every finding of the [vulnerability scan](vulnerabilities.md), most severe first and 50 per page: the severity, the package and version with its feed (linked to its package page), the advisory with its summary (linked to osv.dev), the version that fixes it and when it was found, in UTC. Filter by feed, by severity (a severity and everything above it) and by text in the package name or advisory id. **Export CSV** and **Export JSON** download every finding that matches the filters, with the aliases, CVSS score and affected versions too.

### Malicious packages

**Malicious packages** shows the local copy of the [malicious packages data](malicious-packages.md): each ecosystem with how many packages it lists, when it was last refreshed and the error of a failed refresh. **Look up a package** lists the advisories that name a package (linked to osv.dev). **Allowed packages** lists the packages and versions served although the data lists them, with the reason, who allowed them and when; **Remove** blocks one again. The form below allows a package of an ecosystem, either every version or the one given, and needs a reason. **Blocked downloads** opens the audit log filtered to `malicious_package_blocked`.

### Quarantine

**Quarantine** lists the versions of every feed that are held back by the feed's [quarantine policies](quarantine.md), newest first, with the package, version, feed, reason and date. **Release** serves a version again and **Delete** removes it; both ask for confirmation. **Quarantine history** opens the audit log filtered to `package_quarantined`.

### Background jobs

**Background jobs** lists the jobs the server runs on its own: the token expiry emails, the package metadata backfill, the [audit retention](configuration.md#audit-retention), the [retention cleanup](configuration.md#package-auto-deletion) (with the recycle bin purge), the [webhook](feeds.md#webhook) delivery, the [feed replication](replication.md), the [vulnerability scan](vulnerabilities.md), the [malicious packages](malicious-packages.md) refresh and the [release check](configuration.md#release-check). Each row shows when the job runs, when its last run started (in UTC), how long it took, and its result with a short summary, such as "Removed 12 versions, purged 3 from the recycle bin", the error of a failed run, or the setting that turns the job off. **Run now** starts a job such as the retention cleanup or the feed replication without waiting for its next run.

**Failed webhook deliveries** lists the latest 100 package changes that could not be sent to their feed's webhook, newest first, with the feed, event, package and the error of the last attempt. **Retry** sends one again.

Each replica runs its own jobs and keeps their runs in memory, so the page shows the runs of the replica that serves it since it started. Starting a job and retrying a delivery are stored in the audit log as `background_job_started` and `webhook_delivery_retried`.

### Audit log

**Audit log** lists the successful package uploads, unlists, relists and deletes, from clients and from the web UI, and every change on the **Admin** pages, newest first and 50 per page. Each row shows the time in UTC, the [event](configuration.md#audit-log), the actor, the target (the account, group or feed that was changed, or the package id and version with its feed), the detail and the client IP address. Filter by event, actor, feed, target or package id, and a range of days in UTC. Denied and failed attempts are only in the server log. Events are kept for `Audit:RetentionDays` days, 30 by default (see [Audit retention](configuration.md#audit-retention)).
