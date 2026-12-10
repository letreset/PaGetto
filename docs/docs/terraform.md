# Terraform feeds for modules and providers

A feed of the type **Terraform** is a private registry for [Terraform](https://developer.hashicorp.com/terraform) and [OpenTofu](https://opentofu.org): it speaks the module registry protocol, the provider registry protocol and the provider network mirror protocol, so `terraform init` and `tofu init` install modules and providers from it, and it can mirror the public registries for networks without internet access.

A feed serves one kind of package. Its type is chosen when the feed is created and can't be changed afterwards.

## Create a Terraform feed

On **Admin > Feeds**, press **New feed** and choose the type **Terraform** (see [Managing feeds](feeds.md#managing-feeds)). Its services are below `/terraform`, clear of the pages of the web UI:

```
https://your-server/feeds/infra/terraform/modules/v1/
https://your-server/feeds/infra/terraform/providers/v1/
https://your-server/feeds/infra/terraform/mirror/v1/
```

The feed's **Connect** page shows the configuration below filled in.

## The registry host

Terraform finds a registry through the host name in a module or provider address, such as `your-server/acme/network/aws`, by reading `https://your-server/.well-known/terraform.json`. That document is at the root of the host, so it points at one feed:

- the feed named by the `TerraformRegistryFeed` setting (its slug), or
- when the setting is not set, the only Terraform feed, if there is exactly one.

The document is answered without credentials, as Terraform reads it. Terraform only reads it over HTTPS, so the server needs a TLS certificate the clients trust, usually on a reverse proxy (see [Trusted reverse proxies](configuration.md#trusted-reverse-proxies)).

Every other Terraform feed is reached through a `host` block in the client's CLI configuration, which takes the place of the discovery document:

```hcl
host "your-server" {
  services = {
    "modules.v1"   = "https://your-server/feeds/other/terraform/modules/v1/",
    "providers.v1" = "https://your-server/feeds/other/terraform/providers/v1/",
  }
}
```

A client can only point one host name at one feed this way. To use several feeds at once, give the server more host names (DNS aliases) and add a `host` block for each.

## Credentials

With user accounts (`Local`, `Entra`, `Oidc`, `Saml` or `Hybrid` mode), Terraform and OpenTofu send a personal access token (PAT) from **My Tokens** as a bearer token. Put it in the CLI configuration (`~/.terraformrc`, `~/.tofurc`, or `%APPDATA%\terraform.rc` on Windows):

```hcl
credentials "your-server" {
  token = "YOUR_TOKEN"
}
```

or, in CI, in the environment: `TF_TOKEN_your_server=YOUR_TOKEN` (periods in the host name become `_`, hyphens `__`).

The clients don't send credentials when they download what the registry points at: a module archive, a provider package, its checksums and signature. Those links carry a token instead, which the server issues to a caller that may read the feed and which works for one hour.

## Use modules and providers

```hcl
terraform {
  required_providers {
    example = {
      source  = "your-server/acme/example"
      version = "~> 1.0"
    }
  }
}

module "network" {
  source  = "your-server/acme/network/aws"
  version = "1.0.0"
}
```

Module addresses are `namespace/name/system` and provider addresses `namespace/type`, matched regardless of case. Versions are semantic versions without a leading `v`.

## Upload a module

The protocols have no way to publish, so a module version is uploaded with a `PUT` of its archive: a `.tar.gz` or `.zip` of the files of the module's folder (not of the folder itself), with at least one `.tf`, `.tf.json` or `.tofu` file. A `README.md` at its top is shown on the package page.

```bash
tar -czf module.tar.gz -C ./network .
curl -u USERNAME:YOUR_TOKEN -X PUT --data-binary @module.tar.gz \
  https://your-server/feeds/infra/terraform/modules/v1/acme/network/aws/1.0.0
```

## Upload a provider

Terraform installs a provider only if its packages match a checksums file signed with OpenPGP, so a provider version is uploaded with everything a release of it has, as [GoReleaser](https://goreleaser.com/) builds it with the configuration of the provider scaffolding:

- a package per platform, `terraform-provider-{type}_{version}_{os}_{arch}.zip`,
- the checksums file, `terraform-provider-{type}_{version}_SHA256SUMS`, with a line for each package,
- its detached signature, `terraform-provider-{type}_{version}_SHA256SUMS.sig`,
- optionally the registry manifest, `terraform-provider-{type}_{version}_manifest.json`, which names the plugin protocols (`5.0` when there is none),
- and the ASCII armored public key of the signature, as the form field `signing-key` (or a file ending with `.asc`).

```bash
curl -u USERNAME:YOUR_TOKEN \
  -F "file=@terraform-provider-example_1.0.0_linux_amd64.zip" \
  -F "file=@terraform-provider-example_1.0.0_darwin_arm64.zip" \
  -F "file=@terraform-provider-example_1.0.0_SHA256SUMS" \
  -F "file=@terraform-provider-example_1.0.0_SHA256SUMS.sig" \
  -F "signing-key=<public-key.asc" \
  https://your-server/feeds/infra/terraform/providers/v1/acme/example/1.0.0
```

The server checks each package against the checksums file and reads the key's id; it does not check the signature, which the clients do. PaGetto doesn't sign anything: the key stays with the publisher.

Uploads need the push permission (see [Feed permissions](authentication.md#feed-permissions)). Each file must not be larger than the feed's **Max package size**, and the storage quota and read-only mode apply as on every feed. A version that exists is refused with `409 Conflict` unless the feed's **Package overwrite policy** allows replacing it; a version with a `-`, such as `1.0.0-rc.1`, is a prerelease. In the `Legacy` mode, send the API key in the `X-NuGet-ApiKey` header instead of `-u`.

Each download of a module archive or of a provider package counts as a download of the version.

## Network mirror

The feed is also a [provider network mirror](https://developer.hashicorp.com/terraform/cli/config/config-file#network_mirror): with this CLI configuration, Terraform and OpenTofu install every provider through the feed, whatever its host, and the feed serves the providers uploaded to it and those of its mirrors (see below):

```hcl
provider_installation {
  network_mirror {
    url = "https://your-server/feeds/infra/terraform/mirror/v1/"
  }
}
```

The host name in the mirror's paths (`registry.terraform.io/hashicorp/aws`) is not looked at: the feed has one provider of each `namespace/type`. Like the registry, the network mirror needs HTTPS.

## Mirror the public registries

A Terraform feed can mirror registries that speak the same protocols: `https://registry.terraform.io`, `https://registry.opentofu.org`, or the URL of another Terraform feed (`https://other-server/feeds/infra`). Add them on the feed's settings page under **Mirrors**; their services are found through their discovery document.

- The first mirror that has a module or provider lists its versions, with the feed's own.
- A provider version is stored with its checksums file, signature and signing keys when a client first asks for it, and the package of each platform on its first download, after it is checked against the checksums. They are served from the feed afterwards, also when the mirror is down.
- A module version is stored on its first download when the mirror points at an archive over HTTP, or at a GitHub repository (what the public registries answer for most modules), whose archive is fetched from GitHub. Any other location, such as another Git host, is passed on to the client, which then needs to reach it itself.
- A module or provider with a version uploaded to the feed is never looked up on the mirrors, so an internal one can't be replaced by one of the same name on a public registry.
- Listings of the mirrors are cached for the feed's **Upstream listing cache** duration, their discovery documents for the **Upstream index cache** duration.

## The web UI

The feed's page lists its modules and providers. The page of a version shows how to use it and, for a module, its readme. Versions that only a mirror has appear once they were downloaded.

## API

Below `/feeds/{slug}/terraform`:

| Request | Effect |
|---|---|
| `GET modules/v1/{namespace}/{name}/{system}/versions` | The module's versions |
| `GET modules/v1/{namespace}/{name}/{system}/{version}/download` | `204` with `X-Terraform-Get`, the archive's link |
| `PUT modules/v1/{namespace}/{name}/{system}/{version}` | Uploads a module version |
| `GET providers/v1/{namespace}/{type}/versions` | The provider's versions with their protocols and platforms |
| `GET providers/v1/{namespace}/{type}/{version}/download/{os}/{arch}` | The package's file name, links, SHA-256 and signing keys |
| `POST providers/v1/{namespace}/{type}/{version}` | Uploads a provider version |
| `GET mirror/v1/{host}/{namespace}/{type}/index.json`, `.../{version}.json` | The network mirror |
| `GET files/{token}/{file}` | A file the other answers link to |

`GET /.well-known/terraform.json` at the host's root, and below each feed, is the discovery document. Errors are `{"errors": ["..."]}`, which the clients show.
