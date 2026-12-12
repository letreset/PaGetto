namespace PaGetto.Core.Entities;

/// <summary>
/// The package ecosystem a feed serves. A feed speaks exactly one protocol, which is fixed when the
/// feed is created. The numeric values are stored in the database, so they must not change.
/// </summary>
public enum FeedType
{
    /// <summary>
    /// NuGet packages, stored in the <see cref="Package"/> tables.
    /// </summary>
    NuGet = 0,

    /// <summary>
    /// Dart and Flutter packages (the pub protocol), stored in the <see cref="Artifact"/> tables.
    /// </summary>
    Pub = 1,

    /// <summary>
    /// JavaScript and TypeScript packages (the npm registry protocol), stored in the <see cref="Artifact"/> tables.
    /// </summary>
    Npm = 2,

    /// <summary>
    /// Java, Kotlin and Scala libraries (the Maven repository layout), stored in the <see cref="Artifact"/>
    /// tables with the files of each version in <see cref="ArtifactFile"/>.
    /// </summary>
    Maven = 3,

    /// <summary>
    /// Python packages (the simple repository API and the legacy upload API of PyPI), stored in the
    /// <see cref="Artifact"/> tables with the wheels and sdists of each version in <see cref="ArtifactFile"/>.
    /// </summary>
    PyPI = 4,

    /// <summary>
    /// Rust crates (Cargo's sparse registry protocol and the registry web API), stored in the
    /// <see cref="Artifact"/> tables.
    /// </summary>
    Cargo = 5,

    /// <summary>
    /// Go modules (the GOPROXY protocol, with an upload endpoint of this server), stored in the
    /// <see cref="Artifact"/> tables.
    /// </summary>
    Go = 6,

    /// <summary>
    /// Ruby gems (the compact index of RubyGems.org and its push API), stored in the
    /// <see cref="Artifact"/> tables with the gem file of each platform of a version in <see cref="ArtifactFile"/>.
    /// </summary>
    RubyGems = 7,

    /// <summary>
    /// Elixir and Erlang packages (the Hex repository format and HTTP API), stored in the
    /// <see cref="Artifact"/> tables.
    /// </summary>
    Hex = 8,

    /// <summary>
    /// PHP packages (the Composer v2 repository format, with an upload endpoint of this server), stored
    /// in the <see cref="Artifact"/> tables.
    /// </summary>
    Composer = 9,

    /// <summary>
    /// Swift and Objective-C pods (a CocoaPods spec repository in the CDN format, with a publish endpoint
    /// of this server), stored in the <see cref="Artifact"/> tables.
    /// </summary>
    CocoaPods = 10,

    /// <summary>
    /// Swift packages (the Swift package registry API of Swift Package Manager), stored in the
    /// <see cref="Artifact"/> tables.
    /// </summary>
    Swift = 11,

    /// <summary>
    /// R packages (a CRAN-like repository of source packages, with an upload endpoint of this server),
    /// stored in the <see cref="Artifact"/> tables.
    /// </summary>
    Cran = 12,

    /// <summary>
    /// Java and Scala libraries and sbt plugins in the Ivy repository layout that sbt publishes with
    /// <c>Resolver.ivyStylePatterns</c>, stored in the <see cref="Artifact"/> tables.
    /// </summary>
    Ivy = 13,

    /// <summary>
    /// Visual Studio extensions (VSIX files), served as the Atom feed of a private gallery that
    /// Visual Studio reads, with an upload endpoint of this server, stored in the <see cref="Artifact"/> tables.
    /// </summary>
    Vsix = 14,

    /// <summary>
    /// VS Code extensions (VSIX files), served through the gallery API that VS Code and the editors
    /// built on it query, with an upload endpoint of this server, stored in the <see cref="Artifact"/>
    /// tables with the VSIX file of each platform of a version in <see cref="ArtifactFile"/>.
    /// </summary>
    VsCode = 15,

    /// <summary>
    /// Container images, OCI Helm charts and other OCI artifacts (the OCI Distribution Specification
    /// at <c>/v2/{feed}/</c>), with the manifests in the <see cref="Artifact"/> tables (a repository is a
    /// package, a manifest a version named by its digest, a tag an <see cref="ArtifactTag"/>) and the
    /// layers and configs in the feed's content-addressed blob store.
    /// </summary>
    Oci = 16,

    /// <summary>
    /// Files of any kind (installers, build outputs, archives, tool binaries) stored at a path, with
    /// checksums and directory listings, stored in the <see cref="Artifact"/> tables: each file is a
    /// package named by its path, with one version whose <see cref="ArtifactFile"/> is the file.
    /// </summary>
    Generic = 17,

    /// <summary>
    /// C and C++ packages of Conan 2 (the REST API v2 of a Conan remote), stored in the
    /// <see cref="Artifact"/> tables: a recipe version is a package version, and the files of its
    /// recipe revisions and binaries are its <see cref="ArtifactFile"/> rows.
    /// </summary>
    Conan = 18,

    /// <summary>
    /// Terraform and OpenTofu modules and providers (the module and provider registry protocols and
    /// the provider network mirror protocol), stored in the <see cref="Artifact"/> tables: a module
    /// (<c>namespace/name/system</c>) or a provider (<c>namespace/type</c>) is a package, and the
    /// archive of a module version, or the platform packages, checksums and signature of a provider
    /// version, are its <see cref="ArtifactFile"/> rows.
    /// </summary>
    Terraform = 19,

    /// <summary>
    /// Conda packages (a conda channel: the <c>repodata.json</c> index of each subdir and the
    /// <c>.conda</c> and <c>.tar.bz2</c> package files), stored in the <see cref="Artifact"/> tables:
    /// a package version is a version, and its package files (one per build and subdir) are its
    /// <see cref="ArtifactFile"/> rows.
    /// </summary>
    Conda = 20,
}
