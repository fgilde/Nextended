---
title: Nextended.Aspire.Hosting.N8n
---
# Nextended.Aspire.Hosting.N8n

📚 **[Vollständige API-Referenz](/de/projects/aspire-n8n-api)** — jeder öffentliche Typ und Member, erzeugt aus der kompilierten Assembly.

🇬🇧 [This page in English](/projects/aspire-n8n)

Die Workflow-Automatisierung n8n als Aspire-Ressource — mit Postgres-Persistenz, Workflow-Import und typisiertem Client zum Auslösen von Workflows aus .NET.
[![NuGet](https://img.shields.io/nuget/v/Nextended.Aspire.Hosting.N8n.svg)](https://www.nuget.org/packages/Nextended.Aspire.Hosting.N8n/)

---

## Installation

```bash
dotnet add package Nextended.Aspire.Hosting.N8n
```

## Was das Paket macht

Die Workflow-Automatisierung n8n als Aspire-Ressource — mit Postgres-Persistenz, Workflow-Import und typisiertem Client zum Auslösen von Workflows aus .NET.

Die **vollständige Referenz** — alle Typen, Builder, Optionen und ausführlich kommentierte
Codebeispiele — steht auf der englischen Seite:

[📖 Nextended.Aspire.Hosting.N8n — vollständige Referenz (englisch)](/projects/aspire-n8n)
Ebenso ausführlich und ebenfalls englisch ist das Paket-README:

[📄 Nextended.Aspire.Hosting.N8n/README.md](https://github.com/fgilde/Nextended/blob/main/Nextended.Aspire.Hosting.N8n/README.md)

## Breaking Changes in 10.1.73

- **Standard-Image `n8nio/n8n:1.110.1` -> `3.4.3`.** n8n migriert seine Datenbank beim ersten Start einer neuen Hauptversion, und das lässt sich nicht
  rückgängig machen: den alten Tag mit `WithImageTag("1.110.1")` festhalten, bis ein Backup da ist. Auf Tags vor 2.x behält das Paket die alten
  Einstellungen (`WEBHOOK_URL`, `N8N_RUNNERS_ENABLED=true`, `update:workflow --active=true` nach einem Workflow-Import).
- **`WEBHOOK_URL` -> `N8N_WEBHOOK_URL`** ab n8n 2.x (n8n hat den alten Namen abgekündigt). `WithWebhookUrl` setzt den passenden fürs Image.
- **`N8N_RUNNERS_ENABLED` wird ab n8n 2.x nicht mehr gesetzt** (Runner sind dort immer an; n8n warnt bei der Variable).
- **`WithOwner` ersetzt den Entrypoint des Containers** durch den Startbefehl (`/bin/sh -c ... exec tini -- /docker-entrypoint.sh`), im Run- und im
  Publish-Modus, damit n8n den Besitzer aus `N8N_INSTANCE_OWNER_*` mit gehashtem Passwort übernimmt; eigene Argumente des Haupt-Containers werden ersetzt.
  Alte Images ignorieren die Variablen und behalten das REST-Seeding eines lokalen Laufs.
- **Importierte Workflows, die als aktiv exportiert wurden, werden veröffentlicht** (`publish:workflow`, vor 2.x `update:workflow`).

## Besitzer, eine Anmeldung und verwaltete Zugangsdaten

`WithOwner` übergibt den Besitzer über `N8N_INSTANCE_OWNER_*` an n8n; der Container hasht das Passwort vor
dem Start, so hat auch ein Deployment seinen Besitzer ab dem ersten Start. Die Community-Edition von n8n
hat kein OpenID Connect, SAML oder LDAP: hinter einem anmeldenden Reverse Proxy meldet `WithAutoLogin`
jeden Browser, für den der Proxy bürgt, als Besitzer an (ein n8n-External-Hook, ohne eigenes Image), und
`WithCredential` schreibt Zugangsdaten mit Werten, die nur der AppHost kennt, vor jedem Start in n8n.

```csharp
var n8n = builder.AddN8n("n8n")
    .WithDataVolume("n8n-data")
    .WithOwner(ReferenceExpression.Create($"{email}"), ReferenceExpression.Create($"{password}"))
    .WithAutoLogin(
        verifyUrl: ReferenceExpression.Create($"{proxy.GetEndpoint("http")}/oauth2/auth"),
        signOutUrl: ReferenceExpression.Create($"https://n8n.example.com/oauth2/sign_out"))
    .WithCredential("appapi0000000001", "App API", "httpHeaderAuth",
        new Dictionary<string, object> { ["name"] = "X-Api-Key", ["value"] = ReferenceExpression.Create($"{apiKey}") });
```

Der Hook beantwortet `GET /rest/login` des Editors ohne n8n-Sitzung: er fragt `verifyUrl` (etwa
`/oauth2/auth` von oauth2-proxy) mit den Cookies des Browsers und meldet bei 2xx über n8ns eigenes
`POST /rest/login` mit der `browser-id` des Browsers an. Ohne Sitzung des Proxys wird niemand angemeldet.
„Abmelden“ in n8n führt zu `signOutUrl` statt zu einer sofortigen neuen Anmeldung. Webhooks, Formulare
und der MCP-Trigger müssen am Proxy ohne Anmeldung durch (`N8nAutoLoginExtensions.ExternalPathPatterns`).
Importierte Workflows mit `"active": true` werden nach dem Import veröffentlicht. Datenbankpasswort, Verschlüsselungsschlüssel, Redis-Passwort und
Hash des Besitzers bekommt n8n als Dateien (`*_FILE`), die Variablen sind vor dem Start weg, `$env` zeigt also kein Geheimnis. `WithDatabaseRole(password)`
gibt n8n eine eigene Postgres-Rolle, der nur seine Datenbank gehört; der Startbefehl legt sie mit dem Admin des Servers an, dessen Zugangsdaten danach weg
sind. Eine Anmeldung, die n8ns Grenze von fünf pro Minute und E-Mail ablehnt, wartet und versucht es erneut. Das Image ist auf
`n8nio/n8n:3.4.3` festgelegt.

## API-Schlüssel des Besitzers

`WithOwnerApiKey(key, label, scopes)` gibt einem Dienst des AppHosts einen Schlüssel für n8ns öffentliche API (`/api/v1`, Header
`X-N8N-API-KEY`), der als Besitzer handelt, nur mit den genannten Scopes: der Dienst bekommt denselben Wert als Konfiguration und kann zur
Laufzeit etwa Zugangsdaten schreiben. n8n stellt eigene Schlüssel nur auf seiner Einstellungsseite aus; dieser ist ein Wert des AppHosts mit
`N8nUserExtensions.ApiKeyPrefix` (`n8n_api_`, n8ns älteres Format, das n8n am Wert prüft) vorne. Ein n8n-External-Hook legt ihn an, sobald n8n
läuft (`n8n.ready`, nach dem Besitzer): bei jedem Start wird der Schlüssel dieses Labels ersetzt, mit genau diesen Scopes, im Run- und im Publish-Modus.

```csharp
var secret = builder.AddParameter("n8n-public-api-key", secret: true);
var key = ReferenceExpression.Create($"{N8nUserExtensions.ApiKeyPrefix}{secret}");

n8n.WithOwnerApiKey(key, "App services", "credential:create", "credential:update", "credential:delete");
api.WithEnvironment("N8n__Url", n8n.GetHttpEndpoint()).WithEnvironment("N8n__ApiKey", key);
```

Der Schlüssel landet nie in `$env` von n8n; `WithOwner` ist Voraussetzung.

## Ausführbares Beispiel

Im Repository liegt ein vollständiger, startbarer AppHost:

**[N8n.AppHost](https://github.com/fgilde/Nextended/tree/main/Tests/TestProjects/N8n.AppHost)**

```bash
git clone https://github.com/fgilde/Nextended.git
cd Nextended/Tests/TestProjects/N8n.AppHost
dotnet run
```

## Unterstützte Frameworks

- `net10.0` (Aspire 17 gibt es nur für .NET 10; die Nextended-Versionen auf Aspire 13 zielen auch auf `net8.0` und `net9.0`)

## Plattform

Cross-platform

## Abhängigkeiten

- Nextended.Aspire
- Aspire.Hosting.PostgreSQL

## Links

- 📦 [NuGet-Paket](https://www.nuget.org/packages/Nextended.Aspire.Hosting.N8n/)
- 📖 [Vollständige Referenz (englisch)](/projects/aspire-n8n)
- 🧑‍💻 [Quellcode](https://github.com/fgilde/Nextended/tree/main/Nextended.Aspire.Hosting.N8n)
- 📄 [Paket-README](https://github.com/fgilde/Nextended/blob/main/Nextended.Aspire.Hosting.N8n/README.md)
- 🐛 [Fehler melden](https://github.com/fgilde/Nextended/issues)

## Lizenz

MIT — siehe [LICENSE](https://github.com/fgilde/Nextended/blob/main/LICENSE).