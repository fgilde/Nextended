using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Resources;

namespace Nextended.Aspire.Hosting.N8n.Builders;

/// <summary>
/// One sign-in for n8n behind an authenticating reverse proxy. n8n's community edition has no OpenID Connect, SAML or LDAP and trusts no headers; with
/// <c>WithAutoLogin</c> an n8n external hook signs every browser the proxy vouches for in as the owner, with the browser's own session.
/// </summary>
public static class N8nAutoLoginExtensions
{
    /// <summary>
    /// The paths external systems call without a browser session: production, test and waiting webhooks, forms and the MCP server trigger, and the one asset a
    /// form page of n8n 3.x serves itself (<c>/static/og_image.png</c>, its link preview; icon and fonts come from n8n.io and Google). A proxy in front
    /// lets them through without its sign-in (oauth2-proxy: <c>OAUTH2_PROXY_SKIP_AUTH_ROUTES</c> with <see cref="ExternalPathPatterns"/>); workflows protect
    /// them themselves (webhook authentication, signatures).
    /// </summary>
    public static readonly IReadOnlyList<string> ExternalPaths =
        ["/webhook/", "/webhook-test/", "/webhook-waiting/", "/form/", "/form-test/", "/form-waiting/", "/mcp/", "/mcp-test/", "/healthz", "/static/og_image.png"];

    /// <summary><see cref="ExternalPaths"/> as anchored regular expressions, the form of oauth2-proxy's skip-auth routes (comma separated in its variable).</summary>
    public static IReadOnlyList<string> ExternalPathPatterns => [.. ExternalPaths.Select(p => "^" + p)];

    /// <summary>
    /// Signs a browser in as the owner (<c>WithOwner</c>) when <paramref name="verifyUrl"/> vouches for it: a forward-auth endpoint the n8n container reaches,
    /// asked with the browser's cookies, that answers 2xx for a signed-in browser — oauth2-proxy's <c>/oauth2/auth</c>, Authelia's or Authentik's
    /// endpoint. The proxy in front decides who gets in; everyone it lets through works as the owner. The paths of <see cref="ExternalPaths"/> must pass
    /// the proxy without its sign-in.
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="verifyUrl">The forward-auth endpoint as the n8n container reaches it.</param>
    /// <param name="signOutUrl">
    /// Where n8n's "Sign out" sends a vouched browser (as the browser reaches it): the proxy's sign-out, or the provider's end-session endpoint that leads
    /// there. Without it n8n's own sign-in form follows, and the next page load signs the browser in again.
    /// </param>
    /// <remarks>
    /// The hook runs inside n8n (<c>EXTERNAL_HOOK_FILES</c>) and signs in through n8n's own <c>/rest/login</c> with the owner's password; n8n binds the
    /// session it issues to the browser's <c>browser-id</c>. Only a request with a session of the proxy is vouched for, so reaching n8n's port directly
    /// gets no sign-in.
    /// </remarks>
    public static IResourceBuilder<N8nResource> WithAutoLogin(
        this IResourceBuilder<N8nResource> builder,
        ReferenceExpression verifyUrl,
        ReferenceExpression? signOutUrl = null)
    {
        ArgumentNullException.ThrowIfNull(verifyUrl);
        return SetAutoLogin(builder, verifyUrl, signOutUrl);
    }

    /// <summary>
    /// <see cref="WithAutoLogin(IResourceBuilder{N8nResource}, ReferenceExpression, ReferenceExpression?)"/> with a sign-out address known only when the
    /// container starts, e.g. built from the allocated endpoints of a local run (references inside a container resolve to the container network, not to
    /// the browser's addresses).
    /// </summary>
    public static IResourceBuilder<N8nResource> WithAutoLogin(
        this IResourceBuilder<N8nResource> builder,
        ReferenceExpression verifyUrl,
        Func<string> signOutUrl)
    {
        ArgumentNullException.ThrowIfNull(verifyUrl);
        ArgumentNullException.ThrowIfNull(signOutUrl);
        return SetAutoLogin(builder, verifyUrl, signOutUrl);
    }

    private static IResourceBuilder<N8nResource> SetAutoLogin(IResourceBuilder<N8nResource> builder, object verifyUrl, object? signOutUrl)
    {
        var resource = builder.Resource;
        if (resource.OwnerPassword is null)
            throw new InvalidOperationException("WithAutoLogin signs in as the owner: call WithOwner first.");

        resource.AutoLoginVerifyUrl = verifyUrl;
        resource.AutoLoginSignOutUrl = signOutUrl;
        N8nStartCommand.Ensure(builder);
        return builder;
    }
}
