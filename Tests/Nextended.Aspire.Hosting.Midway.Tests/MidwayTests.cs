using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Microsoft.Extensions.DependencyInjection;
using Midway.Client;
using Xunit;

namespace Nextended.Aspire.Hosting.Midway.Tests;

public class MidwayTests
{
    /// Stands in for a project: has service discovery, so WithReference(api) takes all its endpoints.
    private sealed class FakeServiceResource(string name) : Resource(name), IResourceWithServiceDiscovery, IResourceWithEnvironment, IResourceWithWaitSupport;

    private static IDistributedApplicationBuilder Builder(bool publish = false)
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = publish ? ["--operation", "publish", "--publisher", "manifest", "--output-path", "."] : [],
        });
        // Run mode's own BeforeStartEvent handlers check the DCP paths; nothing is started here.
        builder.Configuration["DcpPublisher:CliPath"] = "unused";
        builder.Configuration["DcpPublisher:DashboardPath"] = "unused";
        return builder;
    }

    private static IResourceBuilder<FakeServiceResource> Service(IDistributedApplicationBuilder builder, string name) =>
        builder.AddResource(new FakeServiceResource(name))
            .WithHttpEndpoint(port: 5000, name: "http")
            .WithHttpsEndpoint(port: 5001, name: "https");

    private static IResourceBuilder<ExecutableResource> Caller(IDistributedApplicationBuilder builder, string name) =>
        builder.AddExecutable(name, "dotnet", ".");

    /// Environment as the manifest would show it: endpoint references become {resource.bindings.endpoint.url}.
    private static async Task<Dictionary<string, string>> Env(IResource resource) =>
#pragma warning disable CS0618 // the manifest view is exactly what these tests want to read
        await ((IResourceWithEnvironment)resource).GetEnvironmentVariableValuesAsync(DistributedApplicationOperation.Publish);
#pragma warning restore CS0618

    /// Environment as the callbacks leave it while running, values unresolved.
    private static async Task<Dictionary<string, object>> RawEnv(IResource resource)
    {
        var context = new EnvironmentCallbackContext(
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), resource);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await annotation.Callback(context);
        return context.EnvironmentVariables;
    }

    private static async Task BeforeStart(IDistributedApplicationBuilder builder)
    {
        using var app = builder.Build();
        await app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));
    }

    private static List<Rule> Rules(Dictionary<string, string> env) =>
        JsonSerializer.Deserialize<List<Rule>>(env["MIDWAY_RULES"]!, MidwayJson.Options)!;

    [Fact]
    public void AddMidway_WithLatest_PullsOnEveryStart()
    {
        var midway = Builder().AddMidway(tag: "latest").Resource;

        Assert.Equal("latest", Assert.Single(midway.Annotations.OfType<ContainerImageAnnotation>()).Tag);
        Assert.Equal(ImagePullPolicy.Always, Assert.Single(midway.Annotations.OfType<ContainerImagePullPolicyAnnotation>()).ImagePullPolicy);
    }

    [Fact]
    public async Task AddMidway_CreatesContainer_WithImageEndpointVolumeAndTelemetry()
    {
        var midway = Builder().AddMidway().Resource;

        Assert.Equal("midway", midway.Name);
        var image = Assert.Single(midway.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("ghcr.io/fgilde/midway", image.Image);
        Assert.Equal("v0.1.0", image.Tag);
        Assert.Empty(midway.Annotations.OfType<ContainerImagePullPolicyAnnotation>());

        var http = Assert.Single(midway.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal(("http", 8080), (http.Name, http.TargetPort!.Value));

        var mount = Assert.Single(midway.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(("midway-data-midway", "/data"), (mount.Source, mount.Target));
        Assert.Single(midway.Annotations.OfType<HealthCheckAnnotation>());

        var env = await Env(midway);
        Assert.Equal("midway", env["MIDWAY_TITLE"]);
        Assert.Equal("/data", env["MIDWAY_DATA"]);
        Assert.True((await RawEnv(midway)).ContainsKey("OTEL_EXPORTER_OTLP_ENDPOINT"));
        Assert.False(env.ContainsKey("MIDWAY_RULES"));
        Assert.False(env.ContainsKey("MIDWAY_API_KEY"));
    }

    [Fact]
    public void Commands_PauseResumeAndClear_AreOnTheResource()
    {
        var names = Builder().AddMidway().Resource.Annotations.OfType<ResourceCommandAnnotation>().Select(c => c.Name).ToList();
        Assert.Contains("midway-pause-all", names);
        Assert.Contains("midway-resume-all", names);
        Assert.Contains("midway-clear", names);
    }

    [Fact]
    public void Publishing_HasNoVolumeAndNoCommands()
    {
        var midway = Builder(publish: true).AddMidway().Resource;
        Assert.Empty(midway.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Empty(midway.Annotations.OfType<ResourceCommandAnnotation>());
    }

    [Fact]
    public void Publishing_KeepsEveryListenerInside_AndTakesAVolumeWhenAskedFor()
    {
        var midway = Builder(publish: true).AddMidway()
            .WithForwardListener(decryptHttps: true)
            .WithCaptureListener("webhooks")
            .WithDataVolume("shop-midway-data");

        var endpoints = midway.Resource.Annotations.OfType<EndpointAnnotation>().ToList();
        Assert.Equal(["http", MidwayResource.OutboundRouteName, "webhooks"], endpoints.Select(e => e.Name));
        Assert.All(endpoints, e => Assert.False(e.IsExternal));
        var volume = Assert.Single(midway.Resource.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(("shop-midway-data", "/data"), (volume.Source, volume.Target));
    }

    [Fact]
    public async Task ProxiedReference_PointsServiceDiscoveryAtMidway_AndDropsHttps()
    {
        var builder = Builder();
        var api = Service(builder, "api");
        var fe = Caller(builder, "fe").WithProxiedReference(api);

        var midway = builder.Resources.OfType<MidwayResource>().Single();
        var feEnv = await Env(fe.Resource);

        Assert.Equal("{midway.bindings.api.url}", feEnv["services__api__http__0"]);
        Assert.Equal("{midway.bindings.api.url}", feEnv["API_HTTP"]);
        Assert.DoesNotContain(feEnv.Keys, k => k.StartsWith("services__api__https", StringComparison.Ordinal));
        Assert.False(feEnv.ContainsKey("API_HTTPS"));

        var route = Assert.Single(midway.Routes);
        Assert.Equal(("api", ListenerModes.Reverse, 9000), (route.Name, route.Mode, route.Port));
        var endpoint = Assert.Single(midway.Annotations.OfType<EndpointAnnotation>(), e => e.Name == "api");
        Assert.Equal(9000, endpoint.TargetPort);

        var env = await Env(midway);
        Assert.Equal("{api.bindings.http.url}", env["Midway__Routes__api__Target"]);
        Assert.Equal("9000", env["Midway__Routes__api__Port"]);
        Assert.Equal("reverse", env["Midway__Routes__api__Mode"]);

        Assert.Contains(fe.Resource.Annotations.OfType<WaitAnnotation>(), w => w.Resource == midway);
        Assert.Contains(fe.Resource.Annotations.OfType<ResourceRelationshipAnnotation>(), r => r.Resource == midway);
        Assert.Contains(midway.Annotations.OfType<ResourceRelationshipAnnotation>(), r => r.Resource == api.Resource);
    }

    [Fact]
    public async Task ProxiedReference_FromAContainer_UsesTheContainerNetwork()
    {
        var builder = Builder();
        var api = Service(builder, "api");
        var worker = builder.AddContainer("worker", "busybox").WithProxiedReference(api);

        var value = Assert.IsType<EndpointReference>((await RawEnv(worker.Resource))["services__api__http__0"]);
        Assert.IsType<MidwayResource>(value.Resource);
        Assert.Equal(KnownNetworkIdentifiers.DefaultAspireContainerNetwork, value.ContextNetworkID);

        var target = Assert.IsType<EndpointReference>((await RawEnv(builder.Resources.OfType<MidwayResource>().Single()))["Midway__Routes__api__Target"]);
        Assert.Equal(KnownNetworkIdentifiers.DefaultAspireContainerNetwork, target.ContextNetworkID);
    }

    [Fact]
    public async Task WithReference_WithMidway_IsTheSameAsWithProxiedReference_AndPlainContainersWork()
    {
        var builder = Builder();
        var midway = builder.AddMidway("proxy");
        var web = builder.AddContainer("web", "nginx").WithHttpEndpoint(targetPort: 80, name: "http");
        var fe = Caller(builder, "fe").WithReference(web, midway);

        Assert.Equal("{proxy.bindings.web.url}", (await Env(fe.Resource))["services__web__http__0"]);
    }

    [Fact]
    public async Task SameTarget_TwoCallers_OneRoute_NextTargetNextPort()
    {
        var builder = Builder();
        var api = Service(builder, "api");
        var orders = Service(builder, "orders");
        var midway = builder.AddMidway();
        Caller(builder, "a").WithProxiedReference(api, midway).WithProxiedReference(orders, midway);
        Caller(builder, "b").WithProxiedReference(api, midway);

        Assert.Equal([("api", 9000), ("orders", 9001)], midway.Resource.Routes.Select(r => (r.Name, r.Port)));
        Assert.Equal("{midway.bindings.api.url}", (await Env(builder.Resources.Single(r => r.Name == "b")))["services__api__http__0"]);
    }

    [Fact]
    public async Task DebugProxy_CatchesCallersAddedBeforeAndAfter_AtStart()
    {
        var builder = Builder();
        var api = Service(builder, "api");
        var early = Caller(builder, "early").WithReference(api);
        api.WithDebugProxy();
        var late = Caller(builder, "late").WithReference(api);
        var other = Caller(builder, "other");

        await BeforeStart(builder);

        Assert.Equal("{midway.bindings.api.url}", (await Env(early.Resource))["services__api__http__0"]);
        Assert.Equal("{midway.bindings.api.url}", (await Env(late.Resource))["services__api__http__0"]);
        Assert.Empty(await Env(other.Resource));
    }

    [Fact]
    public async Task ProxyAll_RoutesEveryHttpReference_ButHonoursTheFilter()
    {
        var builder = Builder();
        var api = Service(builder, "api");
        var auth = Service(builder, "auth");
        var fe = Caller(builder, "fe").WithReference(api).WithReference(auth);
        var midway = builder.ProxyAllReferences(filter: (_, target) => target.Name != "auth");

        await BeforeStart(builder);

        var env = await Env(fe.Resource);
        Assert.Equal("{midway.bindings.api.url}", env["services__api__http__0"]);
        Assert.Equal("{auth.bindings.https.url}", env["services__auth__https__0"]);
        Assert.Equal(["api"], midway.Resource.Routes.Select(r => r.Name));
    }

    [Fact]
    public async Task Intercept_ExternalService_GoesThroughMidway()
    {
        var builder = Builder();
        var midway = builder.AddMidway();
        var stripe = midway.Intercept("https://api.stripe.example/v1/", "stripe");
        var api = Caller(builder, "api").WithReference(stripe);

        await BeforeStart(builder);

        var env = await Env(api.Resource);
        Assert.Equal("{midway.bindings.stripe.url}", env["services__stripe__http__0"]);
        Assert.Equal("{midway.bindings.stripe.url}", env["STRIPE"]);
        Assert.False(env.ContainsKey("services__stripe__https__0"));
        Assert.Equal("https://api.stripe.example/v1/", (await Env(midway.Resource))["Midway__Routes__stripe__Target"]);
    }

    [Fact]
    public void MissingHttpEndpoint_FailsClearly()
    {
        var builder = Builder();
        var redis = builder.AddContainer("cache", "redis").WithEndpoint(targetPort: 6379, name: "tcp", scheme: "tcp");
        var error = Assert.Throws<DistributedApplicationException>(() => redis.WithDebugProxy());
        Assert.Contains("no http or https endpoint", error.Message);
    }

    [Fact]
    public void RouteNameClash_FailsClearly()
    {
        var builder = Builder();
        var midway = builder.AddMidway().WithCaptureListener("api");
        Assert.Throws<InvalidOperationException>(() => Service(builder, "api").WithDebugProxy(midway));
    }

    [Fact]
    public async Task Rules_AreSerializedInOrder_AsConfigRules()
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, """[{ "name": "from file", "when": "status>=500", "actions": [{ "type": "tag", "label": "boom" }] }]""");
        try
        {
            var builder = Builder();
            var api = Service(builder, "api");
            var midway = builder.AddMidway()
                .WithRule(Rule.Matching("POST /orders/**").Named("slow orders").Delay(500).Tag("slow"))
                .WithRulesFromFile(file)
                .WithMockJson("GET /prices/**", new { price = 42 })
                .WithLatency(api, TimeSpan.FromSeconds(2))
                .WithFailure("GET /flaky", 503)
                .WithBreakpoint("POST /pay", BreakOn.Both)
                .WithRule("GET /x", r => r.SetHeader("X-Test", "1"), name: "header");
            api.WithDebugProxy(midway);

            var rules = Rules(await Env(midway.Resource));

            Assert.Equal(["slow orders", "from file", "mock GET /prices/**", "latency api", "fail GET /flaky", "break POST /pay", "header"], rules.Select(r => r.Name));
            Assert.All(rules, r => Assert.Equal("config", r.Source));
            Assert.Equal(500, rules[0].Actions[0].Ms);
            Assert.Equal("{\"price\":42}", rules[2].Actions[0].Body);
            Assert.Equal("listener=\"api\"", rules[3].When);
            Assert.True(global::Midway.Client.Expressions.MidwayExpression.Parse(rules[3].When).Ok);
            Assert.Equal(2000, rules[3].Actions[0].Ms);
            Assert.Equal(503, rules[4].Actions[0].Status);
            Assert.Equal(BreakOn.Both, rules[5].Actions[0].On);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void InvalidRuleCondition_FailsInTheAppHost()
    {
        var error = Assert.Throws<ArgumentException>(() => Builder().AddMidway().WithRule(Rule.Matching("status >= (").Mock(200)));
        Assert.Contains("not a valid Midway expression", error.Message);
    }

    [Fact]
    public async Task Settings_BecomeEnvironment()
    {
        var midway = Builder().AddMidway()
            .WithBreakAll()
            .WithMaxExchanges(100)
            .WithMaxBodySize(1024)
            .WithBreakpointTimeout(TimeSpan.FromSeconds(30))
            .WithRecording(false)
            .WithUpstreamCertificateValidation()
            .WithTitle("Shop traffic");

        var env = await Env(midway.Resource);
        Assert.Equal("true", env["Midway__Settings__BreakAll"]);
        Assert.Equal("100", env["Midway__Settings__MaxExchanges"]);
        Assert.Equal("1024", env["Midway__Settings__MaxBodyBytes"]);
        Assert.Equal("30", env["Midway__Settings__BreakpointTimeoutSeconds"]);
        Assert.Equal("false", env["Midway__Settings__Recording"]);
        Assert.Equal("false", env["Midway__Settings__IgnoreUpstreamCertificateErrors"]);
        Assert.Equal("Shop traffic", env["MIDWAY_TITLE"]);
    }

    [Fact]
    public async Task OutboundProxy_SetsProxyVariables_AndTheForwardListener()
    {
        var builder = Builder();
        var api = Caller(builder, "api").WithOutboundProxy(decryptHttps: true, noProxy: ".corp.example");
        var worker = builder.AddContainer("worker", "busybox").WithOutboundProxy();

        var midway = builder.Resources.OfType<MidwayResource>().Single();
        var route = Assert.Single(midway.Routes);
        Assert.Equal(("outbound", ListenerModes.Forward, true), (route.Name, route.Mode, route.DecryptHttps));

        var env = await Env(api.Resource);
        Assert.Equal("{midway.bindings.outbound.url}", env["HTTP_PROXY"]);
        Assert.Equal("{midway.bindings.outbound.url}", env["HTTPS_PROXY"]);
        Assert.False(env.ContainsKey("http_proxy"));
        var bypass = env["NO_PROXY"]!.Split(',');
        Assert.Contains("localhost", bypass);
        Assert.Contains("worker", bypass);
        Assert.Contains(".corp.example", bypass);

        Assert.Equal("{midway.bindings.outbound.url}", (await Env(worker.Resource))["https_proxy"]);

        var midwayEnv = await Env(midway);
        Assert.Equal("forward", midwayEnv["Midway__Routes__outbound__Mode"]);
        Assert.Equal("true", midwayEnv["Midway__Routes__outbound__DecryptHttps"]);
    }

    [Fact]
    public async Task CaptureListener_AnswersItself_AndCanBeReferenced()
    {
        var builder = Builder();
        var midway = builder.AddMidway().WithCaptureListener("webhooks", status: 202, body: "accepted", contentType: "text/plain");
        var api = Caller(builder, "api").WithCaptureReference(midway, "webhooks");

        var env = await Env(midway.Resource);
        Assert.Equal("capture", env["Midway__Routes__webhooks__Mode"]);
        Assert.Equal("202", env["Midway__Routes__webhooks__Response__Status"]);
        Assert.Equal("accepted", env["Midway__Routes__webhooks__Response__Body"]);
        Assert.Equal("text/plain", env["Midway__Routes__webhooks__Response__ContentType"]);
        Assert.False(env.ContainsKey("Midway__Routes__webhooks__Target"));

        var apiEnv = await Env(api.Resource);
        Assert.Equal("{midway.bindings.webhooks.url}", apiEnv["services__webhooks__http__0"]);
        Assert.Equal("{midway.bindings.webhooks.url}", apiEnv["WEBHOOKS_HTTP"]);
    }

    [Fact]
    public async Task OneLogin_UsesTheSingleAccountVariables()
    {
        var env = await RawEnv(Builder().AddMidway().WithLogin("admin", "secret").Resource);
        Assert.Equal("admin", env["MIDWAY_USER"]);
        Assert.Equal("secret", env["MIDWAY_PASSWORD"]);
        Assert.False(env.ContainsKey("MIDWAY_USERS"));
    }

    [Fact]
    public async Task SeveralUsers_UseMidwayUsers_AndParametersStayReferences()
    {
        var builder = Builder();
        var password = builder.AddParameter("viewer-password", secret: true);
        var midway = builder.AddMidway()
            .WithLogin("admin", "secret")
            .WithUser("ed", "pw", MidwayRoles.Editor)
            .WithUser("vic", password);

        var users = Assert.IsType<ReferenceExpression>((await RawEnv(midway.Resource))["MIDWAY_USERS"]);
        Assert.Equal("admin:admin:secret;ed:editor:pw;vic:viewer:{viewer-password.value}", users.ValueExpression);
        Assert.Throws<ArgumentOutOfRangeException>(() => midway.WithUser("x", "y", "owner"));
    }

    [Fact]
    public async Task SingleSignOn_WritesTheOidcVariables()
    {
        var builder = Builder();
        var secret = builder.AddParameter("oidc-secret", secret: true);
        var midway = builder.AddMidway()
            .WithSingleSignOn("http://localhost:8181/realms/dev", "midway", secret, "Sign in with Keycloak", "openid", "profile", "groups")
            .WithSignInRoles(admins: ["midway-admins"], editors: ["dev@example.com"], defaultRole: MidwayRoles.None)
            .WithSignInCallbackPath("signin-keycloak")
            .WithRequireAuth();

        var env = await Env(midway.Resource);
        Assert.Equal("http://localhost:8181/realms/dev", env["MIDWAY_OIDC_AUTHORITY"]);
        Assert.Equal("midway", env["MIDWAY_OIDC_CLIENT_ID"]);
        Assert.Equal("{oidc-secret.value}", env["MIDWAY_OIDC_CLIENT_SECRET"]);
        Assert.Equal("Sign in with Keycloak", env["MIDWAY_OIDC_LABEL"]);
        Assert.Equal("openid profile groups", env["MIDWAY_OIDC_SCOPES"]);
        Assert.Equal("false", env["MIDWAY_OIDC_REQUIRE_HTTPS"]);
        Assert.Equal("midway-admins", env["MIDWAY_OIDC_ADMINS"]);
        Assert.Equal("dev@example.com", env["MIDWAY_OIDC_EDITORS"]);
        Assert.Equal("none", env["MIDWAY_OIDC_DEFAULT_ROLE"]);
        Assert.Equal("/signin-keycloak", env["MIDWAY_OIDC_CALLBACK_PATH"]);
        Assert.Equal("true", env["MIDWAY_REQUIRE_AUTH"]);
        Assert.Equal("http://localhost:8181/realms/dev", midway.Resource.SignInAuthority);
    }

    [Fact]
    public async Task ApiKey_IsGeneratedForALoginWhileRunning_AndAGivenOneWins()
    {
        var open = Builder().AddMidway("open");
        Assert.False((await RawEnv(open.Resource)).ContainsKey("MIDWAY_API_KEY"));

        var guarded = Builder().AddMidway("guarded").WithLogin("admin", "secret");
        var first = Assert.IsType<string>((await RawEnv(guarded.Resource))["MIDWAY_API_KEY"]);
        Assert.Equal(48, first.Length);
        Assert.Equal(first, (await RawEnv(guarded.Resource))["MIDWAY_API_KEY"]);

        // Never invented into a manifest.
        Assert.False((await Env(guarded.Resource)).ContainsKey("MIDWAY_API_KEY"));

        var keyed = Builder().AddMidway("keyed").WithLogin("admin", "secret").WithApiKey("given");
        Assert.Equal("given", (await RawEnv(keyed.Resource))["MIDWAY_API_KEY"]);
        Assert.True(keyed.Resource.RequiresSignIn);
    }

    [Fact]
    public async Task LocalBuild_DropsThePullPolicy_AtStart()
    {
        var builder = Builder();
        var context = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(context.FullName, "Dockerfile"), "FROM scratch");
            var midway = builder.AddMidway().WithDockerfile(context.FullName);
            Assert.Single(midway.Resource.Annotations.OfType<DockerfileBuildAnnotation>());

            await BeforeStart(builder);

            Assert.Empty(midway.Resource.Annotations.OfType<ContainerImagePullPolicyAnnotation>());
        }
        finally
        {
            context.Delete(recursive: true);
        }
    }

    [Fact]
    public void AttachCalls_ShareOneMidwayPerName()
    {
        var builder = Builder();
        Service(builder, "a").WithDebugProxy();
        Caller(builder, "c").WithOutboundProxy();
        Service(builder, "b").WithDebugProxy();

        var midway = Assert.Single(builder.Resources.OfType<MidwayResource>());
        Assert.Equal(["a", "outbound", "b"], midway.Routes.Select(r => r.Name));
    }
}
