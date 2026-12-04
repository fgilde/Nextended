using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Midway.Client;

namespace Nextended.Aspire.Hosting.Midway;

/// <summary>
/// Fluent API for running Midway inside your Aspire stack: add it with <see cref="AddMidway"/>,
/// configure it here, and put it between services with the calls in
/// <see cref="MidwayProxyExtensions"/>.
/// </summary>
public static class MidwayBuilderExtensions
{
    /// <summary>
    /// Adds Midway as a container: UI and API on the <c>http</c> endpoint, a named volume for the
    /// rules, listeners, settings and CA a user creates in the UI, its own traces sent to the Aspire
    /// dashboard, and dashboard commands to pause, resume and clear.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="name">Resource name (default <c>midway</c>). The attach-style calls share one instance per name.</param>
    /// <param name="port">Optional fixed host port for the UI (default: auto-assigned).</param>
    /// <param name="image">Override the container image (default <c>ghcr.io/fgilde/midway</c>).</param>
    /// <param name="tag">Override the image tag (default <see cref="MidwayResource.DefaultTag"/>; <c>latest</c> is pulled on every start).</param>
    /// <remarks>
    /// To run a change of Midway itself, build the image from a checkout of the Midway repository:
    /// <c>builder.AddMidway().WithDockerfile(@"..\..\Midway")</c>.
    /// </remarks>
    public static IResourceBuilder<MidwayResource> AddMidway(
        this IDistributedApplicationBuilder builder,
        string name = MidwayResource.DefaultResourceName,
        int? port = null,
        string? image = null,
        string? tag = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var resource = new MidwayResource(name) { Title = name };
        var pullAlways = new ContainerImagePullPolicyAnnotation { ImagePullPolicy = ImagePullPolicy.Always };

        tag ??= MidwayResource.DefaultTag;
        var midway = builder.AddResource(resource)
            .WithImage(image ?? MidwayResource.DefaultImage, tag)
            .WithHttpEndpoint(port: port, targetPort: MidwayResource.DefaultTargetPort, name: MidwayResource.HttpEndpointName)
            .WithUrlForEndpoint(MidwayResource.HttpEndpointName, url => url.DisplayText = "Midway")
            .WithEnvironment("ASPNETCORE_URLS", $"http://+:{MidwayResource.DefaultTargetPort.ToString(CultureInfo.InvariantCulture)}")
            .WithEnvironment("MIDWAY_DATA", "/data")
            .WithEnvironment("MIDWAY_TITLE", name)
            .WithEnvironment(context => WriteEnvironment(resource, context))
            .WithHttpHealthCheck("/api/health", endpointName: MidwayResource.HttpEndpointName)
            .WithOtlpExporter();

        // a moving tag is pulled again, a release tag stays as it is
        if (tag == "latest")
            midway.WithAnnotation(pullAlways);

        if (builder.ExecutionContext.IsRunMode)
        {
            midway.WithVolume($"midway-data-{name}", "/data");

            // The UI links trace ids to the dashboard; the browser opens them, so the URL is the one
            // the app host serves the dashboard on, not one the container could reach.
            if (DashboardUrl(builder.Configuration["ASPNETCORE_URLS"]) is { } dashboard)
                midway.WithEnvironment("MIDWAY_DASHBOARD_URL", dashboard);

            AddCommands(midway);
        }

        builder.Eventing.Subscribe<BeforeStartEvent>((@event, _) =>
        {
            // A locally built image is not in any registry, so "always pull" would fail on it.
            if (resource.Annotations.OfType<DockerfileBuildAnnotation>().Any())
                resource.Annotations.Remove(pullAlways);

            MidwayProxyExtensions.Prepare(builder, resource, @event.Model);
            WarnAboutOpenPublish(builder, resource);
            return Task.CompletedTask;
        });

        return midway;
    }

    /// <summary>The first URL of the app host's <c>ASPNETCORE_URLS</c>, https preferred.</summary>
    private static string? DashboardUrl(string? urls)
    {
        var all = (urls ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .ToList();
        return (all.FirstOrDefault(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault())
            ?.TrimEnd('/');
    }

    /// <summary>
    /// Midway records everything that passes through it, bodies included. Published with an external
    /// endpoint and nothing asking who is calling, anyone who finds the URL reads it all. Nothing
    /// here blocks the deploy — but it must not happen quietly.
    /// </summary>
    private static void WarnAboutOpenPublish(IDistributedApplicationBuilder builder, MidwayResource resource)
    {
        if (!builder.ExecutionContext.IsPublishMode) return;

        var isExternal = resource.Annotations.OfType<EndpointAnnotation>().Any(endpoint => endpoint.IsExternal);
        if (isExternal && !resource.RequiresSignIn)
            Console.Error.WriteLine(
                $"Midway '{resource.Name}' is published with an external endpoint and neither a login nor an " +
                "API key. Anyone who finds the URL can read every recorded request and change the rules — add " +
                "WithLogin(user, password), WithSingleSignOn(...) or WithApiKey(...).");
    }

    /// <summary>Writes routes, rules, the API key and the accounts — once, from the whole configuration.</summary>
    private static void WriteEnvironment(MidwayResource resource, EnvironmentCallbackContext context)
    {
        var variables = context.EnvironmentVariables;

        foreach (var route in resource.RouteList)
        {
            var prefix = $"Midway__Routes__{route.Name}__";
            variables[prefix + "Mode"] = route.Mode;
            variables[prefix + "Port"] = route.Port.ToString(CultureInfo.InvariantCulture);

            if (MidwayProxyExtensions.TargetValue(resource, route) is { } target)
                variables[prefix + "Target"] = target;

            if (route.Mode == ListenerModes.Forward)
                variables[prefix + "DecryptHttps"] = route.DecryptHttps ? "true" : "false";

            if (route.Response is { } response)
            {
                variables[prefix + "Response__Status"] = response.Status.ToString(CultureInfo.InvariantCulture);
                variables[prefix + "Response__ContentType"] = response.ContentType;
                variables[prefix + "Response__Body"] = response.Body;
            }
        }

        if (resource.RuleSources.Count > 0)
            variables["MIDWAY_RULES"] = JsonSerializer.Serialize(CollectRules(resource), MidwayJson.Options);

        if (resource.EffectiveApiKey(context.ExecutionContext.IsRunMode) is { } key)
            variables["MIDWAY_API_KEY"] = key;

        MidwaySignInExtensions.WriteAccounts(resource, variables);
    }

    /// <summary>Code rules and rule files, in the order they were added.</summary>
    internal static List<Rule> CollectRules(MidwayResource resource)
    {
        var rules = new List<Rule>();

        foreach (var (rule, file) in resource.RuleSources)
        {
            if (rule is not null)
            {
                rules.Add(rule);
                continue;
            }

            if (!File.Exists(file))
                throw new DistributedApplicationException(
                    $"Midway '{resource.Name}': the rules file '{file}' does not exist.");

            List<Rule>? fromFile;
            try
            {
                fromFile = JsonSerializer.Deserialize<List<Rule>>(File.ReadAllText(file), MidwayJson.Options);
            }
            catch (JsonException e)
            {
                throw new DistributedApplicationException(
                    $"Midway '{resource.Name}': the rules file '{file}' is not a JSON array of rules: {e.Message}", e);
            }

            foreach (var loaded in fromFile ?? [])
            {
                loaded.Source = "config";
                rules.Add(loaded);
            }
        }

        return rules;
    }

    // ---- commands ------------------------------------------------------------------------------

    private static void AddCommands(IResourceBuilder<MidwayResource> midway)
    {
        var resource = midway.Resource;

        midway.WithHttpCommand("/api/settings", "Pause all requests", MidwayResource.HttpEndpointName, "midway-pause-all",
            new HttpCommandOptions
            {
                Method = HttpMethod.Put,
                IconName = "Pause",
                Description = "Turns on 'break all': every new request stops at a breakpoint until you continue it in Midway.",
                PrepareRequest = context => PrepareSettings(resource, context, breakAll: true),
            });

        midway.WithHttpCommand("/api/paused/resume-all", "Resume all requests", MidwayResource.HttpEndpointName, "midway-resume-all",
            new HttpCommandOptions
            {
                Method = HttpMethod.Post,
                IconName = "Play",
                Description = "Turns 'break all' off and lets every paused request continue unchanged.",
                PrepareRequest = async context =>
                {
                    // Off first, so nothing new stops between the two calls.
                    await UpdateSettingsAsync(resource, context, breakAll: false).ConfigureAwait(false);
                    await AuthorizeAsync(resource, context.Request, context.CancellationToken).ConfigureAwait(false);
                },
            });

        midway.WithHttpCommand("/api/exchanges", "Clear recording", MidwayResource.HttpEndpointName, "midway-clear",
            new HttpCommandOptions
            {
                Method = HttpMethod.Delete,
                IconName = "Delete",
                Description = "Deletes every recorded exchange.",
                ConfirmationMessage = "Delete every exchange Midway has recorded?",
                PrepareRequest = context => AuthorizeAsync(resource, context.Request, context.CancellationToken),
            });
    }

    /// <summary>PUT /api/settings replaces all settings, so the body is the current ones with one change.</summary>
    private static async Task PrepareSettings(MidwayResource resource, HttpCommandRequestContext context, bool breakAll)
    {
        var settings = await GetSettingsAsync(resource, context).ConfigureAwait(false);
        settings.BreakAll = breakAll;
        context.Request.Content = JsonContent.Create(settings, options: MidwayJson.Options);
        await AuthorizeAsync(resource, context.Request, context.CancellationToken).ConfigureAwait(false);
    }

    private static async Task UpdateSettingsAsync(MidwayResource resource, HttpCommandRequestContext context, bool breakAll)
    {
        var settings = await GetSettingsAsync(resource, context).ConfigureAwait(false);
        settings.BreakAll = breakAll;

        using var request = new HttpRequestMessage(HttpMethod.Put, SettingsUri(context))
        {
            Content = JsonContent.Create(settings, options: MidwayJson.Options),
        };
        await AuthorizeAsync(resource, request, context.CancellationToken).ConfigureAwait(false);
        using var response = await context.HttpClient.SendAsync(request, context.CancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<Settings> GetSettingsAsync(MidwayResource resource, HttpCommandRequestContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SettingsUri(context));
        await AuthorizeAsync(resource, request, context.CancellationToken).ConfigureAwait(false);
        using var response = await context.HttpClient.SendAsync(request, context.CancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Settings>(MidwayJson.Options, context.CancellationToken).ConfigureAwait(false)
               ?? new Settings();
    }

    private static Uri SettingsUri(HttpCommandRequestContext context) => new(new Uri(context.Endpoint.Url), "/api/settings");

    private static async Task AuthorizeAsync(MidwayResource resource, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (await ResolveApiKeyAsync(resource, isRunMode: true, cancellationToken).ConfigureAwait(false) is { } key)
            request.Headers.TryAddWithoutValidation("X-Midway-Key", key);
    }

    /// <summary>The API key the app host uses, as plain text, or null when Midway has none.</summary>
    internal static async Task<string?> ResolveApiKeyAsync(MidwayResource resource, bool isRunMode, CancellationToken cancellationToken) =>
        resource.EffectiveApiKey(isRunMode) switch
        {
            string key => key,
            ParameterResource parameter => await parameter.GetValueAsync(cancellationToken).ConfigureAwait(false),
            _ => null,
        };

    // ---- appearance & storage ------------------------------------------------------------------

    /// <summary>Sets the name Midway shows in its header. Without this it uses the resource name.</summary>
    public static IResourceBuilder<MidwayResource> WithTitle(this IResourceBuilder<MidwayResource> builder, string? title)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Resource.Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        return builder.WithEnvironment("MIDWAY_TITLE", builder.Resource.Title ?? "");
    }

    /// <summary>Replaces the default data volume with one of your own name, or an anonymous one.</summary>
    public static IResourceBuilder<MidwayResource> WithDataVolume(this IResourceBuilder<MidwayResource> builder, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithoutDefaultDataVolume().WithVolume(name!, "/data");
    }

    /// <summary>Keeps rules, listeners, settings and the CA in a folder on your machine instead of a volume.</summary>
    public static IResourceBuilder<MidwayResource> WithDataBindMount(this IResourceBuilder<MidwayResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return builder.WithoutDefaultDataVolume().WithBindMount(path, "/data");
    }

    private static IResourceBuilder<MidwayResource> WithoutDefaultDataVolume(this IResourceBuilder<MidwayResource> builder)
    {
        foreach (var mount in builder.Resource.Annotations.OfType<ContainerMountAnnotation>().Where(m => m.Target == "/data").ToList())
            builder.Resource.Annotations.Remove(mount);
        return builder;
    }

    // ---- settings ------------------------------------------------------------------------------

    /// <summary>Pauses every request at a breakpoint from the start (Midway's "break all").</summary>
    public static IResourceBuilder<MidwayResource> WithBreakAll(this IResourceBuilder<MidwayResource> builder, bool breakAll = true) =>
        builder.WithSetting(nameof(Settings.BreakAll), breakAll ? "true" : "false");

    /// <summary>How many exchanges Midway keeps in memory; the oldest go first (default 5000).</summary>
    public static IResourceBuilder<MidwayResource> WithMaxExchanges(this IResourceBuilder<MidwayResource> builder, int maxExchanges)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExchanges);
        return builder.WithSetting(nameof(Settings.MaxExchanges), maxExchanges.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>How many bytes of each body are stored (default 2 MiB). Bodies are always forwarded in full.</summary>
    public static IResourceBuilder<MidwayResource> WithMaxBodySize(this IResourceBuilder<MidwayResource> builder, int bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return builder.WithSetting(nameof(Settings.MaxBodyBytes), bytes.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// How long a paused exchange waits before it continues unchanged (default two minutes).
    /// <see cref="TimeSpan.Zero"/> waits forever — mind the caller's own timeout.
    /// </summary>
    public static IResourceBuilder<MidwayResource> WithBreakpointTimeout(this IResourceBuilder<MidwayResource> builder, TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "the timeout cannot be negative");
        return builder.WithSetting(nameof(Settings.BreakpointTimeoutSeconds),
            ((int)Math.Ceiling(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Whether Midway stores exchanges. <c>false</c> still proxies (and runs rules) but records nothing.</summary>
    public static IResourceBuilder<MidwayResource> WithRecording(this IResourceBuilder<MidwayResource> builder, bool recording = true) =>
        builder.WithSetting(nameof(Settings.Recording), recording ? "true" : "false");

    /// <summary>
    /// Makes Midway check upstream certificates. By default it accepts any — development
    /// certificates are the normal case behind an app host.
    /// </summary>
    public static IResourceBuilder<MidwayResource> WithUpstreamCertificateValidation(this IResourceBuilder<MidwayResource> builder, bool validate = true) =>
        builder.WithSetting(nameof(Settings.IgnoreUpstreamCertificateErrors), validate ? "false" : "true");

    private static IResourceBuilder<MidwayResource> WithSetting(this IResourceBuilder<MidwayResource> builder, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithEnvironment($"Midway__Settings__{name}", value);
    }

    // ---- rules ---------------------------------------------------------------------------------

    /// <summary>
    /// Adds a rule built with Midway.Client's fluent <see cref="Rule"/>:
    /// <c>WithRule(Rule.Matching("POST /orders/**").Delay(500).Tag("slow"))</c>. Rules run in the
    /// order they were added; Midway shows them as <c>config</c> rules and recreates them on every start.
    /// </summary>
    /// <exception cref="ArgumentException">The rule's condition is not a valid Midway expression.</exception>
    public static IResourceBuilder<MidwayResource> WithRule(this IResourceBuilder<MidwayResource> builder, Rule rule)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(rule);

        // A typo in a condition fails here, in the app host, rather than as a rule that never matches.
        var parsed = global::Midway.Client.Expressions.MidwayExpression.Parse(rule.When);
        if (!parsed.Ok)
            throw new ArgumentException(
                $"'{rule.When}' is not a valid Midway expression: {parsed.Error?.Message} (at {parsed.Error?.Position})", nameof(rule));

        rule.Source = "config";
        builder.Resource.RuleSources.Add((rule, null));
        return builder;
    }

    /// <summary>Adds a rule for a condition and configures what it does: <c>WithRule("POST /orders/**", r => r.Breakpoint())</c>.</summary>
    public static IResourceBuilder<MidwayResource> WithRule(this IResourceBuilder<MidwayResource> builder, string when, Action<Rule> configure, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var rule = Rule.Matching(when ?? "");
        if (name is not null) rule.Named(name);
        configure(rule);
        return builder.WithRule(rule);
    }

    /// <summary>Answers matching requests itself, without calling upstream.</summary>
    public static IResourceBuilder<MidwayResource> WithMock(this IResourceBuilder<MidwayResource> builder, string when, int status = 200, string? body = null, string? contentType = null) =>
        builder.WithRule(Rule.Matching(when).Named($"mock {when}").Mock(status, body, contentType));

    /// <summary>Answers matching requests with <paramref name="value"/> as JSON, without calling upstream.</summary>
    public static IResourceBuilder<MidwayResource> WithMockJson(this IResourceBuilder<MidwayResource> builder, string when, object value, int status = 200) =>
        builder.WithRule(Rule.Matching(when).Named($"mock {when}").MockJson(value, status));

    /// <summary>Delays matching requests before they go upstream.</summary>
    public static IResourceBuilder<MidwayResource> WithLatency(this IResourceBuilder<MidwayResource> builder, string when, TimeSpan delay) =>
        builder.WithRule(Rule.Matching(when).Named($"latency {when}").Delay(delay));

    /// <summary>Delays every request Midway forwards to <paramref name="target"/> — a whole slow service.</summary>
    public static IResourceBuilder<MidwayResource> WithLatency<T>(this IResourceBuilder<MidwayResource> builder, IResourceBuilder<T> target, TimeSpan delay) where T : IResource
    {
        ArgumentNullException.ThrowIfNull(target);
        return builder.WithRule(Rule.Matching(ListenerCondition(builder.Resource, target.Resource)).Named($"latency {target.Resource.Name}").Delay(delay));
    }

    /// <summary>Answers matching requests with an error status instead of calling upstream.</summary>
    public static IResourceBuilder<MidwayResource> WithFailure(this IResourceBuilder<MidwayResource> builder, string when, int status = 503) =>
        builder.WithRule(Rule.Matching(when).Named($"fail {when}").FailWithStatus(status));

    /// <summary>Fails every request Midway forwards to <paramref name="target"/> — a service that is down.</summary>
    public static IResourceBuilder<MidwayResource> WithFailure<T>(this IResourceBuilder<MidwayResource> builder, IResourceBuilder<T> target, int status = 503) where T : IResource
    {
        ArgumentNullException.ThrowIfNull(target);
        return builder.WithRule(Rule.Matching(ListenerCondition(builder.Resource, target.Resource)).Named($"fail {target.Resource.Name}").FailWithStatus(status));
    }

    /// <summary>Stops matching exchanges at a breakpoint, so they can be inspected and edited in the UI.</summary>
    public static IResourceBuilder<MidwayResource> WithBreakpoint(this IResourceBuilder<MidwayResource> builder, string when, BreakOn on = BreakOn.Request) =>
        builder.WithRule(Rule.Matching(when).Named($"break {when}").Breakpoint(on));

    /// <summary>
    /// Reads rules from a JSON file — an array of rules, as Midway exports them — when the app host
    /// starts. A relative path is relative to the app host's directory.
    /// </summary>
    public static IResourceBuilder<MidwayResource> WithRulesFromFile(this IResourceBuilder<MidwayResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        builder.Resource.RuleSources.Add((null, Path.GetFullPath(path, builder.ApplicationBuilder.AppHostDirectory)));
        return builder;
    }

    /// <summary>The condition "came in on the route in front of this resource".</summary>
    private static string ListenerCondition(MidwayResource midway, IResource target)
    {
        var route = midway.RouteList.FirstOrDefault(r => r.TargetResource == target)?.Name ?? target.Name;
        return $"listener=\"{route}\"";
    }
}
