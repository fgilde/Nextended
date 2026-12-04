using System.Security.Cryptography;
using Aspire.Hosting.ApplicationModel;
using Midway.Client;

namespace Nextended.Aspire.Hosting.Midway;

/// <summary>
/// Midway — a developer debugging proxy — running as a container resource. Serves its UI and API on
/// the <c>http</c> endpoint and gets one more endpoint per route: every proxied target, the
/// outbound (forward) proxy and every capture listener.
/// </summary>
public sealed class MidwayResource(string name) : ContainerResource(name)
{
    /// <summary>The published Midway image.</summary>
    public const string DefaultImage = "ghcr.io/fgilde/midway";

    /// <summary>Default image tag: the release this package is built and tested against (published from Midway's <c>v*</c> tags), so a
    /// deployment does not change with every push to Midway's main branch. <c>AddMidway(tag: "latest")</c> takes the newest build.</summary>
    public const string DefaultTag = "v0.1.4";

    /// <summary>Port the UI and API listen on inside the container.</summary>
    public const int DefaultTargetPort = 8080;

    /// <summary>Container port of the first route; every further route takes the next one.</summary>
    public const int FirstRoutePort = 9000;

    /// <summary>Name of the endpoint serving the UI and API.</summary>
    public const string HttpEndpointName = "http";

    /// <summary>Name of the forward-proxy route and endpoint used by <c>WithOutboundProxy</c>.</summary>
    public const string OutboundRouteName = "outbound";

    /// <summary>Resource name used when nothing else is asked for, and the key for sharing one instance.</summary>
    public const string DefaultResourceName = "midway";

    /// <summary>The endpoint serving the UI and API.</summary>
    public EndpointReference HttpEndpoint => new(this, HttpEndpointName);

    /// <summary>Every listener this app host configures, in the order they were added.</summary>
    public IReadOnlyList<MidwayRoute> Routes => RouteList;

    internal List<MidwayRoute> RouteList { get; } = [];

    /// <summary>The rules added from code, in order. Rules from files are read at start.</summary>
    public IReadOnlyList<Rule> Rules => [.. RuleSources.Where(s => s.Rule is not null).Select(s => s.Rule!)];

    /// <summary>Files the rules are read from at start (<c>WithRulesFromFile</c>), as full paths.</summary>
    public IReadOnlyList<string> RuleFiles => [.. RuleSources.Where(s => s.File is not null).Select(s => s.File!)];

    /// Code rules and files in one list, because their order is the order the rules run in.
    internal List<(Rule? Rule, string? File)> RuleSources { get; } = [];

    /// <summary>The name shown in Midway's header. Defaults to the resource name.</summary>
    public string? Title { get; internal set; }

    /// <summary>Login name of the first account, when one was configured with <c>WithLogin</c> or <c>WithUser</c>.</summary>
    public string? Username { get; internal set; }

    /// <summary>The identity provider people sign in through, when <c>WithSingleSignOn</c> configured one.</summary>
    public string? SignInAuthority { get; internal set; }

    /// <summary>True when the app host gave Midway an API key with <c>WithApiKey</c>.</summary>
    public bool HasApiKey => ApiKey is not null;

    /// <summary>
    /// True when anything makes Midway ask who is calling: an account, a provider or an API key.
    /// Without any of them Midway is open.
    /// </summary>
    public bool RequiresSignIn => Accounts.Count > 0 || SignInAuthority is not null || ApiKey is not null;

    /// The API key: a string or a <see cref="ParameterResource"/>.
    internal object? ApiKey { get; set; }

    internal List<(string Name, string Role, object Secret)> Accounts { get; } = [];

    /// Set by ProxyAll: which references go through this instance. Null = ProxyAll was not called.
    internal Func<IResource, IResource, bool>? ProxyAllFilter { get; set; }

    internal bool ProxyAllWaits { get; set; } = true;

    private string? _generatedApiKey;

    /// <summary>
    /// The key the app host itself uses — for the dashboard commands and <c>CreateMidwayClientAsync</c>:
    /// the configured one, or, while running locally with a login but no key, one made up for this
    /// run so the app host is not locked out by its own login.
    /// </summary>
    internal object? EffectiveApiKey(bool isRunMode)
    {
        if (ApiKey is not null) return ApiKey;
        if (!isRunMode || (Accounts.Count == 0 && SignInAuthority is null)) return null;
        return _generatedApiKey ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    }

    internal int NextRoutePort() => FirstRoutePort + RouteList.Count;

    internal MidwayRoute? FindRoute(string name) =>
        RouteList.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One listener Midway opens: a reverse proxy in front of a target, the forward proxy, or a capture listener.</summary>
public sealed class MidwayRoute
{
    internal MidwayRoute(string name, string mode, int port)
    {
        Name = name;
        Mode = mode;
        Port = port;
    }

    /// <summary>Listener name, also the name of its endpoint on the Midway resource.</summary>
    public string Name { get; }

    /// <summary>One of <see cref="ListenerModes"/>.</summary>
    public string Mode { get; }

    /// <summary>The port inside the container.</summary>
    public int Port { get; }

    /// <summary>The resource this route proxies, when it proxies one.</summary>
    public IResource? TargetResource { get; internal set; }

    /// <summary>A fixed target URL, when the route was given one instead of a resource.</summary>
    public string? TargetUrl { get; internal set; }

    /// <summary>Forward mode: decrypt HTTPS with Midway's CA instead of tunnelling it.</summary>
    public bool DecryptHttps { get; internal set; }

    /// <summary>Capture mode: the answer to every request. Null leaves Midway's default, <c>200 {"ok":true}</c>.</summary>
    public CaptureResponse? Response { get; internal set; }
}
