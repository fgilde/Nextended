using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Resources;

namespace Nextended.Aspire.Hosting.N8n.Builders;

/// <summary>Credentials the app host manages: written into n8n on every start, in run and publish mode, with values only known then (secrets, addresses).</summary>
public static class N8nCredentialExtensions
{
    /// <summary>
    /// A credential n8n gets on every start, before n8n runs (<c>n8n import:credentials</c> by <paramref name="id"/>, so it is updated in place and
    /// workflows keep using it). <paramref name="data"/> holds the fields of the credential type: strings, or values Aspire resolves when the container
    /// starts — <see cref="ReferenceExpression"/>, endpoint references, parameters. Changes made in n8n's editor are replaced on the next start.
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="id">A stable id (letters and digits, up to 36 characters); workflows refer to the credential by it.</param>
    /// <param name="name">The name in n8n's credential list.</param>
    /// <param name="type">The n8n credential type, e.g. <c>httpHeaderAuth</c>, <c>ollamaApi</c>, <c>rabbitmq</c>, <c>postgres</c>, <c>redis</c>.</param>
    /// <param name="data">The fields of the type.</param>
    /// <example>
    /// <code>
    /// n8n.WithCredential("ollama0000000001", "Ollama", "ollamaApi",
    ///     new Dictionary&lt;string, object&gt; { ["baseUrl"] = ReferenceExpression.Create($"{ollama.GetEndpoint("http")}") });
    /// </code>
    /// </example>
    public static IResourceBuilder<N8nResource> WithCredential(
        this IResourceBuilder<N8nResource> builder,
        string id,
        string name,
        string type,
        IReadOnlyDictionary<string, object> data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(data);
        if (id.Length > 36 || !id.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException($"A credential id is up to 36 letters and digits — {id}", nameof(id));

        var credentials = builder.Resource.Credentials;
        credentials.RemoveAll(c => c.Id == id);
        credentials.Add(new N8nCredential(id, name, type, new Dictionary<string, object>(data)));
        N8nStartCommand.Ensure(builder);
        return builder;
    }
}
