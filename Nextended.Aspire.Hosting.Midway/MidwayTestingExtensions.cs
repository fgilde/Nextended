using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Midway.Client;

namespace Nextended.Aspire.Hosting.Midway;

/// <summary>
/// A ready <see cref="MidwayClient"/> for a running app host — the way into Midway from integration
/// tests with <c>Aspire.Hosting.Testing</c>: wait for and assert on traffic, add mocks, delays and
/// failures for one test.
/// </summary>
public static class MidwayTestingExtensions
{
    /// <summary>
    /// Connects to the Midway called <paramref name="name"/> of a started app: its UI endpoint as seen
    /// from the test, and the API key when one is configured (or was made up for this run because a
    /// login is).
    /// </summary>
    /// <param name="app">The started application.</param>
    /// <param name="name">The Midway resource name (default <c>midway</c>).</param>
    /// <param name="waitUntilHealthy">Waits until Midway answers its health check first.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static async Task<MidwayClient> CreateMidwayClientAsync(this DistributedApplication app,
        string name = MidwayResource.DefaultResourceName, bool waitUntilHealthy = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var midway = model.Resources.OfType<MidwayResource>()
                         .FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"The app has no Midway called '{name}'.");

        if (waitUntilHealthy)
            await app.Services.GetRequiredService<ResourceNotificationService>()
                .WaitForResourceHealthyAsync(midway.Name, cancellationToken).ConfigureAwait(false);

        return await midway.CreateClientAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Connects to this Midway once the app runs (its endpoints have to be allocated).
    /// </summary>
    public static Task<MidwayClient> CreateMidwayClientAsync(this IResourceBuilder<MidwayResource> midway, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(midway);
        return midway.Resource.CreateClientAsync(cancellationToken);
    }

    private static async Task<MidwayClient> CreateClientAsync(this MidwayResource midway, CancellationToken cancellationToken)
    {
        var endpoint = midway.HttpEndpoint;
        if (!endpoint.IsAllocated)
            throw new InvalidOperationException($"Midway '{midway.Name}' is not running yet: its endpoint is not allocated. Start the app first.");

        var key = await MidwayBuilderExtensions.ResolveApiKeyAsync(midway, isRunMode: true, cancellationToken).ConfigureAwait(false);
        return new MidwayClient(new Uri(endpoint.Url), key);
    }
}
