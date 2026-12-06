---
title: Nextended.Aspire.Hosting.N8n
---
# Nextended.Aspire.Hosting.N8n

📚 **[Full API reference](/projects/aspire-n8n-api)** — every public type and member, generated from the compiled assembly.

🇩🇪 [Diese Seite auf Deutsch](/de/projects/aspire-n8n)

A first-class [.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) integration for
[n8n](https://n8n.io) — the fair-code workflow-automation platform. With one `AddN8n("n8n")` call
you get a fully wired n8n instance with a PostgreSQL backend, sensible self-hosting defaults,
optional queue mode, and 1:1 deployment to Azure Container Apps via `azd up`.

## Overview

The package wraps the official `n8nio/n8n` container into an Aspire-friendly fluent API. n8n is
modelled as a single Aspire resource that owns its database (and, in queue mode, a Redis broker and
worker containers) — all visible and grouped together in the Aspire dashboard.

## Installation

```bash
dotnet add package Nextended.Aspire.Hosting.N8n
```

## Quick Start

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var n8n = builder.AddN8n("n8n");

builder.Build().Run();
```

This starts n8n on port 5678 with an auto-created PostgreSQL backend.

## Database Backend

By default `AddN8n` creates a dedicated PostgreSQL container. Supply your own, or switch to SQLite:

```csharp
// Existing Aspire PostgreSQL resource (removes the auto-created one)
var pg = builder.AddPostgres("pg");
var db = pg.AddDatabase("n8ndb");
var n8n = builder.AddN8n("n8n").WithDatabase(db);

// ...or a server + database name
var n8n2 = builder.AddN8n("n8n2").WithDatabase(pg, "n8ndb");

// ...or the bundled SQLite database (single container)
var n8n3 = builder.AddN8n("n8n3").WithSqlite();
```

## Queue Mode (Redis + Workers)

For scalable, production-like execution:

```csharp
var n8n = builder.AddN8n("n8n")
    .WithQueueMode(workers: 3);   // Redis broker + 3 worker containers
```

Queue mode requires the PostgreSQL backend.

## Configuration

```csharp
var n8n = builder.AddN8n("n8n")
    .WithEncryptionKey("a-stable-32+-char-secret")   // keep stable across restarts!
    .WithBasicAuth("admin", "supersecret")
    .WithTimezone("Europe/Berlin")
    .WithWebhookUrl("https://n8n.example.com/")
    .WithEditorBaseUrl("https://n8n.example.com/")
    .WithImageTag("3.4.3")
    .WithEnvironmentVariable("N8N_LOG_LEVEL", "debug");
```

| Method | Purpose |
| --- | --- |
| `WithEncryptionKey(key)` / `WithEncryptionKey(parameter)` | Credential encryption key — string or Aspire parameter (keep stable!) |
| `WithRedisPassword(pw)` / `WithRedisPassword(parameter)` | Queue-mode Redis password — string or Aspire parameter |
| `WithTimezone(tz)` | Sets the scheduling/cron timezone |
| `WithWebhookUrl(url)` | Public webhook base URL (behind a proxy) |
| `WithEditorBaseUrl(url)` | Public editor base URL |
| `WithImage(image, tag)` / `WithImageTag(tag)` | Override the container image |
| `WithHostPort(port)` | Fixed editor host port (local development) |
| `WithEnvironmentVariable(name, value)` | Set any raw n8n env var |
| `WithDataVolume(name?)` | Data directory in a named volume instead of the local bind mount |
| `WithOwner(email, password)` | The owner, set up by n8n on every start (also in publish mode) |
| `WithAutoLogin(verifyUrl, signOutUrl?)` | One sign-in behind an authenticating proxy (see below) |
| `WithCredential(id, name, type, data)` | A credential written into n8n before every start |
| `WithOwnerApiKey(key, label, scopes)` | A public API key of the owner with a value of the app host (see below) |
| `WithBasicAuth(user, pw)` | Legacy basic auth — only n8n < 1.0 (see note below) |

Secrets (encryption key, Redis password) accept either a plain string (simple) or an
`IResourceBuilder<ParameterResource>` (recommended — user secrets locally, Key Vault on deploy).
Everything has a sensible default, so the zero-config `AddN8n("n8n")` just works.

> **`WithBasicAuth`**: sets the legacy `N8N_BASIC_AUTH_*` variables and only affects n8n < 1.0.
> The modern default image uses the built-in owner-account / user-management model (configured
> interactively on first launch); those variables are ignored there.

## Breaking changes in 10.1.73

- **Default image `n8nio/n8n:1.110.1` -> `3.4.3`.** n8n migrates its database on the first start of a new major version, and the migration cannot be undone:
  pin the old tag with `WithImageTag("1.110.1")` until you have a backup and want to move. On tags before 2.x the package keeps the old settings
  (`WEBHOOK_URL`, `N8N_RUNNERS_ENABLED=true`, `update:workflow --active=true` after a workflow import).
- **`WEBHOOK_URL` -> `N8N_WEBHOOK_URL`** on n8n 2.x and later (n8n deprecated the old name). `WithWebhookUrl` sets the right one for the image.
- **`N8N_RUNNERS_ENABLED` is no longer set** on n8n 2.x and later (runners are always on there; n8n warns about the variable).
- **`WithOwner` replaces the container's entrypoint** with the start command (`/bin/sh -c ... exec tini -- /docker-entrypoint.sh`) in run and publish mode,
  so n8n can take the owner from `N8N_INSTANCE_OWNER_*` with a hashed password; arguments of your own on the main container are replaced. Old images ignore
  those variables and keep the REST seeding of a local run.
- **Seeded workflows exported as active are published** after the import (`publish:workflow`, `update:workflow` before 2.x).

## Owner, one sign-in and managed credentials

`WithOwner` hands the owner to n8n through `N8N_INSTANCE_OWNER_*` (`N8N_INSTANCE_OWNER_MANAGED_BY_ENV`); the
container hashes the password before n8n starts, so a deployment has its owner from the first start.
n8n's community edition has no OpenID Connect, SAML or LDAP: behind an authenticating reverse proxy
`WithAutoLogin` signs every browser the proxy vouches for in as the owner, and `WithCredential` writes
credentials with values only the app host knows (secrets, addresses) before every start.

```csharp
var email = builder.AddParameter("n8n-owner-email");
var password = builder.AddParameter("n8n-owner-password", secret: true);
var apiKey = builder.AddParameter("app-api-key", secret: true);

var n8n = builder.AddN8n("n8n")
    .WithDataVolume("n8n-data")
    .WithOwner(ReferenceExpression.Create($"{email}"), ReferenceExpression.Create($"{password}"));

var proxy = builder.AddContainer("n8n-signin", "oauth2-proxy/oauth2-proxy", "v7.8.1")
    .WithImageRegistry("quay.io")
    .WithHttpEndpoint(targetPort: 4180, name: "http")
    .WithEnvironment("OAUTH2_PROXY_UPSTREAMS", n8n.GetHttpEndpoint())
    // webhooks, forms and the MCP trigger are called without a browser session
    .WithEnvironment("OAUTH2_PROXY_SKIP_AUTH_ROUTES", string.Join(',', N8nAutoLoginExtensions.ExternalPathPatterns));
    // ... provider, client and cookie settings of your sign-in

n8n.WithAutoLogin(
        verifyUrl: ReferenceExpression.Create($"{proxy.GetEndpoint("http")}/oauth2/auth"),
        signOutUrl: ReferenceExpression.Create($"https://n8n.example.com/oauth2/sign_out"))
    .WithCredential("appapi0000000001", "App API", "httpHeaderAuth",
        new Dictionary<string, object> { ["name"] = "X-Api-Key", ["value"] = ReferenceExpression.Create($"{apiKey}") });
```

The auto-login is an n8n external hook shipped through the container's start command (no image of your
own, no bind mount). When the editor asks `GET /rest/login` without an n8n session, the hook asks
`verifyUrl` (oauth2-proxy's `/oauth2/auth`, Authelia's or Authentik's forward-auth endpoint) with the
browser's cookies; on 2xx it signs in through n8n's own `POST /rest/login` with the browser's
`browser-id` (n8n binds the session to it). Without a session of the proxy nobody is signed in. n8n's
"Sign out" ends in a page load of `/signin`, which sends a vouched browser to `signOutUrl` instead of an
instant new sign-in. Everyone the proxy lets in works as the owner. The setup removes its `N8N_ASPIRE_*`
variables before n8n starts, and passes the database password, the encryption key, the Redis password and the owner's hash as files
(`*_FILE`), so `$env` shows no secret. `WithDatabaseRole(password)` gives n8n a Postgres role that owns its database only, created by the start command
with the server's admin, whose credentials are gone once n8n runs. A sign-in refused by n8n's limit of five a minute per email waits and tries again.

## The owner's API key

`WithOwnerApiKey(key, label, scopes)` gives a service of the app host a key of n8n's public API (`/api/v1`, header `X-N8N-API-KEY`) that acts as
the owner, with only the scopes you name: the service gets the same value as configuration and can, for example, write credentials at runtime.
n8n issues its own keys only in its settings page (signed tokens, shown once); this key is a value the app host chooses, starting with
`N8nUserExtensions.ApiKeyPrefix` (`n8n_api_`, n8n's older key format, which n8n checks by value). An n8n external hook keeps it once n8n runs
(`n8n.ready`, after the owner is set up): on every start the owner's key of that label is replaced, with the scopes given, in run and publish mode.

```csharp
var secret = builder.AddParameter("n8n-public-api-key", secret: true);
var key = ReferenceExpression.Create($"{N8nUserExtensions.ApiKeyPrefix}{secret}");

n8n.WithOwnerApiKey(key, "App services", "credential:create", "credential:update", "credential:delete");
builder.AddProject<Projects.Api>("api")
    .WithEnvironment("N8n__Url", n8n.GetHttpEndpoint())
    .WithEnvironment("N8n__ApiKey", key);
```

The key never reaches n8n's `$env` (the setup writes it into a file only the n8n user reads and unsets the variable). It needs `WithOwner`.
Scopes are n8n's API key scopes (`workflow:read`, `credential:create`, ...); n8n checks them on every call. The hook uses n8n's own database
access (`user_api_keys`); the image tag it was checked against is the default one.

## Seeding Workflows & Credentials

A one-shot init container imports JSON exports before the main instance starts (local development).
Seed workflows from files, raw JSON content, or a directory — all additive:

```csharp
var n8n = builder.AddN8n("n8n")
    .WithWorkflows("workflows/order-sync.json", "workflows/cleanup.json")  // files
    .WithWorkflowContents(myWorkflowJsonString)                            // raw JSON
    .WithWorkflowsFromDirectory(Path.Combine(builder.AppHostDirectory, "workflows")) // a directory
    .WithImportCredentials(Path.Combine(builder.AppHostDirectory, "credentials"));   // credentials dir
```

| Method | Seeds from |
| --- | --- |
| `WithWorkflows(params string[] files)` | individual workflow JSON files |
| `WithWorkflowContents(params string[] json)` | raw workflow JSON strings |
| `WithWorkflowsFromDirectory(dir)` / `WithImportWorkflows(dir)` | all `*.json` in a directory |
| `WithImportCredentials(dir)` | credential JSON files in a directory |

Each file/content must be a single-workflow export (as produced by `n8n export:workflow --separate`).
n8n's import leaves workflows unpublished; those exported with `"active": true` are published right
after it, so their production webhooks answer. The import replaces seeded workflows by id on every start.
Seeding uses local bind mounts and is skipped in publish mode; `WithCredential` works in both.

## Accessing Resources

```csharp
var n8n = builder.AddN8n("n8n").WithQueueMode(2);

var database = n8n.GetDatabase();      // IResourceBuilder<PostgresDatabaseResource>?
var redis    = n8n.GetRedis();         // IResourceBuilder<RedisResource>?
var workers  = n8n.GetWorkers();
var endpoint = n8n.GetHttpEndpoint();  // EndpointReference

builder.AddProject<Projects.MyApi>("api")
    .WithReference(n8n)                // ConnectionStrings:n8n = n8n URL
    .WaitFor(n8n);
```

## Consuming the n8n API from a service

```csharp
builder.AddN8nClient("n8n", s => s.ApiKey = builder.Configuration["N8n:ApiKey"]);

public sealed class MyService(N8nApiClient n8n)
{
    public Task<HttpResponseMessage> ListWorkflows() => n8n.Http.GetAsync("/api/v1/workflows");
}
```

## Deployment

```bash
azd init
azd up
```

All containers and their configuration are translated 1:1 from the Aspire model into Bicep/ACA
resources. The n8n editor is exposed via an external HTTPS ingress; PostgreSQL, Redis and the
workers stay internal.

## Default Ports

| Service | Default port |
| --- | --- |
| n8n editor / REST API | 5678 |
| PostgreSQL backend | internal (auto-created) |
| Redis (queue mode) | internal |

## Supported frameworks

- `net10.0` (Aspire 17 ships for .NET 10 only; Nextended versions built on Aspire 13 also target `net8.0` and `net9.0`)

## Related projects

- [Nextended.Aspire](aspire.md) — general-purpose Aspire extensions
- [Nextended.Aspire.Hosting.Supabase](aspire-supabase.md) — full Supabase stack as an Aspire resource

## Links

- [NuGet Package](https://www.nuget.org/packages/Nextended.Aspire.Hosting.N8n/)
- [Source Code](https://github.com/fgilde/Nextended/tree/main/Nextended.Aspire.Hosting.N8n)
- [Report Issues](https://github.com/fgilde/Nextended/issues)
- [n8n Documentation](https://docs.n8n.io)
