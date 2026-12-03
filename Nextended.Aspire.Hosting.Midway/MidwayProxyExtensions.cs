using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Midway.Client;

namespace Nextended.Aspire.Hosting.Midway;

/// <summary>
/// Puts Midway between services: per reference (<see cref="WithProxiedReference{T}(IResourceBuilder{T}, IResourceBuilder{IResourceWithEndpoints}, IResourceBuilder{MidwayResource}?, bool)"/>),
/// per target (<see cref="WithDebugProxy{T}"/>), for the whole stack (<see cref="ProxyAllReferences"/>),
/// in front of external APIs (<see cref="Intercept(IResourceBuilder{MidwayResource}, string, string, int?)"/>),
/// for outbound traffic (<see cref="WithOutboundProxy{T}"/>) and as a request bin
/// (<see cref="WithCaptureListener"/>).
/// <para>
/// How it works: every proxied target gets a reverse-proxy listener in the Midway container (ports
/// 9000, 9001, …) and an endpoint of the same name on the Midway resource. A caller keeps its normal
/// <c>WithReference</c>, but its service-discovery entries for the target
/// (<c>services__api__http__0</c>, <c>API_HTTP</c>) point at that endpoint, and the <c>https</c> ones
/// are removed so <c>https+http://api</c> cannot bypass Midway. The caller's code does not change.
/// </para>
/// </summary>
public static class MidwayProxyExtensions
{
    private const string ReferenceRelationship = "Reference";

    // ---- per reference -------------------------------------------------------------------------

    /// <summary>
    /// Does what <c>WithReference(target)</c> does, but the caller reaches <paramref name="target"/>
    /// through Midway: its service-discovery entries for the target point at Midway's route for it.
    /// </summary>
    /// <param name="caller">The resource that calls the target.</param>
    /// <param name="target">A project, container or any resource with an http or https endpoint.</param>
    /// <param name="midway">The Midway to use; default: the shared one called <c>midway</c>, created on first use.</param>
    /// <param name="waitForProxy">Starts the caller only once Midway is healthy.</param>
    public static IResourceBuilder<T> WithProxiedReference<T>(this IResourceBuilder<T> caller,
        IResourceBuilder<IResourceWithEndpoints> target, IResourceBuilder<MidwayResource>? midway = null, bool waitForProxy = true)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(target);

        var proxy = Shared(caller.ApplicationBuilder, midway);
        AddReference(caller, target);
        var route = EnsureRoute(proxy, target.Resource, null);
        RouteCaller(caller.ApplicationBuilder, caller.Resource, proxy.Resource, route, waitForProxy);
        return caller;
    }

    /// <summary>
    /// Does what <c>WithReference(externalService)</c> does, but the caller reaches the external
    /// service through Midway.
    /// </summary>
    public static IResourceBuilder<T> WithProxiedReference<T>(this IResourceBuilder<T> caller,
        IResourceBuilder<ExternalServiceResource> target, IResourceBuilder<MidwayResource>? midway = null, bool waitForProxy = true)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(target);

        var proxy = Shared(caller.ApplicationBuilder, midway);
        caller.WithReference(target);
        var route = EnsureRoute(proxy, target.Resource, null);
        RouteCaller(caller.ApplicationBuilder, caller.Resource, proxy.Resource, route, waitForProxy);
        return caller;
    }

    /// <summary><c>WithReference(api, midway)</c>: the same as <c>WithProxiedReference(api, midway)</c>.</summary>
    public static IResourceBuilder<T> WithReference<T>(this IResourceBuilder<T> caller,
        IResourceBuilder<IResourceWithEndpoints> target, IResourceBuilder<MidwayResource> proxy)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return caller.WithProxiedReference(target, proxy);
    }

    /// <summary><c>WithReference(externalService, midway)</c>: the same as <c>WithProxiedReference(externalService, midway)</c>.</summary>
    public static IResourceBuilder<T> WithReference<T>(this IResourceBuilder<T> caller,
        IResourceBuilder<ExternalServiceResource> target, IResourceBuilder<MidwayResource> proxy)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return caller.WithProxiedReference(target, proxy);
    }

    // ---- per target ----------------------------------------------------------------------------

    /// <summary>
    /// Puts Midway in front of this resource: every resource that references it — before or after
    /// this call — reaches it through Midway.
    /// </summary>
    /// <param name="target">A resource with an http or https endpoint, or an external service.</param>
    /// <param name="midway">The Midway to use; default: the shared one called <c>midway</c>, created on first use.</param>
    /// <param name="routeName">Name of the route and its endpoint on Midway (default: the target's name).</param>
    /// <param name="waitForProxy">Starts each caller only once Midway is healthy.</param>
    public static IResourceBuilder<T> WithDebugProxy<T>(this IResourceBuilder<T> target,
        IResourceBuilder<MidwayResource>? midway = null, string? routeName = null, bool waitForProxy = true)
        where T : IResource
    {
        ArgumentNullException.ThrowIfNull(target);

        var proxy = Shared(target.ApplicationBuilder, midway);
        var existing = target.Resource.Annotations.OfType<MidwayDebugProxyAnnotation>().FirstOrDefault();
        if (existing is not null && existing.Midway != proxy.Resource)
            throw new InvalidOperationException(
                $"'{target.Resource.Name}' is already proxied by Midway '{existing.Midway.Name}'; a resource can sit behind one Midway only.");

        EnsureRoute(proxy, target.Resource, routeName);
        if (existing is null) target.WithAnnotation(new MidwayDebugProxyAnnotation(proxy.Resource, waitForProxy));
        return target;
    }

    /// <summary>Puts this Midway in front of <paramref name="target"/>: <c>midway.Intercept(api)</c> is <c>api.WithDebugProxy(midway)</c>.</summary>
    public static IResourceBuilder<MidwayResource> Intercept<T>(this IResourceBuilder<MidwayResource> midway,
        IResourceBuilder<T> target, string? routeName = null, bool waitForProxy = true)
        where T : IResource
    {
        ArgumentNullException.ThrowIfNull(midway);
        target.WithDebugProxy(midway, routeName, waitForProxy);
        return midway;
    }

    /// <summary>
    /// Intercepts an external API: adds it as an external service called <paramref name="name"/> and
    /// puts this Midway in front of it. Reference the returned service as usual
    /// (<c>api.WithReference(stripe)</c>) and the calls to <c>http://stripe</c> go through Midway.
    /// </summary>
    /// <param name="midway">The Midway.</param>
    /// <param name="url">Base URL of the API, e.g. <c>https://api.stripe.com/v1/</c>.</param>
    /// <param name="name">Resource, service-discovery and route name.</param>
    /// <param name="port">Optional fixed host port of the route.</param>
    public static IResourceBuilder<ExternalServiceResource> Intercept(this IResourceBuilder<MidwayResource> midway,
        string url, string name, int? port = null)
    {
        ArgumentNullException.ThrowIfNull(midway);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var service = midway.ApplicationBuilder.AddExternalService(name, url);
        EnsureRoute(midway, service.Resource, null, port);
        return service.WithDebugProxy(midway);
    }

    // ---- whole stack ---------------------------------------------------------------------------

    /// <summary>
    /// Routes every reference between resources with http endpoints (and to external services)
    /// through Midway — the whole stack in one call. Evaluated when the app starts, so references
    /// added after this call count too.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="midway">The Midway to use; default: the shared one called <c>midway</c>, created on first use.</param>
    /// <param name="filter">Gets caller and target; return false to leave a reference alone.</param>
    /// <param name="waitForProxy">Starts each caller only once Midway is healthy.</param>
    /// <returns>The Midway, for further configuration.</returns>
    public static IResourceBuilder<MidwayResource> ProxyAllReferences(this IDistributedApplicationBuilder builder,
        IResourceBuilder<MidwayResource>? midway = null, Func<IResource, IResource, bool>? filter = null, bool waitForProxy = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return Shared(builder, midway).ProxyAll(filter, waitForProxy);
    }

    /// <summary>
    /// Routes every reference between resources with http endpoints (and to external services)
    /// through this Midway. See <see cref="ProxyAllReferences"/>.
    /// </summary>
    public static IResourceBuilder<MidwayResource> ProxyAll(this IResourceBuilder<MidwayResource> midway,
        Func<IResource, IResource, bool>? filter = null, bool waitForProxy = true)
    {
        ArgumentNullException.ThrowIfNull(midway);
        midway.Resource.ProxyAllFilter = filter ?? ((_, _) => true);
        midway.Resource.ProxyAllWaits = waitForProxy;
        return midway;
    }

    // ---- outbound ------------------------------------------------------------------------------

    /// <summary>
    /// Opens Midway's forward-proxy listener (route and endpoint <c>outbound</c>), the one
    /// <see cref="WithOutboundProxy{T}"/> points services at.
    /// </summary>
    /// <param name="midway">The Midway.</param>
    /// <param name="decryptHttps">
    /// Decrypt HTTPS with Midway's CA so it is recorded in full. The clients then have to trust that
    /// CA (<c>GET /api/ca.crt</c>); without it HTTPS is tunnelled and recorded as one exchange.
    /// </param>
    /// <param name="port">Optional fixed host port.</param>
    public static IResourceBuilder<MidwayResource> WithForwardListener(this IResourceBuilder<MidwayResource> midway,
        bool decryptHttps = false, int? port = null)
    {
        ArgumentNullException.ThrowIfNull(midway);

        var route = midway.Resource.FindRoute(MidwayResource.OutboundRouteName)
                    ?? AddRoute(midway, MidwayResource.OutboundRouteName, ListenerModes.Forward, port, "outbound proxy");
        if (route.Mode != ListenerModes.Forward)
            throw new InvalidOperationException(
                $"Midway '{midway.Resource.Name}' already has a route called '{MidwayResource.OutboundRouteName}' for a target; give that one another routeName.");

        route.DecryptHttps |= decryptHttps;
        return midway;
    }

    /// <summary>
    /// Sends this resource's outgoing HTTP through Midway's forward proxy: sets <c>HTTP_PROXY</c> and
    /// <c>HTTPS_PROXY</c> (plus the lower-case forms for containers) and a <c>NO_PROXY</c> that keeps
    /// localhost, the Aspire dashboard and telemetry, and every resource of the stack off the proxy —
    /// so it records the calls that leave the stack.
    /// </summary>
    /// <param name="resource">The resource whose outbound calls to record.</param>
    /// <param name="midway">The Midway to use; default: the shared one called <c>midway</c>, created on first use.</param>
    /// <param name="decryptHttps">See <see cref="WithForwardListener"/>.</param>
    /// <param name="waitForProxy">Starts the resource only once Midway is healthy.</param>
    /// <param name="noProxy">More hosts to bypass, in <c>NO_PROXY</c> syntax (<c>.internal.example</c>).</param>
    public static IResourceBuilder<T> WithOutboundProxy<T>(this IResourceBuilder<T> resource,
        IResourceBuilder<MidwayResource>? midway = null, bool decryptHttps = false, bool waitForProxy = true, params string[] noProxy)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(resource);

        var proxy = Shared(resource.ApplicationBuilder, midway).WithForwardListener(decryptHttps);
        var isContainer = resource.Resource.IsContainer();
        var endpoint = new EndpointReference(proxy.Resource, MidwayResource.OutboundRouteName, Network(resource.Resource));
        var everything = resource.ApplicationBuilder.Resources;

        resource.WithEnvironment(context =>
        {
            var bypass = string.Join(",", DefaultNoProxy
                .Concat(everything.Where(r => r is not ParameterResource).Select(r => r.Name))
                .Concat((noProxy ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase));

            context.EnvironmentVariables["HTTP_PROXY"] = endpoint;
            context.EnvironmentVariables["HTTPS_PROXY"] = endpoint;
            context.EnvironmentVariables["NO_PROXY"] = bypass;

            // Windows reads the environment case-insensitively, so only a Linux container gets both spellings.
            if (isContainer)
            {
                context.EnvironmentVariables["http_proxy"] = endpoint;
                context.EnvironmentVariables["https_proxy"] = endpoint;
                context.EnvironmentVariables["no_proxy"] = bypass;
            }
        });

        LinkToMidway(resource.ApplicationBuilder, resource.Resource, proxy.Resource, waitForProxy);
        return resource;
    }

    /// <summary>Hosts the forward proxy must not see: this machine, the container host and the Aspire network names.</summary>
    private static readonly string[] DefaultNoProxy =
        ["localhost", "127.0.0.1", "::1", "host.docker.internal", "host.containers.internal", "aspire.dev.internal", ".dev.internal"];

    // ---- capture -------------------------------------------------------------------------------

    /// <summary>
    /// Adds a capture listener — a request bin: it answers every request itself and records it.
    /// Point webhooks at it with <see cref="WithCaptureReference{T}"/>.
    /// </summary>
    /// <param name="midway">The Midway.</param>
    /// <param name="name">Name of the listener, its endpoint and its service-discovery name.</param>
    /// <param name="port">Optional fixed host port.</param>
    /// <param name="status">Status of the answer.</param>
    /// <param name="body">Body of the answer (Midway's default: <c>{"ok":true}</c>).</param>
    /// <param name="contentType">Content type of the body (default <c>application/json</c>).</param>
    public static IResourceBuilder<MidwayResource> WithCaptureListener(this IResourceBuilder<MidwayResource> midway,
        string name, int? port = null, int status = 200, string? body = null, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(midway);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (midway.Resource.FindRoute(name) is { } existing)
            throw new InvalidOperationException($"Midway '{midway.Resource.Name}' already has a route called '{existing.Name}'.");

        var route = AddRoute(midway, name, ListenerModes.Capture, port, $"{name} (capture)");
        var response = new CaptureResponse { Status = status };
        if (body is not null) response.Body = body;
        if (contentType is not null) response.ContentType = contentType;
        route.Response = response;
        return midway;
    }

    /// <summary>
    /// Gives this resource service discovery for a capture listener: <c>services__webhooks__http__0</c>
    /// and <c>WEBHOOKS_HTTP</c>, so <c>http://webhooks</c> lands in Midway.
    /// </summary>
    public static IResourceBuilder<T> WithCaptureReference<T>(this IResourceBuilder<T> resource,
        IResourceBuilder<MidwayResource> midway, string captureName, bool waitForProxy = true)
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(midway);

        var route = midway.Resource.FindRoute(captureName);
        if (route is not { Mode: ListenerModes.Capture })
            throw new InvalidOperationException(
                $"Midway '{midway.Resource.Name}' has no capture listener called '{captureName}'; add it with WithCaptureListener first.");

        var endpoint = new EndpointReference(midway.Resource, route.Name, Network(resource.Resource));
        resource.WithEnvironment($"services__{route.Name}__http__0", endpoint)
            .WithEnvironment($"{EnvName(route.Name)}_HTTP", endpoint);

        LinkToMidway(resource.ApplicationBuilder, resource.Resource, midway.Resource, waitForProxy);
        return resource;
    }

    // ---- wiring --------------------------------------------------------------------------------

    /// <summary>The Midway given, or the shared default one, created on first use.</summary>
    internal static IResourceBuilder<MidwayResource> Shared(IDistributedApplicationBuilder builder, IResourceBuilder<MidwayResource>? midway)
    {
        if (midway is not null) return midway;

        // Looked up in the model rather than a static, so two app hosts in one process (a test suite) stay apart.
        var existing = builder.Resources.OfType<MidwayResource>()
            .FirstOrDefault(r => string.Equals(r.Name, MidwayResource.DefaultResourceName, StringComparison.OrdinalIgnoreCase));
        return existing is null ? builder.AddMidway() : builder.CreateResourceBuilder(existing);
    }

    /// <summary>What WithReference does: all endpoints of a service-discovery resource, otherwise its http ones.</summary>
    private static void AddReference<T>(IResourceBuilder<T> caller, IResourceBuilder<IResourceWithEndpoints> target)
        where T : IResourceWithEnvironment
    {
        if (target is IResourceBuilder<IResourceWithServiceDiscovery> discoverable)
        {
            caller.WithReference(discoverable);
            return;
        }

        foreach (var endpoint in target.Resource.Annotations.OfType<EndpointAnnotation>().Where(IsHttp))
            caller.WithReference(target.Resource.GetEndpoint(endpoint.Name));
    }

    /// <summary>The route in front of <paramref name="target"/>, created on first use: one per target.</summary>
    internal static MidwayRoute EnsureRoute(IResourceBuilder<MidwayResource> midway, IResource target, string? routeName, int? port = null)
    {
        var resource = midway.Resource;
        if (resource.RouteList.FirstOrDefault(r => r.TargetResource == target) is { } existing) return existing;

        switch (target)
        {
            case MidwayResource:
                throw new InvalidOperationException($"Midway cannot proxy a Midway ('{target.Name}').");
            case ExternalServiceResource:
                break;
            case IResourceWithEndpoints withEndpoints:
                // No endpoints yet is fine (they may come later, it is checked at start); only http-less ones are not.
                if (withEndpoints.Annotations.OfType<EndpointAnnotation>().Any() && TargetEndpointName(withEndpoints) is null)
                    throw NoHttpEndpoint(resource, target);
                break;
            default:
                throw new ArgumentException(
                    $"Midway can proxy resources with an http endpoint and external services; '{target.Name}' is neither.", nameof(target));
        }

        var name = routeName ?? target.Name;
        if (resource.FindRoute(name) is not null)
            throw new InvalidOperationException(
                $"Midway '{resource.Name}' already has a route called '{name}'; pass another routeName for '{target.Name}'.");

        var route = AddRoute(midway, name, ListenerModes.Reverse, port, $"{name} → {target.Name}");
        route.TargetResource = target;
        midway.WithReferenceRelationship(target);
        return route;
    }

    private static MidwayRoute AddRoute(IResourceBuilder<MidwayResource> midway, string name, string mode, int? port, string displayText)
    {
        var resource = midway.Resource;
        if (resource.Annotations.OfType<EndpointAnnotation>().Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"Midway '{resource.Name}' already has an endpoint called '{name}'; pick another route name.");

        var route = new MidwayRoute(name, mode, resource.NextRoutePort());
        resource.RouteList.Add(route);

        midway.WithHttpEndpoint(port: port, targetPort: route.Port, name: name)
            .WithUrlForEndpoint(name, url =>
            {
                url.DisplayText = displayText;
                url.DisplayLocation = UrlDisplayLocation.DetailsOnly;
            });
        return route;
    }

    /// <summary>Rewrites the caller's service discovery for the route's target so it points at Midway.</summary>
    private static void RouteCaller(IDistributedApplicationBuilder builder, IResource caller, MidwayResource midway, MidwayRoute route, bool waitForProxy)
    {
        var target = route.TargetResource!;
        if (caller is MidwayResource || caller == target) return;

        var existing = caller.Annotations.OfType<MidwayProxiedReferenceAnnotation>().FirstOrDefault(a => a.Target == target);
        if (existing is not null)
        {
            if (existing.Midway == midway) return;
            throw new InvalidOperationException(
                $"'{caller.Name}' already reaches '{target.Name}' through Midway '{existing.Midway.Name}'.");
        }

        var proxied = new EndpointReference(midway, route.Name, Network(caller));
        var callback = new EnvironmentCallbackAnnotation(context =>
            Rewrite(context.EnvironmentVariables, target.Name, proxied, target is ExternalServiceResource));

        caller.Annotations.Add(callback);
        caller.Annotations.Add(new MidwayProxiedReferenceAnnotation(midway, target, callback));
        LinkToMidway(builder, caller, midway, waitForProxy);
    }

    /// <summary>
    /// Replaces what <c>WithReference</c> wrote for <paramref name="service"/>: <c>services__x__http__*</c>,
    /// <c>__https__*</c> and <c>__default__*</c> become one <c>services__x__http__0</c> pointing at Midway
    /// (no https entry is left, so <c>https+http://x</c> cannot go around it), and the <c>X_HTTP</c>/<c>X_HTTPS</c>
    /// (and, for an external service, <c>X</c>) variables follow. Only what was there is written, so
    /// a caller's <c>WithReferenceEnvironment</c> choice still holds.
    /// </summary>
    internal static void Rewrite(Dictionary<string, object> variables, string service, object proxied, bool external)
    {
        var discovery = $"services__{service}__";
        var hadDiscovery = false;

        foreach (var key in variables.Keys.ToList())
        {
            if (!key.StartsWith(discovery, StringComparison.OrdinalIgnoreCase)) continue;

            var scheme = key[discovery.Length..].Split("__")[0];
            if (scheme is "http" or "https" or "default")
            {
                variables.Remove(key);
                hadDiscovery = true;
            }
        }

        var name = EnvName(service);
        var hadEndpoint = variables.Remove(name + "_HTTP") | variables.Remove(name + "_HTTPS");
        var hadPlain = external && variables.Remove(name);

        if (hadDiscovery) variables[discovery + "http__0"] = proxied;
        if (hadEndpoint) variables[name + "_HTTP"] = proxied;
        if (hadPlain) variables[name] = proxied;
    }

    /// <summary>The graph shows caller → Midway → target; the caller waits for Midway when asked.</summary>
    private static void LinkToMidway(IDistributedApplicationBuilder builder, IResource caller, MidwayResource midway, bool waitForProxy)
    {
        var callerBuilder = builder.CreateResourceBuilder(caller);
        if (!caller.Annotations.OfType<ResourceRelationshipAnnotation>().Any(r => r.Resource == midway && r.Type == ReferenceRelationship))
            callerBuilder.WithReferenceRelationship(midway);

        if (waitForProxy && caller is IResourceWithWaitSupport waiting
            && !caller.Annotations.OfType<WaitAnnotation>().Any(w => w.Resource == midway))
            builder.CreateResourceBuilder(waiting).WaitFor(builder.CreateResourceBuilder(midway));
    }

    /// <summary>
    /// At start: wires the callers of <c>WithDebugProxy</c> targets and, with <c>ProxyAll</c>, every
    /// reference; checks every route has something to proxy; and moves the rewrites behind every
    /// other environment callback so they win over references added after them.
    /// </summary>
    internal static void Prepare(IDistributedApplicationBuilder builder, MidwayResource midway, DistributedApplicationModel model)
    {
        var midwayBuilder = builder.CreateResourceBuilder(midway);
        var resources = model.Resources.ToList();

        foreach (var target in resources)
        {
            if (target.Annotations.OfType<MidwayDebugProxyAnnotation>().FirstOrDefault(a => a.Midway == midway) is not { } debug) continue;

            var route = EnsureRoute(midwayBuilder, target, null);
            foreach (var caller in resources.Where(r => r is IResourceWithEnvironment && References(r).Contains(target)))
                RouteCaller(builder, caller, midway, route, debug.WaitForProxy);
        }

        if (midway.ProxyAllFilter is { } filter)
        {
            foreach (var caller in resources.Where(r => r is IResourceWithEnvironment and not MidwayResource))
            {
                foreach (var target in References(caller))
                {
                    if (target is MidwayResource || !IsHttpTarget(target)) continue;
                    if (caller.Annotations.OfType<MidwayProxiedReferenceAnnotation>().Any(a => a.Target == target)) continue;
                    if (target.Annotations.OfType<MidwayDebugProxyAnnotation>().Any(a => a.Midway != midway)) continue;
                    if (!filter(caller, target)) continue;

                    RouteCaller(builder, caller, midway, EnsureRoute(midwayBuilder, target, null), midway.ProxyAllWaits);
                }
            }
        }

        foreach (var route in midway.RouteList) TargetValue(midway, route);

        foreach (var resource in resources)
        {
            foreach (var proxied in resource.Annotations.OfType<MidwayProxiedReferenceAnnotation>().Where(a => a.Midway == midway).ToList())
            {
                resource.Annotations.Remove(proxied.Callback);
                resource.Annotations.Add(proxied.Callback);
            }
        }
    }

    /// <summary>Resources this one references: by endpoint (WithReference) or as an external service.</summary>
    private static List<IResource> References(IResource resource) =>
    [
        .. resource.Annotations.OfType<EndpointReferenceAnnotation>().Select(a => (IResource)a.Resource)
            .Concat(resource.Annotations.OfType<ResourceRelationshipAnnotation>()
                .Where(a => a.Type == ReferenceRelationship && a.Resource is ExternalServiceResource)
                .Select(a => a.Resource))
            .Distinct(),
    ];

    private static bool IsHttpTarget(IResource target) => target switch
    {
        ExternalServiceResource external => external.Uri is null || external.Uri.Scheme is "http" or "https",
        IResourceWithEndpoints withEndpoints => TargetEndpointName(withEndpoints) is not null,
        _ => false,
    };

    /// <summary>The value of <c>Midway__Routes__&lt;name&gt;__Target</c>: the target as the Midway container reaches it.</summary>
    internal static object? TargetValue(MidwayResource midway, MidwayRoute route) => route.TargetResource switch
    {
        null => route.TargetUrl,
        ExternalServiceResource external => external.Uri?.ToString() ?? (object?)external.UrlParameter,
        IResourceWithEndpoints withEndpoints => withEndpoints.GetEndpoint(
            TargetEndpointName(withEndpoints) ?? throw NoHttpEndpoint(midway, withEndpoints),
            KnownNetworkIdentifiers.DefaultAspireContainerNetwork),
        _ => null,
    };

    /// <summary>The endpoint Midway forwards to: <c>http</c>, else <c>https</c>, else the first with an http scheme.</summary>
    private static string? TargetEndpointName(IResource target)
    {
        var endpoints = target.Annotations.OfType<EndpointAnnotation>().ToList();
        return (endpoints.FirstOrDefault(e => e.Name == "http")
                ?? endpoints.FirstOrDefault(e => e.Name == "https")
                ?? endpoints.FirstOrDefault(IsHttp))?.Name;
    }

    private static bool IsHttp(EndpointAnnotation endpoint) => endpoint.UriScheme is "http" or "https";

    private static DistributedApplicationException NoHttpEndpoint(MidwayResource midway, IResource target) =>
        new($"Midway '{midway.Name}' cannot proxy '{target.Name}': it has no http or https endpoint. " +
            "Give it one (WithHttpEndpoint) or leave it out of the proxy.");

    private static NetworkIdentifier? Network(IResource resource) =>
        resource.IsContainer() ? KnownNetworkIdentifiers.DefaultAspireContainerNetwork : null;

    /// <summary>The way Aspire names endpoint variables: upper case, anything else than letters and digits as '_'.</summary>
    private static string EnvName(string name) =>
        (char.IsAsciiDigit(name[0]) ? "_" : "") + new string([.. name.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_')]);
}

/// <summary>Marks a target of <c>WithDebugProxy</c>.</summary>
internal sealed class MidwayDebugProxyAnnotation(MidwayResource midway, bool waitForProxy) : IResourceAnnotation
{
    public MidwayResource Midway { get; } = midway;
    public bool WaitForProxy { get; } = waitForProxy;
}

/// <summary>Marks a caller whose service discovery for <see cref="Target"/> points at Midway.</summary>
internal sealed class MidwayProxiedReferenceAnnotation(MidwayResource midway, IResource target, EnvironmentCallbackAnnotation callback) : IResourceAnnotation
{
    public MidwayResource Midway { get; } = midway;
    public IResource Target { get; } = target;
    public EnvironmentCallbackAnnotation Callback { get; } = callback;
}
