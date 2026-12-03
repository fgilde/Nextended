using Midway.Client;
using Nextended.Aspire.Hosting.Midway;

// Test/demo AppHost for Nextended.Aspire.Hosting.Midway: a frontend calls an API through Midway, the API calls an
// external service through Midway, posts webhooks into a capture listener and sends everything else it calls out
// through Midway's forward proxy. Open the "midway" URL in the dashboard, then the frontend's.
var builder = DistributedApplication.CreateBuilder(args);

var midway = builder.AddMidway()
    .WithMockJson("GET /prices/**", new { sku = "demo", price = 9.99m, currency = "EUR", mocked = true })
    .WithLatency("GET /orders/slow", TimeSpan.FromSeconds(2))
    .WithRule(Rule.Matching("status>=500").Named("errors").Tag("error", "#e03131"))
    .WithCaptureListener("webhooks", status: 202);

// Until ghcr.io/fgilde/midway is published: build the image from the Midway repository next to this one.
var midwayRepository = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "..", "..", "Midway"));
if (File.Exists(Path.Combine(midwayRepository, "Dockerfile")))
    midway.WithDockerfile(midwayRepository);

// `dotnet run --launch-profile login`: Midway asks for admin / admin. The app host still gets in (dashboard
// commands, tests): it makes up an API key for the run.
if (builder.Configuration["SAMPLE_SIGN_IN"] == "login")
    midway.WithLogin("admin", "admin");

// An external API, intercepted: the API calls http://httpbin, which is Midway's route to https://httpbin.org.
var httpbin = midway.Intercept("https://httpbin.org/", "httpbin");

var api = builder.AddDotnetProject("api", "../Midway.SampleApi/Midway.SampleApi.csproj")
    .WithReference(httpbin)
    .WithCaptureReference(midway, "webhooks")
    .WithOutboundProxy(midway);

builder.AddDotnetProject("frontend", "../Midway.SampleFrontend/Midway.SampleFrontend.csproj")
    .WithProxiedReference(api, midway)
    .WithExternalHttpEndpoints();

builder.Build().Run();
