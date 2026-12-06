using System.Net;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Resources;
using static Nextended.Aspire.Hosting.N8n.Helpers.N8nLogger;

namespace Nextended.Aspire.Hosting.N8n.Builders;

/// <summary>
/// Provides extension methods to seed the n8n owner account on startup, so a freshly started
/// instance is immediately usable (login + REST/public API) without the interactive setup screen.
/// </summary>
public static class N8nUserExtensions
{
    /// <summary>
    /// The n8n <b>owner</b> account, so a freshly started instance is immediately usable (login + REST/public API) without the interactive setup screen.
    /// n8n sets the owner up from <c>N8N_INSTANCE_OWNER_*</c> on every start (<c>N8N_INSTANCE_OWNER_MANAGED_BY_ENV</c>, n8n 2.x and later): the container
    /// hashes the password before n8n starts, so this works in publish mode as well. While running, the owner is also seeded through
    /// <c>POST /rest/owner/setup</c> once the instance is up, for images older than the managed owner (a no-op when the owner exists).
    /// </summary>
    /// <remarks>
    /// The password is managed here: n8n's own "change password" is locked for a managed owner, and the next start sets this one again.
    /// n8n password policy for the setup call: at least 8 characters, one number, one capital letter.
    /// </remarks>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="email">Login email of the owner account.</param>
    /// <param name="password">Login password (min 8 chars, 1 number, 1 capital). For local runs: in publish mode it would land as plain text in the deployment
    /// files (a warning says so), deployments take the <see cref="ReferenceExpression"/> overload with a secret parameter.</param>
    /// <param name="firstName">First name shown in the n8n UI. Default "Admin".</param>
    /// <param name="lastName">Last name shown in the n8n UI. Default "Owner".</param>
    public static IResourceBuilder<N8nResource> WithOwner(
        this IResourceBuilder<N8nResource> builder,
        string email,
        string password,
        string firstName = "Admin",
        string lastName = "Owner")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        SetOwner(builder, email, password, firstName, lastName);
        var resource = builder.Resource;
        if (builder.ApplicationBuilder.ExecutionContext.IsPublishMode)
        {
            LogWarning($"n8n '{resource.Name}': WithOwner(string, string) writes the password as plain text into the deployment files; use WithOwner(ReferenceExpression, ReferenceExpression) with a secret parameter.");
            return builder;
        }

        if (resource.OwnerConfigured)
            return builder;
        resource.OwnerConfigured = true;

        builder.ApplicationBuilder.Eventing.Subscribe<ResourceReadyEvent>(resource, async (_, ct) =>
        {
            var baseUrl = resource.HttpEndpoint.Url.TrimEnd('/');
            using var http = new HttpClient();
            var payload = JsonSerializer.Serialize(new { email, firstName, lastName, password });

            // Retry the setup call itself instead of gating on /healthz: n8n mounts /healthz EARLY in
            // its boot (returns 200 while DB migrations still run), but the /rest controllers are only
            // registered afterwards — a too-early POST yields a plain Express 404 ("Cannot POST").
            // Connection errors and 404 therefore both mean "not ready yet".
            HttpStatusCode? lastStatus = null;
            string lastBody = "";
            for (var i = 0; i < 150 && !ct.IsCancellationRequested; i++)   // ~5 min
            {
                try
                {
                    using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                    var response = await http.PostAsync($"{baseUrl}/rest/owner/setup", content, ct).ConfigureAwait(false);

                    if (response.IsSuccessStatusCode)
                    {
                        LogInformation($"n8n '{resource.Name}': owner '{email}' created.");
                        return;
                    }
                    if (response.StatusCode == HttpStatusCode.BadRequest)
                    {
                        // Typical cause: instance already has an owner (seed survived in the data mount/db).
                        LogInformation($"n8n '{resource.Name}': owner already set up — seeding skipped.");
                        return;
                    }

                    lastStatus = response.StatusCode;
                    lastBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.NotFound)
                        break; // real error — retrying won't change it
                }
                catch (HttpRequestException) { /* not up yet */ }
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }

            LogWarning(lastStatus is null
                ? $"n8n '{resource.Name}': instance did not become reachable — owner seeding skipped."
                : $"n8n '{resource.Name}': owner setup failed ({(int)lastStatus}): {lastBody}");
        });

        LogInformation($"n8n '{resource.Name}': owner '{email}' will be seeded on startup.");
        return builder;
    }

    /// <summary>
    /// The owner account from values Aspire resolves, e.g. secret parameters of a deployment
    /// (<c>ReferenceExpression.Create($"{passwordParameter}")</c>): n8n sets it up from <c>N8N_INSTANCE_OWNER_*</c> on every start, run and publish mode alike.
    /// Keep the password stable; <see cref="WithAutoLogin(IResourceBuilder{N8nResource}, ReferenceExpression, ReferenceExpression?)"/> signs in with it.
    /// </summary>
    public static IResourceBuilder<N8nResource> WithOwner(
        this IResourceBuilder<N8nResource> builder,
        ReferenceExpression email,
        ReferenceExpression password,
        string firstName = "Admin",
        string lastName = "Owner")
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(password);
        return SetOwner(builder, email, password, firstName, lastName);
    }

    /// <summary>The start of a key of <see cref="WithOwnerApiKey"/>: n8n checks such keys by their value instead of as a token it signed itself.</summary>
    public const string ApiKeyPrefix = "n8n_api_";

    /// <summary>
    /// A key of n8n's public API (<c>/api/v1</c>, header <c>X-N8N-API-KEY</c>) that acts as the owner, with a value the app host chooses: a service that
    /// gets the same value can call n8n at runtime, e.g. to write credentials. A hook keeps it once n8n runs (<c>n8n.ready</c>, after the owner of
    /// <see cref="WithOwner(IResourceBuilder{N8nResource}, ReferenceExpression, ReferenceExpression, string, string)"/> is set up): on every start the key
    /// of <paramref name="label"/> is replaced, in run and publish mode alike. The value never reaches n8n's <c>$env</c>.
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="apiKey">The key, starting with <see cref="ApiKeyPrefix"/>, e.g. <c>ReferenceExpression.Create($"{N8nUserExtensions.ApiKeyPrefix}{secret}")</c>.</param>
    /// <param name="label">The key's name in n8n's settings; a key of the owner with this label is replaced.</param>
    /// <param name="scopes">What the key may do, n8n's API key scopes (e.g. <c>credential:create</c>, <c>credential:update</c>, <c>credential:delete</c>).</param>
    public static IResourceBuilder<N8nResource> WithOwnerApiKey(
        this IResourceBuilder<N8nResource> builder,
        ReferenceExpression apiKey,
        string label,
        params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (scopes is not { Length: > 0 } || scopes.Any(s => string.IsNullOrWhiteSpace(s) || s.Contains(',')))
            throw new ArgumentException("An API key needs at least one scope, without commas.", nameof(scopes));

        var resource = builder.Resource;
        if (resource.OwnerPassword is null)
            throw new InvalidOperationException("WithOwnerApiKey keeps a key of the owner: call WithOwner first.");

        resource.OwnerApiKey = apiKey;
        resource.OwnerApiKeyLabel = label;
        resource.OwnerApiKeyScopes = scopes;
        N8nStartCommand.Ensure(builder);
        return builder;
    }

    private static IResourceBuilder<N8nResource> SetOwner(IResourceBuilder<N8nResource> builder, object email, object password, string firstName, string lastName)
    {
        var resource = builder.Resource;
        resource.OwnerEmail = email;
        resource.OwnerPassword = password;
        resource.OwnerFirstName = firstName;
        resource.OwnerLastName = lastName;
        N8nStartCommand.Ensure(builder);
        return builder;
    }
}
