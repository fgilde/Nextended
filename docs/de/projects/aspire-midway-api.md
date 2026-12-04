---
title: Nextended.Aspire.Hosting.Midway — API-Referenz
---

# Nextended.Aspire.Hosting.Midway — API-Referenz

🇬🇧 [This page in English](/projects/aspire-midway-api)

Die vollständige öffentliche Oberfläche von `Nextended.Aspire.Hosting.Midway`, erzeugt aus der gebauten Assembly.

::: info Generiert
Diese Seite wird von `tools/ApiRef` aus der kompilierten Assembly erzeugt — sie zeigt auch Member ohne XML-Kommentar und kann daher nicht vom Code abweichen. Nicht von Hand bearbeiten.
:::

↩ [Zurück zur Paketseite](/de/projects/aspire-midway)

## Nextended.Aspire.Hosting.Midway

### `MidwayBuilderExtensions`

`static class`

Fluent API for running Midway inside your Aspire stack: add it with `AddMidway`, configure it here, and put it between services with the calls in `MidwayProxyExtensions`.

### `MidwayProxyExtensions`

`static class`

Puts Midway between services: per reference (`WithProxiedReference``1`), per target (`WithDebugProxy``1`), for the whole stack (`ProxyAllReferences`), in front of external APIs (`Intercept`), for outbound traffic (`WithOutboundProxy``1`) and as a request bin (`WithCaptureListener`). How it works: every proxied target gets a reverse-proxy listener in the Midway container (ports 9000, 9001, …) and an endpoint of the same name on the Midway resource. A caller keeps its normal `WithReference`, but its service-discovery entries for the target (`services__api__http__0`, `API_HTTP`) point at that endpoint, and the `https` ones are removed so `https+http://api` cannot bypass Midway. The caller's code does not change.

### `MidwayResource`

`class`

Midway — a developer debugging proxy — running as a container resource. Serves its UI and API on the `http` endpoint and gets one more endpoint per route: every proxied target, the outbound (forward) proxy and every capture listener.

**Konstruktoren**

- `MidwayResource(string name)`
  <br>Midway — a developer debugging proxy — running as a container resource. Serves its UI and API on the `http` endpoint and gets one more endpoint per route: every proxied target, the outbound (forward) proxy and every capture listener.

**Eigenschaften**

- `HasApiKey : bool { get; }`
  <br>True when the app host gave Midway an API key with `WithApiKey`.
- `RequiresSignIn : bool { get; }`
  <br>True when anything makes Midway ask who is calling: an account, a provider or an API key. Without any of them Midway is open.
- `Routes : IReadOnlyList<MidwayRoute> { get; }`
  <br>Every listener this app host configures, in the order they were added.
- `RuleFiles : IReadOnlyList<string> { get; }`
  <br>Files the rules are read from at start (`WithRulesFromFile`), as full paths.
- `Rules : IReadOnlyList<Rule> { get; }`
  <br>The rules added from code, in order. Rules from files are read at start.
- `SignInAuthority : string { get; }`
  <br>The identity provider people sign in through, when `WithSingleSignOn` configured one.
- `Title : string { get; }`
  <br>The name shown in Midway's header. Defaults to the resource name.
- `Username : string { get; }`
  <br>Login name of the first account, when one was configured with `WithLogin` or `WithUser`.

**Felder**

- `DefaultImage : string`
  <br>The published Midway image.
- `DefaultResourceName : string`
  <br>Resource name used when nothing else is asked for, and the key for sharing one instance.
- `DefaultTag : string`
  <br>Default image tag.
- `DefaultTargetPort : int`
  <br>Port the UI and API listen on inside the container.
- `FirstRoutePort : int`
  <br>Container port of the first route; every further route takes the next one.
- `HttpEndpointName : string`
  <br>Name of the endpoint serving the UI and API.
- `OutboundRouteName : string`
  <br>Name of the forward-proxy route and endpoint used by `WithOutboundProxy`.

### `MidwayRoles`

`static class`

The roles Midway knows.

**Felder**

- `Admin : string`
  <br>Everything: listeners, settings, rules, breakpoints, clearing.
- `All : IReadOnlyList<string>`
  <br>The roles an account can have.
- `Editor : string`
  <br>Rules, breakpoints, compose and replay, clearing, import — not listeners or settings.
- `None : string`
  <br>Single sign-on only: somebody the provider lets in but no rule names is refused.
- `Viewer : string`
  <br>Read only: lists, details, export, the live stream.

### `MidwayRoute`

`class`

One listener Midway opens: a reverse proxy in front of a target, the forward proxy, or a capture listener.

**Eigenschaften**

- `DecryptHttps : bool { get; }`
  <br>Forward mode: decrypt HTTPS with Midway's CA instead of tunnelling it.
- `Mode : string { get; }`
  <br>One of `ListenerModes`.
- `Name : string { get; }`
  <br>Listener name, also the name of its endpoint on the Midway resource.
- `Port : int { get; }`
  <br>The port inside the container.
- `Response : CaptureResponse { get; }`
  <br>Capture mode: the answer to every request. Null leaves Midway's default, `200 {"ok":true}`.
- `TargetUrl : string { get; }`
  <br>A fixed target URL, when the route was given one instead of a resource.

### `MidwaySignInExtensions`

`static class`

Who may use Midway. All of it is optional: without an account, a provider or an API key Midway is open — no login screen, everybody is admin — which is the sensible default while it only listens on your machine. As soon as anything here is configured, every API call needs a session or the API key. The app host keeps working regardless: when it runs locally with a login but no key, it makes one up for the run, so its dashboard commands and `CreateMidwayClientAsync` still get in.

### `MidwayTestingExtensions`

`static class`

A ready `MidwayClient` for a running app host — the way into Midway from integration tests with `Aspire.Hosting.Testing`: wait for and assert on traffic, add mocks, delays and failures for one test.

## Projects

### `Nextended_Aspire_Hosting_Midway`

`class`

Metadata for the Aspire AppHost project.

**Eigenschaften**

- `ProjectPath : string { get; }`
  <br>The path to the Aspire Host project.

↩ [Zurück zur Paketseite](/de/projects/aspire-midway)
