using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

namespace Nextended.Aspire.Hosting.Midway;

/// <summary>The roles Midway knows.</summary>
public static class MidwayRoles
{
    /// <summary>Everything: listeners, settings, rules, breakpoints, clearing.</summary>
    public const string Admin = "admin";

    /// <summary>Rules, breakpoints, compose and replay, clearing, import — not listeners or settings.</summary>
    public const string Editor = "editor";

    /// <summary>Read only: lists, details, export, the live stream.</summary>
    public const string Viewer = "viewer";

    /// <summary>Single sign-on only: somebody the provider lets in but no rule names is refused.</summary>
    public const string None = "none";

    /// <summary>The roles an account can have.</summary>
    public static readonly IReadOnlyList<string> All = [Admin, Editor, Viewer];
}

/// <summary>
/// Who may use Midway. All of it is optional: without an account, a provider or an API key Midway
/// is open — no login screen, everybody is admin — which is the sensible default while it only
/// listens on your machine.
/// <para>
/// As soon as anything here is configured, every API call needs a session or the API key. The app
/// host keeps working regardless: when it runs locally with a login but no key, it makes one up for
/// the run, so its dashboard commands and <c>CreateMidwayClientAsync</c> still get in.
/// </para>
/// </summary>
public static class MidwaySignInExtensions
{
    /// <summary>
    /// Guards Midway with a login. Chaining adds accounts rather than replacing them; the first is an
    /// <c>admin</c>. Use the parameter overload to keep the password out of source control.
    /// </summary>
    public static IResourceBuilder<MidwayResource> WithLogin(this IResourceBuilder<MidwayResource> builder, string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return builder.WithAccount(username, MidwayRoles.Admin, password);
    }

    /// <summary>Guards Midway with a login whose password comes from an Aspire parameter.</summary>
    public static IResourceBuilder<MidwayResource> WithLogin(this IResourceBuilder<MidwayResource> builder, string username, IResourceBuilder<ParameterResource> password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return builder.WithAccount(username, MidwayRoles.Admin, password.Resource);
    }

    /// <summary>Guards Midway with a login where both halves come from Aspire parameters.</summary>
    public static IResourceBuilder<MidwayResource> WithLogin(this IResourceBuilder<MidwayResource> builder,
        IResourceBuilder<ParameterResource> username, IResourceBuilder<ParameterResource> password)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);

        // A parameterised name cannot be part of a MIDWAY_USERS entry; the single-account variables can carry it.
        builder.Resource.Username ??= username.Resource.Name;
        builder.Resource.Accounts.Add((username.Resource.Name, MidwayRoles.Admin, ParameterAccount.Instance));
        return builder
            .WithEnvironment("MIDWAY_USER", username)
            .WithEnvironment("MIDWAY_PASSWORD", password);
    }

    /// <summary>
    /// Adds one account with a role. Repeatable; the same name twice replaces that account.
    /// </summary>
    /// <param name="builder">The Midway resource.</param>
    /// <param name="username">The login name.</param>
    /// <param name="password">The password in clear text, or a hash from <c>midway hash-password</c> (<c>pbkdf2$…</c>).</param>
    /// <param name="role"><see cref="MidwayRoles.Admin"/>, <see cref="MidwayRoles.Editor"/> or <see cref="MidwayRoles.Viewer"/> (default).</param>
    public static IResourceBuilder<MidwayResource> WithUser(this IResourceBuilder<MidwayResource> builder, string username, string password, string role = MidwayRoles.Viewer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return builder.WithAccount(username, Role(role), password);
    }

    /// <summary>Adds one account with a role and a password from an Aspire parameter.</summary>
    public static IResourceBuilder<MidwayResource> WithUser(this IResourceBuilder<MidwayResource> builder, string username, IResourceBuilder<ParameterResource> password, string role = MidwayRoles.Viewer)
    {
        ArgumentNullException.ThrowIfNull(password);
        return builder.WithAccount(username, Role(role), password.Resource);
    }

    /// <summary>
    /// Signs people in through an OpenID Connect provider — Entra, Keycloak, Auth0, Okta, Google …
    /// Register <c>https://&lt;midway&gt;/signin-oidc</c> as redirect URI with the provider.
    /// </summary>
    /// <param name="builder">The Midway resource.</param>
    /// <param name="authority">The provider's issuer, e.g. <c>https://login.microsoftonline.com/&lt;tenant&gt;/v2.0</c>.</param>
    /// <param name="clientId">The application registered with the provider.</param>
    /// <param name="clientSecret">Its secret, as a parameter so it stays out of the manifest. Null for a public client.</param>
    /// <param name="label">Text of the sign-in button (Midway's default: <c>Sign in with SSO</c>).</param>
    /// <param name="scopes">What to ask for; <c>openid profile email</c> unless named.</param>
    /// <remarks>Roles come from <see cref="WithSignInRoles"/>; without it everybody the provider lets in is a viewer.</remarks>
    public static IResourceBuilder<MidwayResource> WithSingleSignOn(this IResourceBuilder<MidwayResource> builder,
        string authority, string clientId, IResourceBuilder<ParameterResource>? clientSecret = null, string? label = null, params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(authority);

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer) || (issuer.Scheme != Uri.UriSchemeHttps && issuer.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException(
                $"an authority is the provider's issuer URL, e.g. https://login.microsoftonline.com/<tenant>/v2.0 — {authority}", nameof(authority));

        builder.Resource.SignInAuthority = authority;
        builder = Client(builder.WithEnvironment("MIDWAY_OIDC_AUTHORITY", authority), clientId, clientSecret, label, scopes);

        // A provider on plain http is a Keycloak on a laptop — exactly what an app host runs.
        return issuer.Scheme == Uri.UriSchemeHttp ? builder.WithEnvironment("MIDWAY_OIDC_REQUIRE_HTTPS", "false") : builder;
    }

    /// <summary>
    /// Signs people in through a provider whose address is only known when the app host runs — a
    /// Keycloak container in the same stack, say:
    /// <c>WithSingleSignOn(ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/dev"), "midway", requireHttps: false)</c>.
    /// </summary>
    /// <param name="builder">The Midway resource.</param>
    /// <param name="authority">The provider's issuer, as an expression resolved at start.</param>
    /// <param name="clientId">The application registered with the provider.</param>
    /// <param name="clientSecret">Its secret, as a parameter. Null for a public client.</param>
    /// <param name="label">Text of the sign-in button.</param>
    /// <param name="requireHttps">False for a provider on plain http.</param>
    /// <param name="scopes">What to ask for; <c>openid profile email</c> unless named.</param>
    public static IResourceBuilder<MidwayResource> WithSingleSignOn(this IResourceBuilder<MidwayResource> builder,
        ReferenceExpression authority, string clientId, IResourceBuilder<ParameterResource>? clientSecret = null, string? label = null,
        bool requireHttps = true, params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(authority);

        builder.Resource.SignInAuthority = authority.ValueExpression;
        builder = Client(builder.WithEnvironment("MIDWAY_OIDC_AUTHORITY", authority), clientId, clientSecret, label, scopes);
        return requireHttps ? builder : builder.WithEnvironment("MIDWAY_OIDC_REQUIRE_HTTPS", "false");
    }

    private static IResourceBuilder<MidwayResource> Client(IResourceBuilder<MidwayResource> builder,
        string clientId, IResourceBuilder<ParameterResource>? clientSecret, string? label, string[]? scopes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        builder = builder.WithEnvironment("MIDWAY_OIDC_CLIENT_ID", clientId);

        if (clientSecret is not null) builder = builder.WithEnvironment("MIDWAY_OIDC_CLIENT_SECRET", clientSecret);
        if (!string.IsNullOrWhiteSpace(label)) builder = builder.WithEnvironment("MIDWAY_OIDC_LABEL", label);

        var asked = Clean(scopes);
        return asked.Length > 0 ? builder.WithEnvironment("MIDWAY_OIDC_SCOPES", string.Join(" ", asked)) : builder;
    }

    /// <summary>
    /// Which of the provider's groups, roles or e-mail addresses get which Midway role, and what
    /// everybody else gets.
    /// </summary>
    /// <param name="builder">The Midway resource.</param>
    /// <param name="admins">Get <c>admin</c>.</param>
    /// <param name="editors">Get <c>editor</c>.</param>
    /// <param name="viewers">Get <c>viewer</c>.</param>
    /// <param name="defaultRole">For everybody else: <c>viewer</c> (Midway's default), <c>editor</c>, <c>admin</c> or <c>none</c> (refused).</param>
    /// <remarks>Matched against the <c>groups</c>, <c>roles</c>, <c>role</c> and <c>email</c> claims.</remarks>
    public static IResourceBuilder<MidwayResource> WithSignInRoles(this IResourceBuilder<MidwayResource> builder,
        string[]? admins = null, string[]? editors = null, string[]? viewers = null, string? defaultRole = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (defaultRole is { Length: > 0 } && defaultRole != MidwayRoles.None && !MidwayRoles.All.Contains(defaultRole))
            throw new ArgumentException($"a default role is {string.Join(", ", MidwayRoles.All)} or {MidwayRoles.None} — {defaultRole}", nameof(defaultRole));

        builder = Names(builder, "MIDWAY_OIDC_ADMINS", admins);
        builder = Names(builder, "MIDWAY_OIDC_EDITORS", editors);
        builder = Names(builder, "MIDWAY_OIDC_VIEWERS", viewers);
        return defaultRole is { Length: > 0 } ? builder.WithEnvironment("MIDWAY_OIDC_DEFAULT_ROLE", defaultRole) : builder;
    }

    /// <summary>Changes the path the provider redirects back to (default <c>/signin-oidc</c>).</summary>
    public static IResourceBuilder<MidwayResource> WithSignInCallbackPath(this IResourceBuilder<MidwayResource> builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return builder.WithEnvironment("MIDWAY_OIDC_CALLBACK_PATH", path.StartsWith('/') ? path : "/" + path);
    }

    /// <summary>Makes Midway refuse to start when nobody could sign in — a guard for deployments.</summary>
    public static IResourceBuilder<MidwayResource> WithRequireAuth(this IResourceBuilder<MidwayResource> builder, bool requireAuth = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithEnvironment("MIDWAY_REQUIRE_AUTH", requireAuth ? "true" : "false");
    }

    /// <summary>
    /// Sets the automation key: every API call with header <c>X-Midway-Key</c> acts as admin. Also the
    /// key the app host's dashboard commands and <c>CreateMidwayClientAsync</c> send.
    /// </summary>
    public static IResourceBuilder<MidwayResource> WithApiKey(this IResourceBuilder<MidwayResource> builder, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        builder.Resource.ApiKey = apiKey;
        return builder;
    }

    /// <summary>Sets the automation key from an Aspire parameter, keeping it out of the manifest.</summary>
    public static IResourceBuilder<MidwayResource> WithApiKey(this IResourceBuilder<MidwayResource> builder, IResourceBuilder<ParameterResource> apiKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(apiKey);
        builder.Resource.ApiKey = apiKey.Resource;
        return builder;
    }

    // ---- internals -----------------------------------------------------------------------------

    /// Marks an account whose variables were written directly (both halves parameters).
    private sealed class ParameterAccount
    {
        public static readonly ParameterAccount Instance = new();
    }

    private static IResourceBuilder<MidwayResource> WithAccount(this IResourceBuilder<MidwayResource> builder, string username, string role, object secret)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (username.Contains(':') || username.Contains(';'))
            throw new ArgumentException($"a Midway login name cannot contain ':' or ';' — {username}", nameof(username));

        var accounts = builder.Resource.Accounts;
        accounts.RemoveAll(a => a.Name.Equals(username, StringComparison.OrdinalIgnoreCase) && a.Secret is not ParameterAccount);
        accounts.Add((username, role, secret));
        builder.Resource.Username ??= username;
        return builder;
    }

    private static string Role(string role)
    {
        var normalised = role?.Trim().ToLowerInvariant();
        if (normalised is null || !MidwayRoles.All.Contains(normalised))
            throw new ArgumentOutOfRangeException(nameof(role), role, $"role has to be one of {string.Join(", ", MidwayRoles.All)}");
        return normalised;
    }

    /// <summary>
    /// MIDWAY_USER/MIDWAY_PASSWORD for one plain admin, MIDWAY_USERS (<c>name:role:secret;…</c>) for
    /// anything else. A parameter stays a reference, so it is resolved at start and never lands in
    /// the manifest.
    /// </summary>
    internal static void WriteAccounts(MidwayResource resource, Dictionary<string, object> variables)
    {
        var accounts = resource.Accounts.Where(a => a.Secret is not ParameterAccount).ToList();
        if (accounts.Count == 0) return;

        if (accounts.Count == 1 && accounts[0].Role == MidwayRoles.Admin && !variables.ContainsKey("MIDWAY_USER"))
        {
            variables["MIDWAY_USER"] = accounts[0].Name;
            variables["MIDWAY_PASSWORD"] = accounts[0].Secret;
            return;
        }

        if (!accounts.Any(a => a.Secret is ParameterResource))
        {
            variables["MIDWAY_USERS"] = string.Join(";", accounts.Select(a => $"{a.Name}:{a.Role}:{a.Secret}"));
            return;
        }

        var users = new ReferenceExpressionBuilder();
        for (var i = 0; i < accounts.Count; i++)
        {
            var (name, role, secret) = accounts[i];
            users.AppendLiteral($"{(i > 0 ? ";" : "")}{name}:{role}:");
            if (secret is ParameterResource parameter) users.AppendFormatted(parameter);
            else users.AppendLiteral((string)secret);
        }

        variables["MIDWAY_USERS"] = users.Build();
    }

    private static string[] Clean(string[]? values) =>
        [.. (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())];

    private static IResourceBuilder<MidwayResource> Names(IResourceBuilder<MidwayResource> builder, string variable, string[]? names)
    {
        var named = Clean(names);
        return named.Length == 0 ? builder : builder.WithEnvironment(variable, string.Join(",", named));
    }
}
