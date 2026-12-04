---
title: Nextended.Aspire.Hosting.Midway
description: Midway — a debugging proxy that records, pauses, edits, mocks, delays and fails the traffic between the services of an Aspire stack — wired in with one call per reference, per target or for the whole stack.
---
# Nextended.Aspire.Hosting.Midway

📚 **[Full API reference](/projects/aspire-midway-api)** — every public type and member, generated from the compiled assembly.

Midway — a debugging proxy that records every request between your services and pauses, edits, mocks, delays or fails them by rules — between the services of your stack with one call per reference, per target or for everything, plus external APIs, outbound traffic, webhooks, optional login and a test client.
[![NuGet](https://img.shields.io/nuget/v/Nextended.Aspire.Hosting.Midway.svg)](https://www.nuget.org/packages/Nextended.Aspire.Hosting.Midway/)

🇩🇪 [Diese Seite auf Deutsch](/de/projects/aspire-midway)

---

## Installation

```bash
dotnet add package Nextended.Aspire.Hosting.Midway
```

Into the **AppHost** project. `MidwayProxy.Client` (rules, models, the test client; namespace `Midway.Client`) comes along.

## Runnable sample

**[Midway.AppHost](https://github.com/fgilde/Nextended/tree/main/Tests/TestProjects/Midway.AppHost)** starts Midway, a frontend that calls an API through it, and the API calling an intercepted external service (httpbin.org), posting webhooks into a capture listener and sending its other outbound calls through Midway's forward proxy — with a mock rule, a latency rule and an error tag.

```bash
git clone https://github.com/fgilde/Nextended.git
cd Nextended/Tests/TestProjects/Midway.AppHost
dotnet run                             # Midway is open
dotnet run --launch-profile login      # Midway asks for admin / admin
```

Open the frontend's `/`, `/order` and `/slow` and watch them in Midway. With the Midway repository checked out next to Nextended, the sample builds the image from it (`WithDockerfile`).

[Midway](https://fgilde.github.io/Midway/) for .NET Aspire: a debugging proxy that sits between the services of your stack, records every request and response, and lets you filter, pause, edit, mock, redirect, delay and fail traffic by rules — live, in a browser UI. Think Fiddler, but wired into the app host: no proxy settings, no changed URLs, no code in your services.

## Quick start

```csharp
using Nextended.Aspire.Hosting.Midway;

var builder = DistributedApplication.CreateBuilder(args);

var api = builder.AddProject<Projects.Api>("api");

builder.AddProject<Projects.Web>("web")
    .WithProxiedReference(api);          // like WithReference(api) — but web reaches api through Midway

builder.Build().Run();
```

Open the `midway` resource's URL in the dashboard and use the web app: every call from `web` to `api` shows up live.

## How it works

`AddMidway()` (or the first call that needs one) adds a container with the UI and API on its `http` endpoint. Every proxied target gets its own **route**: a reverse-proxy listener in the container (ports 9000, 9001, …) and an endpoint of the same name on the Midway resource — `midway` → endpoints `http`, `api`, `orders`, ….

A caller keeps its normal reference to the target, but its service-discovery variables are rewritten to point at Midway's route:

| variable | without Midway | with Midway |
|---|---|---|
| `services__api__http__0` | `http://localhost:5123` | `http://localhost:<midway's api port>` |
| `services__api__https__0` | `https://localhost:7123` | *(removed — `https+http://api` cannot go around Midway)* |
| `API_HTTP` / `API_HTTPS` | the api's URLs | Midway's route / *(removed)* |

Midway gets `Midway__Routes__api__Target` = the api's URL as the **container** reaches it (its `http` endpoint if it has one, otherwise `https`; Midway ignores development certificates upstream). So `http://api` in your code goes to Midway, Midway forwards to the api, and the caller's code does not change. The rewrite runs after every other environment callback, so it wins over references added later. A container caller gets Midway's container-network address, a project the host address.

The dashboard graph shows *caller → midway → target*, and every caller waits for Midway to be healthy (`waitForProxy: false` turns that off).

## Three ways to put Midway in

```csharp
// 1. Per reference: only this edge.
web.WithProxiedReference(api);
web.WithReference(api, midway);                      // the same, with an explicit Midway

// 2. Per target: everybody who references api — before or after this line.
api.WithDebugProxy();
midway.Intercept(api);                               // the same, from Midway's side

// 3. The whole stack: every reference to a resource with an http endpoint, and to external services.
builder.ProxyAllReferences();
builder.ProxyAllReferences(filter: (caller, target) => target.Name != "keycloak");
midway.ProxyAll();
```

Without an explicit Midway, all of these share **one** instance called `midway`, created on first use — five `WithDebugProxy()` calls give one Midway with five routes. Pass a builder (`builder.AddMidway("edge")`) to run several. Proxying the same target twice reuses its route.

## External APIs

```csharp
var stripe = midway.Intercept("https://api.stripe.com/", "stripe");   // an external service behind Midway
api.WithReference(stripe);                                            // http://stripe -> Midway -> api.stripe.com

var github = builder.AddExternalService("github", "https://api.github.com/");
api.WithProxiedReference(github);                                     // Aspire's external services work too
github.WithDebugProxy();                                              // …for every caller
```

## Outbound traffic

For calls your code makes to full URLs (no service discovery), point the service at Midway's forward proxy:

```csharp
api.WithOutboundProxy();                         // HTTP_PROXY / HTTPS_PROXY -> Midway's "outbound" listener
api.WithOutboundProxy(decryptHttps: true);       // record HTTPS in full (the client has to trust Midway's CA)
api.WithOutboundProxy(noProxy: ".corp.example"); // more hosts to leave alone
```

`NO_PROXY` keeps `localhost`, the container host names (`host.docker.internal`, `*.dev.internal`) and every resource of the stack off the proxy — the Aspire dashboard's OTLP endpoint included, so telemetry is never proxied. Without `decryptHttps`, HTTPS is tunnelled and recorded as one `tunnel` exchange; with it, the client must trust the CA Midway serves at `/api/ca.crt`.

## Webhooks: capture listeners

A capture listener answers every request itself and records it — a request bin inside your stack:

```csharp
midway.WithCaptureListener("webhooks");                                   // answers 200 {"ok":true}
midway.WithCaptureListener("payments-hook", status: 202, body: "accepted", contentType: "text/plain");
api.WithCaptureReference(midway, "webhooks");                             // http://webhooks -> the listener
```

## Rules from code

Rules run in order, are shown as `config` rules in the UI and are recreated on every start. Conditions use Midway's expression language (`POST /orders/**`, `status>=500`, `h.x-tenant:acme`, `duration>1s` …) and are checked when the app host starts — a typo fails there, not silently later.

```csharp
using Midway.Client;

midway
    .WithRule(Rule.Matching("POST /orders/**").Named("slow orders").Delay(800).Tag("slow", "#f59f00"))
    .WithRule("PUT /cart/**", r => r.Breakpoint(BreakOn.Response))
    .WithMock("GET /health/upstream", 200, "ok")
    .WithMockJson("GET /prices/**", new { price = 9.99, currency = "EUR" })
    .WithLatency("GET /search", TimeSpan.FromSeconds(2))
    .WithLatency(api, TimeSpan.FromMilliseconds(300))     // everything routed to api
    .WithFailure("GET /inventory/**", 503)
    .WithFailure(payments)                                 // payments is "down"
    .WithBreakpoint("POST /checkout", BreakOn.Both)
    .WithRulesFromFile("midway-rules.json");               // a JSON Rule[] (as Midway exports it), read at start
```

`Rule` is Midway.Client's fluent builder: `Mock`, `MockJson`, `Redirect`, `SetHeader`, `RemoveHeader`, `SetQuery`, `ReplaceBody`, `SetBody`, `SetJson`, `SetStatus`, `Delay`, `FailWithStatus`, `Abort`, `Hang`, `Tag`, `Breakpoint`, `StopHere`, `Disabled`, `WithId`.

## Settings

```csharp
midway
    .WithBreakAll()                                   // pause every request from the start
    .WithBreakpointTimeout(TimeSpan.FromMinutes(5))   // a paused exchange continues after this (Zero = never)
    .WithMaxExchanges(20_000)
    .WithMaxBodySize(10 * 1024 * 1024)
    .WithRecording(false)                             // proxy and run rules, store nothing
    .WithUpstreamCertificateValidation()              // check upstream certificates (off by default)
    .WithTitle("Shop — staging traffic");
```

Rules, listeners and settings created in the UI live in the named volume `midway-data-<name>` (`/data`). `WithDataVolume(name)` and `WithDataBindMount(path)` replace it.

## Sign-in (optional)

Without an account, a provider or an API key Midway is **open**: no login screen, everybody is admin — fine while it only listens on your machine. As soon as one is configured, every API call needs a session or the key.

```csharp
midway.WithLogin("admin", builder.AddParameter("midway-password", secret: true));
midway.WithUser("dev", devPassword, MidwayRoles.Editor)       // repeatable
      .WithUser("qa", qaPassword);                            // viewer by default

midway.WithSingleSignOn("https://login.microsoftonline.com/<tenant>/v2.0", "midway-client",
        builder.AddParameter("midway-oidc-secret", secret: true), label: "Sign in with Entra")
      .WithSignInRoles(admins: ["midway-admins"], editors: ["developers"], defaultRole: MidwayRoles.Viewer);

midway.WithApiKey(builder.AddParameter("midway-key", secret: true));   // X-Midway-Key, acts as admin
midway.WithRequireAuth();                                               // refuse to start when nobody could sign in
```

| role | may |
|---|---|
| `admin` | everything: listeners, settings, rules, breakpoints, clearing |
| `editor` | rules, breakpoints, compose/replay, clearing, import — not listeners or settings |
| `viewer` | read: lists, details, export, live stream |

- A Keycloak in the same stack: `WithSingleSignOn(ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/dev"), "midway", requireHttps: false)`. An `http://` authority string turns `MIDWAY_OIDC_REQUIRE_HTTPS` off by itself.
- Register `https://<midway>/signin-oidc` as redirect URI; `WithSignInCallbackPath` changes the path. `defaultRole: MidwayRoles.None` refuses everybody no rule names.
- Passwords and secrets as parameters stay references: resolved at start, never written into the manifest.
- **The app host is never locked out:** running locally with a login but no API key, it makes one up for the run and uses it for the dashboard commands and `CreateMidwayClientAsync`. Nothing is invented when publishing.
- Publishing with an external endpoint and neither a login nor a key prints a warning.

## In the dashboard

- URLs: **Midway** (the UI); every route, the outbound proxy and capture listener under the resource's details (`api → api`, `outbound proxy`, `webhooks (capture)`).
- Commands: **Pause all requests** (break-all on), **Resume all requests** (break-all off, paused ones continue), **Clear recording** (with confirmation). They send the API key when there is one.
- Midway's own spans (one per proxied exchange) go to the dashboard (`WithOtlpExporter`), and the UI links each exchange's trace id to the dashboard's trace view (`MIDWAY_DASHBOARD_URL`, taken from the app host's dashboard URL).

## Testing

`Midway.Client` drives a running Midway — the building block for integration tests with `Aspire.Hosting.Testing`:

```csharp
var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Shop_AppHost>();
await using var app = await appHost.BuildAsync();
await app.StartAsync();

using var midway = await app.CreateMidwayClientAsync();          // UI endpoint + API key, waits until healthy

await using (await midway.FailAsync("GET /prices/**", 503))       // a rule for this test only
{
    await PlaceOrderAsync(app);
}

var order = await midway.WaitForExchangeAsync("POST /orders status:2xx");
await midway.AssertNoFailuresAsync("listener:api");
await midway.AssertCountAsync("POST /webhooks/**", 1);
```

`midway.CreateMidwayClientAsync()` on the resource builder does the same once the app runs.

## Deploying

Publishing (`aspire publish`, Azure Container Apps, Docker Compose, Kubernetes) takes Midway along with its routes, rules and settings. Two things differ from a local run:

- **No default volume.** Rules, settings and the certificate authority HTTPS is decrypted with live in `/data`; give a deployment a volume of its own so the CA stays the same across restarts (clients that pinned it keep working):

  ```csharp
  var midway = builder.AddMidway()
      .WithForwardListener(decryptHttps: true)
      .WithCaptureListener("webhooks");
  if (builder.ExecutionContext.IsPublishMode)
      midway.WithDataVolume("shop-midway-data");
  ```

- **The listeners stay inside.** No endpoint is external unless you make it so. On Azure Container Apps the UI is the app's HTTP ingress and every listener an `additionalPortMappings` entry (plain TCP, which a forward proxy needs: an HTTP ingress does not pass `CONNECT` on), reached inside the environment as `http://midway:9000`, `http://midway:9001`; Docker Compose exposes them on its network only. To open the UI to people, put a sign-in in front: `WithLogin`, `WithSingleSignOn`, or a sign-in proxy (oauth2-proxy) whose upstream is `midway.HttpEndpoint`.

## Building the image locally

To run a change of Midway itself, build the image from a checkout of the Midway repository — Aspire's own `WithDockerfile` works on the Midway builder (the "always pull" policy of `latest` is dropped for a local build):

```csharp
builder.AddMidway().WithDockerfile(@"..\..\Midway");
```

`AddMidway(image: ..., tag: ...)` points at another registry or version. The default tag is the Midway release this package is tested with (`v0.1.3`), so a deployment does not change with every push to Midway; `tag: "latest"` follows Midway's main branch and is pulled on every start.

## Extension methods

| method | on | what it does |
|---|---|---|
| `AddMidway(name = "midway", port, image, tag)` | builder | the Midway container |
| `WithProxiedReference(target, midway?, waitForProxy)` | caller | `WithReference` through Midway (resource with endpoints or external service) |
| `WithReference(target, midway)` | caller | the same, Aspire-style |
| `WithDebugProxy(midway?, routeName?, waitForProxy)` | target | every caller of the target goes through Midway |
| `Intercept(target, routeName?)` | Midway | the same from Midway's side |
| `Intercept(url, name, port?)` | Midway | external API behind Midway; returns the external service |
| `ProxyAllReferences(midway?, filter?, waitForProxy)` | builder | every http reference through Midway |
| `ProxyAll(filter?, waitForProxy)` | Midway | the same on a given Midway |
| `WithOutboundProxy(midway?, decryptHttps, waitForProxy, noProxy[])` | resource | `HTTP(S)_PROXY` to Midway's forward listener |
| `WithForwardListener(decryptHttps, port?)` | Midway | the forward listener itself |
| `WithCaptureListener(name, port?, status, body?, contentType?)` | Midway | a request bin |
| `WithCaptureReference(midway, captureName)` | resource | service discovery for a capture listener |
| `WithRule(Rule)` / `WithRule(when, configure, name?)` | Midway | any rule |
| `WithMock` / `WithMockJson` | Midway | answer without upstream |
| `WithLatency(when \| target, delay)` | Midway | delay |
| `WithFailure(when \| target, status)` | Midway | error status |
| `WithBreakpoint(when, BreakOn)` | Midway | pause matching exchanges |
| `WithRulesFromFile(path)` | Midway | rules from JSON, read at start |
| `WithBreakAll` · `WithBreakpointTimeout` · `WithMaxExchanges` · `WithMaxBodySize` · `WithRecording` · `WithUpstreamCertificateValidation` | Midway | settings |
| `WithTitle` · `WithDataVolume` · `WithDataBindMount` | Midway | appearance, storage |
| `WithLogin` · `WithUser` · `WithSingleSignOn` · `WithSignInRoles` · `WithSignInCallbackPath` · `WithRequireAuth` · `WithApiKey` | Midway | sign-in |
| `CreateMidwayClientAsync(name?, waitUntilHealthy)` | `DistributedApplication` / Midway | a ready `MidwayClient` |

## Environment the container gets

| variable | from |
|---|---|
| `Midway__Routes__<name>__Mode` / `__Port` / `__Target` | every route (`reverse`, `forward`, `capture`) |
| `Midway__Routes__outbound__DecryptHttps` | `WithOutboundProxy` / `WithForwardListener` |
| `Midway__Routes__<name>__Response__Status` / `__ContentType` / `__Body` | `WithCaptureListener` |
| `MIDWAY_RULES` | the rules, JSON |
| `Midway__Settings__<Setting>` | the settings calls |
| `MIDWAY_API_KEY`, `MIDWAY_USER`, `MIDWAY_PASSWORD`, `MIDWAY_USERS`, `MIDWAY_OIDC_*`, `MIDWAY_REQUIRE_AUTH` | sign-in |
| `MIDWAY_TITLE`, `MIDWAY_DATA`, `MIDWAY_DASHBOARD_URL`, `OTEL_*` | always |

## Requirements

- .NET 10, Aspire 17, Docker (or Podman).
- `Midway.Client` comes along as a dependency.
