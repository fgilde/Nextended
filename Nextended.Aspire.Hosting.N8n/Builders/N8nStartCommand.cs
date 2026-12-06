using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Resources;

namespace Nextended.Aspire.Hosting.N8n.Builders;

/// <summary>
/// The start command of the n8n container once the owner, the auto-login or managed credentials are configured: a setup script (passed as variable, so
/// it works without bind mounts in publish mode too) prepares them, then the image's own entrypoint starts n8n. The command holds no <c>$</c>, which
/// Docker Compose would read as one of its variables.
/// </summary>
internal static class N8nStartCommand
{
    internal const string SetupVariable = "N8N_ASPIRE_SETUP";
    internal const string HookVariable = "N8N_ASPIRE_HOOK";
    internal const string OwnerPasswordVariable = "N8N_ASPIRE_OWNER_PASSWORD";
    internal const string VerifyUrlVariable = "N8N_ASPIRE_LOGIN_VERIFY_URL";
    internal const string SignOutUrlVariable = "N8N_ASPIRE_LOGIN_SIGNOUT_URL";
    internal const string CredentialsVariable = "N8N_ASPIRE_CREDENTIALS";

    /// <summary>
    /// The image tag the setup script was checked against: n8n's modules (<c>bcryptjs</c>, <c>pg</c> under <c>/usr/local/lib/node_modules/n8n</c>), its
    /// <c>/rest/login</c>, the browser-id binding, the external hook <c>n8n.ready</c>, the *_FILE variables and <c>tini</c>/<c>/docker-entrypoint.sh</c>.
    /// </summary>
    internal const string VerifiedImageTag = "3.4.3";

    /// <summary>Writes the setup script and runs it: database role, owner, auto-login, owner's API key, managed credentials, secrets as files.</summary>
    internal const string Setup = $"printenv {SetupVariable} | base64 -d > /tmp/n8n-aspire-setup.js && node /tmp/n8n-aspire-setup.js";

    internal const string Script = $"{Setup} && . /tmp/n8n-aspire/env && exec tini -- /docker-entrypoint.sh";

    internal static void Ensure(IResourceBuilder<N8nResource> builder)
    {
        var resource = builder.Resource;
        if (resource.StartCommandConfigured)
            return;

        resource.StartCommandConfigured = true;
        builder.WithEntrypoint("/bin/sh")
            .WithArgs(context =>
            {
                context.Args.Clear();
                context.Args.Add("-c");
                context.Args.Add(Script);
            })
            .WithEnvironment(context => Apply(context, resource));
    }

    private static void Apply(EnvironmentCallbackContext context, N8nResource resource)
    {
        var env = context.EnvironmentVariables;
        ApplySetup(env, resource);
        if (resource.DatabaseRole is { } role && !resource.UsesSqlite)
        {
            env["N8N_ASPIRE_DB_ROLE"] = role;
            env["N8N_ASPIRE_DB_ROLE_PASSWORD"] = resource.DatabaseRolePassword!;
        }

        if (resource.OwnerEmail is { } email && resource.OwnerPassword is { } password)
        {
            env["N8N_INSTANCE_OWNER_MANAGED_BY_ENV"] = "true";
            env["N8N_INSTANCE_OWNER_EMAIL"] = email;
            env["N8N_INSTANCE_OWNER_FIRST_NAME"] = resource.OwnerFirstName;
            env["N8N_INSTANCE_OWNER_LAST_NAME"] = resource.OwnerLastName;
            env[OwnerPasswordVariable] = password;
        }

        if (resource.AutoLoginVerifyUrl is { } verifyUrl)
        {
            env[HookVariable] = Base64("auto-login.js");
            env[VerifyUrlVariable] = verifyUrl;
            if (Resolve(resource.AutoLoginSignOutUrl) is { } signOutUrl)
                env[SignOutUrlVariable] = signOutUrl;
        }

        if (resource.OwnerApiKey is { } apiKey)
        {
            env["N8N_ASPIRE_API_KEY_HOOK"] = Base64("api-key.js");
            env["N8N_ASPIRE_API_KEY"] = apiKey;
            env["N8N_ASPIRE_API_KEY_LABEL"] = resource.OwnerApiKeyLabel!;
            env["N8N_ASPIRE_API_KEY_SCOPES"] = string.Join(',', resource.OwnerApiKeyScopes);
        }

        ApplyCredentials(env, resource);
    }

    /// <summary>The setup script alone; what it does follows from the other variables.</summary>
    internal static void ApplySetup(Dictionary<string, object> env, N8nResource resource)
    {
        env[SetupVariable] = Base64("setup.js");
        // named in the setup's messages when n8n's modules moved
        env["N8N_ASPIRE_IMAGE"] = $"{resource.Image}:{resource.ImageTag}";
    }

    /// <summary>
    /// The managed credentials for the setup script. The import container gets them too: publishing a workflow checks its credentials, which on a
    /// new database exist only once they are imported.
    /// </summary>
    internal static void ApplyCredentials(Dictionary<string, object> env, N8nResource resource)
    {
        if (resource.Credentials.Count > 0)
        {
            var credentials = new JsonArray();
            for (var i = 0; i < resource.Credentials.Count; i++)
            {
                var credential = resource.Credentials[i];
                var data = new JsonObject();
                foreach (var (field, value) in credential.Data)
                {
                    if (value is string text)
                    {
                        data[field] = text;
                        continue;
                    }

                    // a value Aspire resolves (parameter, endpoint, expression) goes in a variable of its own; the setup script reads it from there
                    var variable = $"{CredentialsVariable}_{i}_{data.Count}";
                    env[variable] = value;
                    data[field] = new JsonObject { ["env"] = variable };
                }

                credentials.Add(new JsonObject { ["id"] = credential.Id, ["name"] = credential.Name, ["type"] = credential.Type, ["data"] = data });
            }

            env[CredentialsVariable] = credentials.ToJsonString(JsonSerializerOptions.Default);
        }
    }

    private static object? Resolve(object? value) => value is Func<string> lazy ? lazy() : value;

    private static string Base64(string content)
    {
        using var stream = typeof(N8nStartCommand).Assembly.GetManifestResourceStream($"N8n/{content}")
            ?? throw new InvalidOperationException($"The embedded n8n script {content} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(reader.ReadToEnd()));
    }
}
