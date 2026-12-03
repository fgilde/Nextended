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
Importierte Workflows mit `"active": true` werden nach dem Import veröffentlicht. Das Image ist auf
`n8nio/n8n:3.4.3` festgelegt.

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