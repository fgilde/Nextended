---
title: Nextended.Aspire.Hosting.Midway
description: Midway — ein Debugging-Proxy, der den Verkehr zwischen den Diensten eines Aspire-Stacks aufzeichnet, anhält, ändert, mockt, verzögert und fehlschlagen lässt — eingebunden mit einem Aufruf pro Referenz, pro Ziel oder für den ganzen Stack.
---
# Nextended.Aspire.Hosting.Midway

📚 **[Vollständige API-Referenz](/de/projects/aspire-midway-api)** — jeder öffentliche Typ und Member, erzeugt aus der kompilierten Assembly.

🇬🇧 [This page in English](/projects/aspire-midway)

Midway — ein Debugging-Proxy, der jeden Request zwischen Ihren Diensten aufzeichnet und per Regel anhält, ändert, mockt, verzögert oder fehlschlagen lässt — zwischen den Diensten Ihres Stacks, mit einem Aufruf pro Referenz, pro Ziel oder für alles, dazu externe APIs, ausgehender Verkehr, Webhooks, optionale Anmeldung und ein Test-Client.
[![NuGet](https://img.shields.io/nuget/v/Nextended.Aspire.Hosting.Midway.svg)](https://www.nuget.org/packages/Nextended.Aspire.Hosting.Midway/)

---

## Installation

```bash
dotnet add package Nextended.Aspire.Hosting.Midway
```

In das **AppHost**-Projekt. `MidwayProxy.Client` (Regeln, Modelle, Test-Client; Namespace `Midway.Client`) kommt als Abhängigkeit mit.

## Ausführbares Beispiel

**[Midway.AppHost](https://github.com/fgilde/Nextended/tree/main/Tests/TestProjects/Midway.AppHost)** startet Midway, ein Frontend, das eine API über Midway aufruft, und die API, die einen abgefangenen externen Dienst (httpbin.org) aufruft, Webhooks an einen Capture-Listener schickt und ihre übrigen ausgehenden Aufrufe über Midways Forward-Proxy sendet — mit einer Mock-Regel, einer Latenz-Regel und einer Fehler-Markierung.

```bash
git clone https://github.com/fgilde/Nextended.git
cd Nextended/Tests/TestProjects/Midway.AppHost
dotnet run                             # Midway ist offen
dotnet run --launch-profile login      # Midway fragt nach admin / admin
```

Liegt das Midway-Repository neben Nextended, baut das Beispiel das Image daraus (`WithDockerfile`).

## Schnellstart

```csharp
using Nextended.Aspire.Hosting.Midway;

var builder = DistributedApplication.CreateBuilder(args);

var api = builder.AddProject<Projects.Api>("api");

builder.AddProject<Projects.Web>("web")
    .WithProxiedReference(api);          // wie WithReference(api) — aber web erreicht api über Midway

builder.Build().Run();
```

Die URL der Ressource `midway` im Dashboard öffnen und die Web-App benutzen: jeder Aufruf von `web` an `api` erscheint live.

## So funktioniert es

Jedes Ziel bekommt eine **Route**: einen Reverse-Proxy-Listener im Container (Ports 9000, 9001, …) und einen gleichnamigen Endpunkt an der Midway-Ressource. Der Aufrufer behält seine normale Referenz, aber seine Service-Discovery-Variablen werden umgeschrieben:

| Variable | ohne Midway | mit Midway |
|---|---|---|
| `services__api__http__0` | URL der api | Midways Route für api |
| `services__api__https__0` | URL der api | *(entfernt — `https+http://api` kann Midway nicht umgehen)* |
| `API_HTTP` / `API_HTTPS` | URLs der api | Midways Route / *(entfernt)* |

Midway erhält `Midway__Routes__api__Target` = die URL der api, wie der **Container** sie erreicht (bevorzugt `http`, sonst `https`; Entwicklungszertifikate werden upstream akzeptiert). Der Code des Aufrufers ändert sich nicht. Das Umschreiben läuft nach allen anderen Umgebungs-Callbacks und gewinnt damit auch gegen später hinzugefügte Referenzen. Das Dashboard zeigt *Aufrufer → midway → Ziel*; jeder Aufrufer wartet, bis Midway gesund ist (`waitForProxy: false` schaltet das ab).

## Drei Arten, Midway einzubauen

```csharp
// 1. Pro Referenz
web.WithProxiedReference(api);
web.WithReference(api, midway);                      // dasselbe mit explizitem Midway

// 2. Pro Ziel: jeder, der api referenziert — vor oder nach dieser Zeile
api.WithDebugProxy();
midway.Intercept(api);

// 3. Der ganze Stack
builder.ProxyAllReferences();
builder.ProxyAllReferences(filter: (caller, target) => target.Name != "keycloak");
```

Ohne explizites Midway teilen sich alle Aufrufe **eine** Instanz namens `midway`. Mehrere Instanzen: `builder.AddMidway("edge")` übergeben. Dasselbe Ziel zweimal ergibt eine Route.

## Externe APIs, ausgehender Verkehr, Webhooks

```csharp
var stripe = midway.Intercept("https://api.stripe.com/", "stripe");   // externer Dienst hinter Midway
api.WithReference(stripe);                                            // http://stripe -> Midway -> api.stripe.com
api.WithProxiedReference(builder.AddExternalService("github", "https://api.github.com/"));

api.WithOutboundProxy();                      // HTTP_PROXY / HTTPS_PROXY -> Midways Forward-Listener "outbound"
api.WithOutboundProxy(decryptHttps: true);    // HTTPS vollständig aufzeichnen (Client muss Midways CA vertrauen)

midway.WithCaptureListener("webhooks");       // Request-Bin: antwortet selbst, zeichnet auf
api.WithCaptureReference(midway, "webhooks"); // http://webhooks -> der Listener
```

`NO_PROXY` hält `localhost`, die Container-Hostnamen und jede Ressource des Stacks vom Proxy fern — auch den OTLP-Endpunkt des Dashboards, Telemetrie wird nie über den Proxy geschickt.

## Regeln aus Code

Regeln laufen in Reihenfolge, erscheinen in der UI als `config`-Regeln und werden bei jedem Start neu angelegt. Bedingungen in Midways Ausdruckssprache werden beim Start des App-Hosts geprüft.

```csharp
using Midway.Client;

midway
    .WithRule(Rule.Matching("POST /orders/**").Named("langsame Bestellungen").Delay(800).Tag("slow"))
    .WithRule("PUT /cart/**", r => r.Breakpoint(BreakOn.Response))
    .WithMockJson("GET /prices/**", new { price = 9.99, currency = "EUR" })
    .WithLatency(api, TimeSpan.FromMilliseconds(300))
    .WithFailure("GET /inventory/**", 503)
    .WithBreakpoint("POST /checkout", BreakOn.Both)
    .WithRulesFromFile("midway-rules.json");
```

Einstellungen: `WithBreakAll`, `WithBreakpointTimeout`, `WithMaxExchanges`, `WithMaxBodySize`, `WithRecording`, `WithUpstreamCertificateValidation`, `WithTitle`; Speicher: Volume `midway-data-<name>`, ersetzbar mit `WithDataVolume` / `WithDataBindMount`.

## Anmeldung (optional)

Ohne Konto, Provider oder API-Key ist Midway **offen**: kein Login, jeder ist Admin. Sobald eines davon gesetzt ist, braucht jeder API-Aufruf eine Sitzung oder den Key.

```csharp
midway.WithLogin("admin", builder.AddParameter("midway-password", secret: true));
midway.WithUser("dev", devPassword, MidwayRoles.Editor).WithUser("qa", qaPassword);   // Viewer als Standard

midway.WithSingleSignOn("https://login.microsoftonline.com/<tenant>/v2.0", "midway-client",
        builder.AddParameter("midway-oidc-secret", secret: true), label: "Mit Entra anmelden")
      .WithSignInRoles(admins: ["midway-admins"], editors: ["developers"], defaultRole: MidwayRoles.Viewer);

midway.WithApiKey(builder.AddParameter("midway-key", secret: true));   // X-Midway-Key, wirkt als Admin
midway.WithRequireAuth();
```

Rollen: `admin` (alles), `editor` (Regeln, Breakpoints, Replay, Leeren — keine Listener/Einstellungen), `viewer` (nur lesen). Ein Keycloak im selben Stack: `WithSingleSignOn(ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/dev"), "midway", requireHttps: false)`. Geheimnisse als Parameter bleiben Referenzen und landen nie im Klartext im Manifest.

**Der App-Host sperrt sich nie selbst aus:** lokal mit Login, aber ohne API-Key erzeugt er für den Lauf einen Key und nutzt ihn für die Dashboard-Befehle und `CreateMidwayClientAsync`. Beim Veröffentlichen wird nichts erfunden; ein externer Endpunkt ohne Login und ohne Key erzeugt eine Warnung.

## Im Dashboard

URLs für die UI und jede Route, die Befehle **Pause all requests**, **Resume all requests** und **Clear recording**, Midways eigene Spans im Dashboard und Links von jeder Trace-ID der UI in die Trace-Ansicht des Dashboards.

## Testen

```csharp
await using var app = await appHost.BuildAsync();
await app.StartAsync();

using var midway = await app.CreateMidwayClientAsync();          // UI-Endpunkt + API-Key, wartet auf "healthy"

await using (await midway.FailAsync("GET /prices/**", 503))
{
    await PlaceOrderAsync(app);
}

await midway.WaitForExchangeAsync("POST /orders status:2xx");
await midway.AssertNoFailuresAsync("listener:api");
```

## Deployment

Beim Veröffentlichen (`aspire publish`, Azure Container Apps, Docker Compose, Kubernetes) geht Midway mit Routen, Regeln und Einstellungen mit. Zwei Dinge sind anders als lokal:

- **Kein Standard-Volume.** Regeln, Einstellungen und die Zertifizierungsstelle, mit der HTTPS entschlüsselt wird, liegen in `/data`; geben Sie einem Deployment ein eigenes Volume, damit die CA über Neustarts gleich bleibt (Clients, die sie sich gemerkt haben, funktionieren weiter):

  ```csharp
  var midway = builder.AddMidway()
      .WithForwardListener(decryptHttps: true)
      .WithCaptureListener("webhooks");
  if (builder.ExecutionContext.IsPublishMode)
      midway.WithDataVolume("shop-midway-data");
  ```

- **Die Listener bleiben drinnen.** Kein Endpunkt ist extern, außer Sie machen ihn dazu. Auf Azure Container Apps ist die Oberfläche der HTTP-Ingress der App und jeder Listener ein Eintrag in `additionalPortMappings` (reines TCP, das ein Forward-Proxy braucht: ein HTTP-Ingress reicht `CONNECT` nicht weiter), innerhalb der Umgebung erreichbar als `http://midway:9000`, `http://midway:9001`; Docker Compose gibt sie nur im eigenen Netz frei. Um die Oberfläche für Menschen zu öffnen, stellen Sie eine Anmeldung davor: `WithLogin`, `WithSingleSignOn` oder einen Anmelde-Proxy (oauth2-proxy) mit `midway.HttpEndpoint` als Upstream.

## Image lokal bauen

Um eine Änderung an Midway selbst laufen zu lassen, das Image aus einem Checkout des Midway-Repositorys bauen:

```csharp
builder.AddMidway().WithDockerfile(@"..\..\Midway");
```

`AddMidway(image: ..., tag: ...)` nimmt eine andere Registry oder Version. Der Standard-Tag ist das Midway-Release, mit dem dieses Paket getestet ist (`v0.1.4`), damit sich ein Deployment nicht mit jedem Push auf Midway ändert; `tag: "latest"` folgt Midways main-Branch und wird bei jedem Start neu geladen.

## Vollständige Referenz

Die Tabelle aller Erweiterungsmethoden und aller Umgebungsvariablen steht auf der [englischen Seite](/projects/aspire-midway) und im [Paket-README](https://github.com/fgilde/Nextended/blob/main/Nextended.Aspire.Hosting.Midway/README.md).
