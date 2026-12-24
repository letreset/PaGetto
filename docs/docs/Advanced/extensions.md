# Adding a feed type with an extension

An extension adds a feed type for a package format PaGetto doesn't have, such as an internal one, without changing PaGetto. It is a .NET assembly in the server's extensions folder. The feeds of its type work like the others: permissions, tokens, groups, retention, quarantine, the recycle bin, promotion, webhooks, backup, replication, SBOMs and the web UI come from PaGetto.

:::warning

An extension runs inside the server, with everything the server can reach: the database, the storage, the configuration and its secrets. There is no sandbox. Only install extensions you trust, and let only administrators write to the extensions folder.

:::

## Install an extension

1. Put the extension in a subfolder of the extensions folder that has the name of its assembly:

   ```text
   extensions/
     TemplateFeedType/
       TemplateFeedType.dll
       TemplateFeedType.deps.json
   ```

2. Restart PaGetto. The log says `Loaded the feed type Template from ...`.
3. Create a feed of the new type on **Admin > Feeds**.

The extensions folder is `extensions` in the application's folder, or the one `ExtensionsPath` names (see [Configuration](../configuration.md#extensions)). With Docker, mount it:

```shell
docker run -d --name pagetto -p 5000:8080 -v pagetto-data:/data \
  -v ./extensions:/app/extensions:ro \
  letreset/pagetto:latest
```

Every replica needs the same extensions, and so do the commands that work on the data (`backup`, `restore`, `check`, `bundle`) and a server that replicates a feed or imports a bundle of the type.

PaGetto doesn't start when an extension can't be loaded, and says which one and why. When an extension is removed, its feeds and packages stay in the database: PaGetto logs a warning, the web UI shows the feeds as `Unknown`, their clients get 404, and version limits aren't applied to them. They work again once the extension is back.

## Write an extension

[`samples/TemplateFeedType`](https://github.com/letreset/PaGetto/tree/main/samples/TemplateFeedType) is a complete extension for project templates: zip archives with a `template.json`, uploaded with `PUT` and listed in an `index.json`. PaGetto's own R feeds are defined by the same contract (`CranFeedType`), with mirrors and an index cache.

Create a Razor class library (or a plain class library, if it has no views) that references [`PaGetto.Web`](https://www.nuget.org/packages/PaGetto.Web):

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AddRazorSupportForMvc>true</AddRazorSupportForMvc>
  </PropertyGroup>

  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="PaGetto.Web" Version="1.0.0" />
  </ItemGroup>

</Project>
```

Reference the oldest PaGetto version the extension should run on: one built against a newer version than the server's isn't loaded. The server uses its own copy of every assembly it has. An extension that uses other NuGet packages sets `<EnableDynamicLoading>true</EnableDynamicLoading>`, which copies them to the output, and is installed with its whole output folder. Each extension gets its own copy of those.

### The feed type

A public class derived from `FeedTypeExtension` describes the feed type, and an assembly attribute states the contract version:

```csharp
[assembly: PaGettoExtension(PaGettoExtensionAttribute.CurrentContractVersion)]

public sealed class TemplateFeedType : FeedTypeExtension
{
    public const FeedType TypeValue = (FeedType)1000;

    public override FeedType Type => TypeValue;
    public override string Key => "Template";
    public override string DisplayName => "Template";
    // ...
}
```

| Member | Purpose |
|---|---|
| `Type` | The value stored in the database with each feed: 1000 or higher, different from that of the other extensions on the server. **Never change it** |
| `Key` | The name in the API, webhooks, bundles and metrics. Never change it either |
| `DisplayName` | The name in the web UI |
| `VersionComparer` | Orders versions, for the latest version, the version list and retention. It must accept any string |
| `GetClientUrl` | The URL clients are configured with |
| `ReadPackage` | Reads the stored manifest of a version: the name as published, license, dependencies, links, topics and further facts, for the package page and the SBOM |
| `GetInstallCommands` | The install tabs of the package page. The package list copies the first |
| `ConfigureServices` | Registers the extension's services |
| `GetStoredName` | The name a package is stored under. Lowercased by default |
| `GetDownloadUrl`, `DownloadLabel` | The download button |
| `StoresFiles` | Whether a version is several files rather than one archive |
| `PackageUrlType`, `OsvEcosystem` | The [purl](https://github.com/package-url/purl-spec) type and the [OSV](https://osv.dev) ecosystem, if the format has them. With an OSV ecosystem, versions are scanned for vulnerabilities |
| `ConnectView` | A Razor partial view for the Connect page. Without one, the page shows the client URL |
| `MirrorExample`, `MirrorHelp`, `UpstreamIndexName`, `OverwriteHelp` | Text of the feed's settings page |

### Services and routes

The archive reader, the package service and the version rules are the extension's own code. It stores packages through PaGetto's services, which it gets by dependency injection:

| Service | Purpose |
|---|---|
| `IArtifactDatabase` | The versions, tags and files of a feed's packages |
| `IArtifactStorageService` | Their content |
| `ArtifactPublisher` | Adds, deletes and removes a version with its content |
| `ArtifactFileContent` | Reads an upload into a temporary file with its checksums and a size limit |
| `IFeedSettingsResolver` | The feed's settings: `CanOverwrite`, `GetMaxPackageSizeBytes` and more |
| `IFeedContext` | The feed of the request, `CurrentFeed` |
| `FeedChangeAuthorizer` | Whether the caller may push to or delete from the feed |
| `WebAuditLog` | Writes the audit log and sends the feed's webhook |

The clients' protocol is served by controllers with attribute routes, relative to the feed's URL:

```csharp
[FeedType(TemplateFeedType.TypeValue)]
[Authorize(AuthenticationSchemes = AuthenticationConstants.NugetBasicAuthenticationScheme, Policy = AuthenticationConstants.NugetUserPolicy)]
public class TemplateController : Controller
{
    [HttpGet("templates/{name}/{version}.zip")]
    public async Task<IActionResult> Download(string name, string version, CancellationToken cancellationToken)
```

- **`[Authorize]` as above is required on every controller.** Without it, anyone can read private feeds. It checks reading only: an action that changes the feed calls `FeedChangeAuthorizer.CheckAsync` first.
- `[FeedType]` makes the routes answer 404 on feeds of other types.
- Start the routes with a folder of their own, such as `templates/`, so they don't collide with PaGetto's.
- A request without credentials gets a 401 with `Basic realm="PaGetto"`. The username is `__token__` or the user's, and the password a personal access token.

### What the web UI shows

The package list, the package page, the settings page and the statistics are PaGetto's, filled from the feed type class. An extension only brings a view of its own for the Connect page. The package page has no **Files** tab for a type that stores files.

## Contract versions

The contract is `FeedTypeExtension` and the types it uses, `[FeedType]`, and the services listed above. `CurrentContractVersion` is compiled into the extension, and PaGetto refuses an extension whose version it doesn't support, instead of failing later.

| Contract version | PaGetto versions |
|---|---|
| 1 | From the first release with extensions |

PaGetto's other public types can change in any release. An extension that uses them may have to be rebuilt.
