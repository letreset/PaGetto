using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Constraints;
using PaGetto.Core.Vsix;

namespace PaGetto.Web;

[SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Would be a breaking change since it's part of the public API")]
public class PaGettoEndpointBuilder
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapRazorPages();
        endpoints.MapControllers();

        MapServiceIndexRoutes(endpoints);
        MapPackagePublishRoutes(endpoints);
        MapSymbolRoutes(endpoints);
        MapSearchRoutes(endpoints);
        MapPackageMetadataRoutes(endpoints);
        MapPackageContentRoutes(endpoints);
        MapPubRoutes(endpoints);
        MapNpmRoutes(endpoints);
        MapMavenRoutes(endpoints);
        MapPyPIRoutes(endpoints);
        MapCargoRoutes(endpoints);
        MapGoRoutes(endpoints);
        MapRubyGemsRoutes(endpoints);
        MapHexRoutes(endpoints);
        MapComposerRoutes(endpoints);
        MapCocoaPodsRoutes(endpoints);
        MapSwiftRoutes(endpoints);
        MapCranRoutes(endpoints);
        MapIvyRoutes(endpoints);
        MapVsixRoutes(endpoints);
        MapVsCodeRoutes(endpoints);
        MapOciRoutes(endpoints);
        MapGenericRoutes(endpoints);
        MapConanRoutes(endpoints);
        MapTerraformRoutes(endpoints);
        MapCondaRoutes(endpoints);
        MapPromotionRoutes(endpoints);
        MapSbomRoutes(endpoints);
        MapReplicationRoutes(endpoints);
    }

    public void MapPromotionRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.PromoteRouteName,
            pattern: "api/v1/promote",
            defaults: new { controller = "Promotion", action = "Promote" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });
    }

    public void MapSbomRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.SbomRouteName,
            pattern: "api/v1/sbom/{id}/{version}",
            defaults: new { controller = "Sbom", action = "CycloneDx" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET") });
    }

    public void MapReplicationRoutes(IEndpointRouteBuilder endpoints)
    {
        Map("inventory", "Inventory", "GET");
        Map("versions", "GetVersion", "GET");
        Map("versions", "PutVersion", "POST");
        Map("versions", "DeleteVersion", "DELETE");
        Map("listing", "SetListing", "PUT");
        Map("tags", "SetTag", "PUT");
        Map("tags", "RemoveTag", "DELETE");
        Map("blobs", "GetBlob", "GET", "HEAD");
        Map("blobs", "PutBlob", "PUT");
        Map("notify", "Notify", "POST");

        void Map(string path, string action, params string[] methods)
        {
            endpoints.MapControllerRoute(
                name: $"{Routes.ReplicationRouteName}-{action}",
                pattern: $"api/v1/replication/{path}",
                defaults: new { controller = "Replication", action },
                constraints: new { httpMethod = new HttpMethodRouteConstraint(methods) });
        }
    }

    public void MapServiceIndexRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.IndexRouteName,
            pattern: "v3/index.json",
            defaults: new { controller = "ServiceIndex", action = "Get" });
    }

    public void MapPackagePublishRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.UploadPackageRouteName,
            pattern: "api/v2/package",
            defaults: new { controller = "PackagePublish", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: Routes.DeleteRouteName,
            pattern: "api/v2/package/{id}/{version}",
            defaults: new { controller = "PackagePublish", action = "Delete" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("DELETE") });

        endpoints.MapControllerRoute(
            name: Routes.RelistRouteName,
            pattern: "api/v2/package/{id}/{version}",
            defaults: new { controller = "PackagePublish", action = "Relist" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });
    }

    public void MapSymbolRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.UploadSymbolRouteName,
            pattern: "api/v2/symbol",
            defaults: new { controller = "Symbol", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: Routes.SymbolDownloadRouteName,
            pattern: "api/download/symbols/{file}/{key}/{file2}",
            defaults: new { controller = "Symbol", action = "Get" });

        endpoints.MapControllerRoute(
            name: Routes.PrefixedSymbolDownloadRouteName,
            pattern: "api/download/symbols/{prefix}/{file}/{key}/{file2}",
            defaults: new { controller = "Symbol", action = "Get" });
    }

    public void MapSearchRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.SearchRouteName,
            pattern: "v3/search",
            defaults: new { controller = "Search", action = "Search" });

        endpoints.MapControllerRoute(
            name: Routes.AutocompleteRouteName,
            pattern: "v3/autocomplete",
            defaults: new { controller = "Search", action = "Autocomplete" });

        // This is an unofficial API to find packages that depend on a given package.
        endpoints.MapControllerRoute(
            name: Routes.DependentsRouteName,
            pattern: "v3/dependents",
            defaults: new { controller = "Search", action = "Dependents" });
    }

    public void MapPackageMetadataRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
           name: Routes.RegistrationIndexRouteName,
           pattern: "v3/registration/{id}/index.json",
           defaults: new { controller = "PackageMetadata", action = "RegistrationIndex" });

        endpoints.MapControllerRoute(
            name: Routes.RegistrationPageRouteName,
            pattern: "v3/registration/{id}/page/{lower}/{upper}.json",
            defaults: new { controller = "PackageMetadata", action = "RegistrationPage" });

        endpoints.MapControllerRoute(
            name: Routes.RegistrationLeafRouteName,
            pattern: "v3/registration/{id}/{version}.json",
            defaults: new { controller = "PackageMetadata", action = "RegistrationLeaf" });
    }

    /// <summary>
    /// The pub API of Dart feeds.
    /// See: https://github.com/dart-lang/pub/blob/master/doc/repository-spec-v2.md
    /// </summary>
    public void MapPubRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: Routes.PubNewVersionRouteName,
            pattern: "api/packages/versions/new",
            defaults: new { controller = "PubPackage", action = "NewVersion" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: Routes.PubUploadRouteName,
            pattern: "api/packages/versions/newUpload",
            defaults: new { controller = "PubPackage", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });

        endpoints.MapControllerRoute(
            name: Routes.PubFinishUploadRouteName,
            pattern: "api/packages/versions/newUploadFinish",
            defaults: new { controller = "PubPackage", action = "FinishUpload" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: Routes.PubPackageRouteName,
            pattern: "api/packages/{name}",
            defaults: new { controller = "PubPackage", action = "GetPackage" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: Routes.PubPackageVersionRouteName,
            pattern: "api/packages/{name}/versions/{version}",
            defaults: new { controller = "PubPackage", action = "GetPackageVersion" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: Routes.PubArchiveRouteName,
            pattern: "packages/{name}/versions/{version}.tar.gz",
            defaults: new { controller = "PubPackage", action = "DownloadArchive" },
            constraints: get);
    }

    /// <summary>
    /// The npm registry API of npm feeds. The registry is at <c>npm/</c> under the feed, so that
    /// package names can't collide with the pages of the web UI (there are npm packages called
    /// "connect" and "statistics").
    /// See: https://github.com/npm/registry/blob/main/docs/REGISTRY-API.md
    /// </summary>
    public void MapNpmRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };
        var put = new { httpMethod = new HttpMethodRouteConstraint("PUT") };
        var delete = new { httpMethod = new HttpMethodRouteConstraint("DELETE") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/ping",
            defaults: new { controller = "NpmPackage", action = "Ping" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/whoami",
            defaults: new { controller = "NpmPackage", action = "WhoAmI" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/v1/search",
            defaults: new { controller = "NpmPackage", action = "Search" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/npm/v1/security/advisories/bulk",
            defaults: new { controller = "NpmPackage", action = "Audit" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });

        // A scoped name is sent as one segment here: @scope%2fname.
        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/package/{name}/dist-tags",
            defaults: new { controller = "NpmPackage", action = "GetDistTags" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/package/{name}/dist-tags/{tag}",
            defaults: new { controller = "NpmPackage", action = "SetDistTag" },
            constraints: put);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/-/package/{name}/dist-tags/{tag}",
            defaults: new { controller = "NpmPackage", action = "RemoveDistTag" },
            constraints: delete);

        // Clients send a scoped name as @scope%2fname, which matches {name}; @scope/name matches
        // the scoped routes. Tarball URLs are in the scoped form, like the npm registry's.
        foreach (var prefix in new[] { "npm/{name}", "npm/@{scope}/{name}" })
        {
            endpoints.MapControllerRoute(
                name: null,
                pattern: prefix,
                defaults: new { controller = "NpmPackage", action = "GetPackage" },
                constraints: get);

            endpoints.MapControllerRoute(
                name: null,
                pattern: prefix + "/-/{fileName}",
                defaults: new { controller = "NpmPackage", action = "DownloadTarball" },
                constraints: get);

            // npm publish and npm deprecate send the package document to the first; npm unpublish
            // of one version sends it to the second.
            endpoints.MapControllerRoute(
                name: null,
                pattern: prefix,
                defaults: new { controller = "NpmPackage", action = "PutPackage" },
                constraints: put);

            endpoints.MapControllerRoute(
                name: null,
                pattern: prefix + "/-rev/{rev}",
                defaults: new { controller = "NpmPackage", action = "PutPackage" },
                constraints: put);

            // npm unpublish of a whole package.
            endpoints.MapControllerRoute(
                name: null,
                pattern: prefix + "/-rev/{rev}",
                defaults: new { controller = "NpmPackage", action = "UnpublishPackage" },
                constraints: delete);
        }

        // The last step of npm unpublish of one version deletes the tarball. The client builds the
        // URL from the tarball URL's path, which repeats the feed's path below a registry that is
        // not at the root of its host, so any path is accepted.
        endpoints.MapControllerRoute(
            name: null,
            pattern: "npm/{**path}",
            defaults: new { controller = "NpmPackage", action = "DeleteTarball" },
            constraints: delete);
    }

    /// <summary>
    /// The Maven repository of Maven feeds. The repository layout is nothing but paths, so it is at
    /// <c>maven2/</c> under the feed, clear of the pages of the web UI.
    /// See: https://maven.apache.org/repositories/layout.html
    /// </summary>
    public void MapMavenRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: null,
            pattern: "maven2/{**path}",
            defaults: new { controller = "MavenRepository", action = "Get" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "maven2/{**path}",
            defaults: new { controller = "MavenRepository", action = "Put" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The package index of PyPI feeds: the simple repository API, the files it links to and the
    /// legacy upload API. It is at <c>pypi/</c> under the feed, clear of the pages of the web UI.
    /// See: https://packaging.python.org/en/latest/specifications/simple-repository-api/
    /// </summary>
    public void MapPyPIRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "pypi/simple",
            defaults: new { controller = "PyPIPackage", action = "Index" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "pypi/simple/{name}",
            defaults: new { controller = "PyPIPackage", action = "Project" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "pypi/files/{name}/{version}/{fileName}",
            defaults: new { controller = "PyPIPackage", action = "Download" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "pypi/legacy",
            defaults: new { controller = "PyPIPackage", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });
    }

    /// <summary>
    /// The registry of Cargo feeds: the sparse index and the registry web API, which also serves
    /// the crates. It is at <c>cargo/</c> under the feed, clear of the pages of the web UI.
    /// See: https://doc.rust-lang.org/cargo/reference/registries.html
    /// </summary>
    public void MapCargoRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/index/config.json",
            defaults: new { controller = "CargoRegistry", action = "Config" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/index/{**path}",
            defaults: new { controller = "CargoRegistry", action = "Index" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/api/v1/crates",
            defaults: new { controller = "CargoRegistry", action = "Search" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/api/v1/crates/new",
            defaults: new { controller = "CargoRegistry", action = "Publish" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/api/v1/crates/{name}/{version}/download",
            defaults: new { controller = "CargoRegistry", action = "Download" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/api/v1/crates/{name}/{version}/yank",
            defaults: new { controller = "CargoRegistry", action = "Yank" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("DELETE") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cargo/api/v1/crates/{name}/{version}/unyank",
            defaults: new { controller = "CargoRegistry", action = "Unyank" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The module proxy of Go feeds (the GOPROXY protocol) and its upload of module zips. Module
    /// paths have slashes, so it is at <c>go/</c> under the feed, clear of the pages of the web UI.
    /// See: https://go.dev/ref/mod#goproxy-protocol
    /// </summary>
    public void MapGoRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: null,
            pattern: "go/{**path}",
            defaults: new { controller = "GoProxy", action = "Get" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "go/{**path}",
            defaults: new { controller = "GoProxy", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The gem server of RubyGems feeds: the compact index, the gem files, the gemspecs of
    /// <c>gem install</c> and the push API. It is at <c>rubygems/</c> under the feed, clear of the
    /// pages of the web UI, and clients use it as their gem source.
    /// See: https://guides.rubygems.org/rubygems-org-compact-index-api/
    /// </summary>
    public void MapRubyGemsRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/versions",
            defaults: new { controller = "RubyGems", action = "Versions" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/info/{name}",
            defaults: new { controller = "RubyGems", action = "Info" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/names",
            defaults: new { controller = "RubyGems", action = "Names" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/gems/{fileName}",
            defaults: new { controller = "RubyGems", action = "Download" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/quick/Marshal.4.8/{fileName}",
            defaults: new { controller = "RubyGems", action = "QuickSpec" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/api/v1/gems",
            defaults: new { controller = "RubyGems", action = "Push" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "rubygems/api/v1/gems/yank",
            defaults: new { controller = "RubyGems", action = "Yank" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("DELETE") });
    }

    /// <summary>
    /// The Hex repository of Hex feeds and the parts of the Hex HTTP API that publish and retire
    /// packages. The repository is at <c>hex/</c> under the feed, clear of the pages of the web UI,
    /// and the API at <c>hex/api/</c>.
    /// See: https://github.com/hexpm/specifications/blob/main/endpoints.md
    /// </summary>
    public void MapHexRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") };
        var post = new { httpMethod = new HttpMethodRouteConstraint("POST") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/names",
            defaults: new { controller = "HexRepository", action = "Names" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/versions",
            defaults: new { controller = "HexRepository", action = "Versions" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/packages/{name}",
            defaults: new { controller = "HexRepository", action = "Package" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/tarballs/{fileName}",
            defaults: new { controller = "HexRepository", action = "Tarball" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/public_key",
            defaults: new { controller = "HexRepository", action = "PublicKey" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/packages/{name}/releases",
            defaults: new { controller = "HexRepository", action = "Publish" },
            constraints: post);

        // Hex clients before hex_core 0.10 publish here.
        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/publish",
            defaults: new { controller = "HexRepository", action = "Publish" },
            constraints: post);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/packages/{name}/releases/{version}/retire",
            defaults: new { controller = "HexRepository", action = "Retire" },
            constraints: post);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/packages/{name}/releases/{version}/retire",
            defaults: new { controller = "HexRepository", action = "Unretire" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("DELETE") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/packages/{name}",
            defaults: new { controller = "HexRepository", action = "PackageInfo" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/repos/{repository}/packages/{name}",
            defaults: new { controller = "HexRepository", action = "OtherRepositoryPackage" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "hex/api/users/me",
            defaults: new { controller = "HexRepository", action = "Me" },
            constraints: get);
    }

    /// <summary>
    /// The Composer repository of Composer feeds (the Composer v2 repository format) and its upload
    /// of package zips. Package names have a slash, so it is at <c>composer/</c> under the feed,
    /// clear of the pages of the web UI.
    /// See: https://getcomposer.org/doc/05-repositories.md#composer
    /// </summary>
    public void MapComposerRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "composer/packages.json",
            defaults: new { controller = "ComposerRepository", action = "Root" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "composer/p2/{vendor}/{file}",
            defaults: new { controller = "ComposerRepository", action = "Metadata" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "composer/dists/{vendor}/{package}/{version}/{file}",
            defaults: new { controller = "ComposerRepository", action = "Dist" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "composer/packages/upload/{vendor}/{package}/{version}",
            defaults: new { controller = "ComposerRepository", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The spec repository of CocoaPods feeds (a CocoaPods spec repository in the CDN format), the
    /// source archives published with podspecs, and the publish endpoint. It is at <c>cocoapods/</c>
    /// under the feed, clear of the pages of the web UI.
    /// See: https://github.com/CocoaPods/Core/blob/master/lib/cocoapods-core/cdn_source.rb
    /// </summary>
    public void MapCocoaPodsRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cocoapods/{file}",
            defaults: new { controller = "CocoaPodsSpecs", action = "RepositoryFile" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cocoapods/Specs/{a}/{b}/{c}/{name}/{version}/{file}",
            defaults: new { controller = "CocoaPodsSpecs", action = "Podspec" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cocoapods/sources/{name}/{version}/{file}",
            defaults: new { controller = "CocoaPodsSpecs", action = "Source" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cocoapods/api/v1/pods",
            defaults: new { controller = "CocoaPodsSpecs", action = "Publish" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });
    }

    /// <summary>
    /// The Swift package registry API of Swift feeds. It is at <c>swift/</c> under the feed, clear of
    /// the pages of the web UI, which <c>/{scope}/{name}</c> would collide with.
    /// See: https://github.com/swiftlang/swift-package-manager/blob/main/Documentation/PackageRegistry/Registry.md
    /// </summary>
    public void MapSwiftRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "swift/identifiers",
            defaults: new { controller = "SwiftRegistry", action = "Identifiers" },
            constraints: get);

        // swift package-registry login posts to the path of the URL it is given, so it works with
        // the registry URL as well as with its login URL.
        foreach (var pattern in new[] { "swift", "swift/login" })
        {
            endpoints.MapControllerRoute(
                name: null,
                pattern: pattern,
                defaults: new { controller = "SwiftRegistry", action = "Login" },
                constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });
        }

        endpoints.MapControllerRoute(
            name: null,
            pattern: "swift/{scope}/{name}",
            defaults: new { controller = "SwiftRegistry", action = "ListReleases" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "swift/{scope}/{name}/{version}",
            defaults: new { controller = "SwiftRegistry", action = "Release" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "swift/{scope}/{name}/{version}",
            defaults: new { controller = "SwiftRegistry", action = "Publish" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "swift/{scope}/{name}/{version}/Package.swift",
            defaults: new { controller = "SwiftRegistry", action = "Manifest" },
            constraints: get);
    }

    /// <summary>
    /// The Terraform and OpenTofu services of Terraform feeds, at <c>terraform/</c> under the feed,
    /// and the service discovery document, at the host's root and under each feed.
    /// </summary>
    public void MapTerraformRoutes(IEndpointRouteBuilder endpoints)
    {
        const string controller = "TerraformRegistry";
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") };
        const string modules = "terraform/modules/v1/{namespace}/{name}/{system}";
        const string providers = "terraform/providers/v1/{namespace}/{type}";

        endpoints.MapControllerRoute(
            name: null,
            pattern: ".well-known/terraform.json",
            defaults: new { controller = "TerraformDiscovery", action = "Discovery" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: modules + "/versions",
            defaults: new { controller, action = "ModuleVersions" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: modules + "/{version}/download",
            defaults: new { controller, action = "ModuleDownload" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: modules + "/{version}",
            defaults: new { controller, action = "PublishModule" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: providers + "/versions",
            defaults: new { controller, action = "ProviderVersions" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: providers + "/{version}/download/{os}/{arch}",
            defaults: new { controller, action = "ProviderDownload" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: providers + "/{version}",
            defaults: new { controller, action = "PublishProvider" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "terraform/mirror/v1/{hostname}/{namespace}/{type}/{file}",
            defaults: new { controller, action = "Mirror" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "terraform/files/{token}/{fileName}",
            defaults: new { controller, action = "DownloadFile" },
            constraints: get);
    }

    /// <summary>
    /// The OCI distribution API at <c>/v2/</c> on the host. The feed is the first segment of a
    /// repository name, which <c>FeedResolutionMiddleware</c> resolves; repository names have
    /// slashes, so <c>OciRegistryController</c> reads the rest of the path itself.
    /// See: https://github.com/opencontainers/distribution-spec/blob/main/spec.md
    /// </summary>
    public void MapOciRoutes(IEndpointRouteBuilder endpoints)
    {
        var read = new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "v2",
            defaults: new { controller = "OciRoot", action = "Ping" },
            constraints: read);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "v2/token",
            defaults: new { controller = "OciRoot", action = "Token" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "v2/_catalog",
            defaults: new { controller = "OciRoot", action = "Catalog" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET") });

        foreach (var (method, action) in new[] { ("GET", "Get"), ("HEAD", "Get"), ("PUT", "Put"), ("POST", "Post"), ("PATCH", "Patch"), ("DELETE", "Delete") })
        {
            endpoints.MapControllerRoute(
                name: null,
                pattern: "v2/{**path}",
                defaults: new { controller = "OciRegistry", action },
                constraints: new { httpMethod = new HttpMethodRouteConstraint(method) });
        }
    }

    public void MapPackageContentRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: Routes.PackageVersionsRouteName,
            pattern: "v3/package/{id}/index.json",
            defaults: new { controller = "PackageContent", action = "GetPackageVersions" });

        endpoints.MapControllerRoute(
            name: Routes.PackageDownloadRouteName,
            pattern: "v3/package/{id}/{version}/{idVersion}.nupkg",
            defaults: new { controller = "PackageContent", action = "DownloadPackage" });

        endpoints.MapControllerRoute(
            name: Routes.PackageDownloadManifestRouteName,
            pattern: "v3/package/{id}/{version}/{id2}.nuspec",
            defaults: new { controller = "PackageContent", action = "DownloadNuspec" });

        endpoints.MapControllerRoute(
            name: Routes.PackageDownloadReadmeRouteName,
            pattern: "v3/package/{id}/{version}/readme",
            defaults: new { controller = "PackageContent", action = "DownloadReadme" });

        endpoints.MapControllerRoute(
            name: Routes.PackageDownloadIconRouteName,
            pattern: "v3/package/{id}/{version}/icon",
            defaults: new { controller = "PackageContent", action = "DownloadIcon" });
    }

    /// <summary>
    /// The CRAN repository of CRAN feeds (the repository layout of R source packages) and its upload
    /// of source packages. It is at <c>cran/</c> under the feed, clear of the pages of the web UI;
    /// clients pass <c>https://server/feeds/{slug}/cran</c> to <c>install.packages</c> as <c>repos</c>.
    /// See: https://cran.r-project.org/doc/manuals/r-release/R-admin.html#Setting-up-a-package-repository
    /// </summary>
    public void MapCranRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cran/src/contrib/{file}",
            defaults: new { controller = "CranRepository", action = "SourceFile" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cran/src/contrib/Archive/{name}",
            defaults: new { controller = "CranRepository", action = "ArchiveListing" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cran/src/contrib/Archive/{name}/{file}",
            defaults: new { controller = "CranRepository", action = "ArchiveFile" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cran/bin/{**path}",
            defaults: new { controller = "CranRepository", action = "BinaryFile" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "cran/src/contrib/{file}",
            defaults: new { controller = "CranRepository", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The conda channel of conda feeds: the index of each subdir and the package files, and an
    /// upload of package files to their path. It is at <c>conda/</c> under the feed, clear of the
    /// pages of the web UI; clients add <c>https://server/feeds/{slug}/conda</c> as a channel.
    /// See: https://docs.conda.io/projects/conda-build/en/stable/concepts/generating-index.html
    /// </summary>
    public void MapCondaRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: null,
            pattern: "conda/{subdir}/{file}",
            defaults: new { controller = "CondaChannel", action = "ChannelFile" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "conda/{subdir}/{file}",
            defaults: new { controller = "CondaChannel", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The Ivy repository of Ivy feeds, in the Ivy layout of sbt. It is nothing but paths, so it is at
    /// <c>ivy/</c> under the feed, clear of the pages of the web UI.
    /// See: https://www.scala-sbt.org/1.x/docs/Resolvers.html#Custom+Layout
    /// </summary>
    public void MapIvyRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: null,
            pattern: "ivy/{**path}",
            defaults: new { controller = "IvyRepository", action = "Get" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "ivy/{**path}",
            defaults: new { controller = "IvyRepository", action = "Put" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });
    }

    /// <summary>
    /// The files of generic feeds, at <c>files/</c> under the feed: a file of any kind at a path, its
    /// checksums, and the directory listing of a folder (a path that ends with a slash).
    /// </summary>
    public void MapGenericRoutes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapControllerRoute(
            name: null,
            pattern: "files/{**path}",
            defaults: new { controller = "GenericRepository", action = "Get" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "files/{**path}",
            defaults: new { controller = "GenericRepository", action = "Put" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "files/{**path}",
            defaults: new { controller = "GenericRepository", action = "Delete" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("DELETE") });
    }

    /// <summary>
    /// The Conan 2 remote of Conan feeds, at <c>conan/</c> under the feed: the ping and sign-in of
    /// the REST API v1 that Conan 2 still uses, and the REST API v2 of recipes and binaries.
    /// See: https://github.com/conan-io/conan/blob/develop2/conans/client/rest/rest_client_v2.py
    /// </summary>
    public void MapConanRoutes(IEndpointRouteBuilder endpoints)
    {
        const string controller = "Conan";
        const string recipe = "conan/v2/conans/{name}/{version}/{user}/{channel}";
        const string recipeRevision = recipe + "/revisions/{recipeRevision}";
        const string package = recipeRevision + "/packages/{packageId}";
        const string packageRevision = package + "/revisions/{packageRevision}";

        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };
        var download = new { httpMethod = new HttpMethodRouteConstraint("GET", "HEAD") };
        var put = new { httpMethod = new HttpMethodRouteConstraint("PUT") };
        var delete = new { httpMethod = new HttpMethodRouteConstraint("DELETE") };

        void Map(string pattern, string action, object constraints, object defaults = null)
        {
            endpoints.MapControllerRoute(
                name: null,
                pattern: pattern,
                defaults: defaults ?? new { controller, action },
                constraints: constraints);
        }

        Map("conan/v1/ping", "Ping", get);
        Map("conan/{apiVersion:regex(^v[12]$)}/users/authenticate", "Authenticate", get);
        Map("conan/{apiVersion:regex(^v[12]$)}/users/check_credentials", "CheckCredentials", get);
        Map("conan/v2/conans/search", "Search", get);

        Map(recipe + "/latest", "RecipeLatest", get);
        Map(recipe + "/revisions", "RecipeRevisions", get);
        Map(recipe + "/search", "SearchPackages", get);
        Map(recipeRevision + "/search", "SearchPackages", get);
        Map(recipeRevision + "/files", "Files", get);
        Map(recipeRevision + "/files/{**path}", "Download", download);
        Map(recipeRevision + "/files/{**path}", "Upload", put);

        Map(package + "/latest", "PackageLatest", get);
        Map(package + "/revisions", "PackageRevisions", get);
        Map(packageRevision + "/files", "Files", get);
        Map(packageRevision + "/files/{**path}", "Download", download);
        Map(packageRevision + "/files/{**path}", "Upload", put);

        Map(recipe, "Delete", delete);
        Map(recipeRevision, "Delete", delete);
        Map(recipeRevision + "/packages", "Delete", delete, new { controller, action = "Delete", packages = true });
        Map(package, "Delete", delete);
        Map(packageRevision, "Delete", delete);
    }

    /// <summary>
    /// The gallery of VSIX feeds (the Atom feed of a private gallery of Visual Studio extensions, the
    /// files and images it links to) and its upload of VSIX files. It is at <c>vsix/</c> under the
    /// feed, clear of the pages of the web UI; Visual Studio adds
    /// <c>https://server/feeds/{slug}/vsix/atom.xml</c> as an extension gallery.
    /// See: https://learn.microsoft.com/visualstudio/extensibility/private-galleries
    /// </summary>
    public void MapVsixRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vsix/atom.xml",
            defaults: new { controller = "VsixGallery", action = "AtomFeed" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vsix/extensions/{id}/{version}/icon",
            defaults: new { controller = "VsixGallery", action = "Image", kind = VsixImageKind.Icon },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vsix/extensions/{id}/{version}/preview",
            defaults: new { controller = "VsixGallery", action = "Image", kind = VsixImageKind.PreviewImage },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vsix/extensions/{id}/{version}/{file}",
            defaults: new { controller = "VsixGallery", action = "Download" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vsix/upload",
            defaults: new { controller = "VsixGallery", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT", "POST") });
    }

    /// <summary>
    /// The gallery of VS Code feeds (the gallery API that VS Code and the editors built on it query:
    /// queries, the latest versions of an extension, the files of a version, the extension's page) and
    /// its upload of VSIX files. It is at <c>vscode/</c> under the feed, clear of the pages of the web
    /// UI; <c>product.json</c> points <c>extensionsGallery.serviceUrl</c> at
    /// <c>https://server/feeds/{slug}/vscode/gallery</c>.
    /// </summary>
    public void MapVsCodeRoutes(IEndpointRouteBuilder endpoints)
    {
        var get = new { httpMethod = new HttpMethodRouteConstraint("GET") };

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vscode/gallery/extensionquery",
            defaults: new { controller = "VsCodeGallery", action = "Query" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("POST") });

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vscode/gallery/vscode/{publisher}/{name}/latest",
            defaults: new { controller = "VsCodeGallery", action = "Latest" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vscode/asset/{publisher}/{name}/{version}/{assetType}",
            defaults: new { controller = "VsCodeGallery", action = "Asset" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vscode/item",
            defaults: new { controller = "VsCodeGallery", action = "Item" },
            constraints: get);

        endpoints.MapControllerRoute(
            name: null,
            pattern: "vscode/upload",
            defaults: new { controller = "VsCodeGallery", action = "Upload" },
            constraints: new { httpMethod = new HttpMethodRouteConstraint("PUT", "POST") });
    }
}
