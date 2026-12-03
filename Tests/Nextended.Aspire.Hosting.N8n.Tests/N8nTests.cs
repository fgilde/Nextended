using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Builders;
using Nextended.Aspire.Hosting.N8n.Resources;
using Xunit;

namespace Nextended.Aspire.Hosting.N8n.Tests;

/// <summary>The n8n resource: image, environment, the start command with owner, auto-login and managed credentials, data volume and seeded workflows.</summary>
public class N8nTests
{
    private static IDistributedApplicationBuilder RunBuilder() => DistributedApplication.CreateBuilder();

    private static IDistributedApplicationBuilder PublishBuilder() =>
        DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = ["--operation", "publish", "--publisher", "manifest", "--output-path", "."],
        });

    /// <summary>Environment of a resource: plain values as they are, references as their manifest expression.</summary>
    private static async Task<Dictionary<string, string>> EnvOf(IResource resource, bool publishing = false)
    {
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(
            publishing ? DistributedApplicationOperation.Publish : DistributedApplicationOperation.Run));
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            try { await annotation.Callback(context); }
            catch (InvalidOperationException) { } // an endpoint URL that is allocated only when running
        }

        return context.EnvironmentVariables.ToDictionary(e => e.Key, e => e.Value switch
        {
            string text => text,
            IManifestExpressionProvider expression => expression.ValueExpression,
            _ => e.Value?.ToString() ?? "",
        });
    }

    private static async Task<List<string>> ArgsOf(IResource resource)
    {
        var args = new List<object>();
        var context = new CommandLineArgsCallbackContext(args);
        foreach (var annotation in resource.Annotations.OfType<CommandLineArgsCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return [.. args.Select(a => a.ToString()!)];
    }

    private static string? Entrypoint(IResource resource) => ((ContainerResource)resource).Entrypoint;

    private static string Decode(string base64) => Encoding.UTF8.GetString(Convert.FromBase64String(base64));

    [Fact]
    public async Task AddN8n_pins_the_image_and_keeps_its_entrypoint()
    {
        var n8n = RunBuilder().AddN8n("n8n");

        var image = n8n.Resource.Annotations.OfType<ContainerImageAnnotation>().Last();
        Assert.Equal("n8nio/n8n", image.Image);
        Assert.Equal("3.4.3", image.Tag);
        Assert.Null(Entrypoint(n8n.Resource));

        var env = await EnvOf(n8n.Resource);
        Assert.False(env.ContainsKey("N8N_RUNNERS_ENABLED"));   // n8n 2.x and later warn: safe to remove
        Assert.False(env.ContainsKey("N8N_ASPIRE_SETUP"));
    }

    [Fact]
    public async Task Publish_mode_names_the_webhook_url_with_the_current_variable()
    {
        var n8n = PublishBuilder().AddN8n("n8n");

        var env = await EnvOf(n8n.Resource, publishing: true);
        Assert.Equal("{n8n.bindings.http.url}", env["N8N_WEBHOOK_URL"]);
        Assert.False(env.ContainsKey("WEBHOOK_URL"));
        Assert.Equal("{n8n-encryption-key.value}", env["N8N_ENCRYPTION_KEY"]);
    }

    [Fact]
    public async Task WithOwner_hands_the_owner_to_n8n_through_the_start_command()
    {
        var n8n = RunBuilder().AddN8n("n8n").WithOwner("owner@example.com", "Secret123", "Ada", "Admin");

        Assert.Equal("/bin/sh", Entrypoint(n8n.Resource));
        var args = await ArgsOf(n8n.Resource);
        Assert.Equal(["-c", N8nStartCommand.Script], args);
        // Docker Compose would read a $ as one of its variables
        Assert.DoesNotContain('$', N8nStartCommand.Script);
        Assert.EndsWith("exec tini -- /docker-entrypoint.sh", N8nStartCommand.Script);

        var env = await EnvOf(n8n.Resource);
        Assert.Equal("true", env["N8N_INSTANCE_OWNER_MANAGED_BY_ENV"]);
        Assert.Equal("owner@example.com", env["N8N_INSTANCE_OWNER_EMAIL"]);
        Assert.Equal("Ada", env["N8N_INSTANCE_OWNER_FIRST_NAME"]);
        Assert.Equal("Admin", env["N8N_INSTANCE_OWNER_LAST_NAME"]);
        Assert.Equal("Secret123", env["N8N_ASPIRE_OWNER_PASSWORD"]);
        // the hash is made in the container: n8n takes no plain password
        Assert.False(env.ContainsKey("N8N_INSTANCE_OWNER_PASSWORD_HASH"));
        Assert.Contains("N8N_INSTANCE_OWNER_PASSWORD_HASH", Decode(env["N8N_ASPIRE_SETUP"]));
    }

    [Fact]
    public async Task WithOwner_takes_secret_parameters_in_publish_mode()
    {
        var builder = PublishBuilder();
        var email = builder.AddParameter("admin-email");
        var password = builder.AddParameter("admin-password", secret: true);
        var n8n = builder.AddN8n("n8n").WithOwner(ReferenceExpression.Create($"{email}"), ReferenceExpression.Create($"{password}"));

        var env = await EnvOf(n8n.Resource, publishing: true);
        Assert.Equal("{admin-email.value}", env["N8N_INSTANCE_OWNER_EMAIL"]);
        Assert.Equal("{admin-password.value}", env["N8N_ASPIRE_OWNER_PASSWORD"]);
        Assert.Equal("/bin/sh", Entrypoint(n8n.Resource));
    }

    [Fact]
    public void WithAutoLogin_needs_the_owner()
    {
        var n8n = RunBuilder().AddN8n("n8n");

        Assert.Throws<InvalidOperationException>(() => n8n.WithAutoLogin(ReferenceExpression.Create($"http://proxy/oauth2/auth")));
    }

    [Fact]
    public async Task WithAutoLogin_ships_the_hook_and_its_addresses()
    {
        var builder = RunBuilder();
        var proxy = builder.AddContainer("n8n-signin", "oauth2-proxy/oauth2-proxy").WithHttpEndpoint(targetPort: 4180, name: "http");
        var signOut = "not yet";
        var n8n = builder.AddN8n("n8n").WithOwner("owner@example.com", "Secret123")
            .WithAutoLogin(ReferenceExpression.Create($"{proxy.GetEndpoint("http")}/oauth2/auth"), () => signOut);
        signOut = "https://auth.example.com/connect/endsession";

        var env = await EnvOf(n8n.Resource, publishing: true);
        Assert.Equal("{n8n-signin.bindings.http.url}/oauth2/auth", env["N8N_ASPIRE_LOGIN_VERIFY_URL"]);
        // read when the container starts, not when the app host is built
        Assert.Equal("https://auth.example.com/connect/endsession", env["N8N_ASPIRE_LOGIN_SIGNOUT_URL"]);
        var hook = Decode(env["N8N_ASPIRE_HOOK"]);
        Assert.Contains("/rest/login", hook);
        Assert.Contains("browser-id", hook);
        Assert.Equal(1, n8n.Resource.Annotations.OfType<CommandLineArgsCallbackAnnotation>().Count());
    }

    [Fact]
    public void ExternalPathPatterns_let_webhooks_forms_and_mcp_through()
    {
        Assert.Equal(
            ["^/webhook/", "^/webhook-test/", "^/webhook-waiting/", "^/form/", "^/form-test/", "^/form-waiting/", "^/mcp/", "^/mcp-test/", "^/healthz"],
            N8nAutoLoginExtensions.ExternalPathPatterns);
    }

    [Fact]
    public async Task WithCredential_passes_resolved_values_in_variables_of_their_own()
    {
        var builder = PublishBuilder();
        var key = builder.AddParameter("api-key", secret: true);
        var n8n = builder.AddN8n("n8n")
            .WithCredential("api0000000000001", "App API", "httpHeaderAuth", new Dictionary<string, object>
            {
                ["name"] = "X-Api-Key",
                ["value"] = ReferenceExpression.Create($"cwk_{key}"),
            })
            .WithCredential("ollama0000000001", "Ollama", "ollamaApi", new Dictionary<string, object> { ["baseUrl"] = "http://first" })
            // the same id replaces the credential
            .WithCredential("ollama0000000001", "Ollama", "ollamaApi", new Dictionary<string, object> { ["baseUrl"] = "http://ollama:11434" });

        var env = await EnvOf(n8n.Resource, publishing: true);
        using var credentials = JsonDocument.Parse(env["N8N_ASPIRE_CREDENTIALS"]);
        var all = credentials.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal("api0000000000001", all[0].GetProperty("id").GetString());
        Assert.Equal("httpHeaderAuth", all[0].GetProperty("type").GetString());
        Assert.Equal("X-Api-Key", all[0].GetProperty("data").GetProperty("name").GetString());
        var variable = all[0].GetProperty("data").GetProperty("value").GetProperty("env").GetString()!;
        Assert.Equal("cwk_{api-key.value}", env[variable]);
        Assert.StartsWith("N8N_ASPIRE_", variable);   // unset before n8n starts
        Assert.Equal("http://ollama:11434", all[1].GetProperty("data").GetProperty("baseUrl").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("has-dash")]
    [InlineData("0123456789012345678901234567890123456")]
    public void WithCredential_refuses_ids_n8n_cannot_keep(string id)
    {
        var n8n = RunBuilder().AddN8n("n8n");

        Assert.ThrowsAny<ArgumentException>(() => n8n.WithCredential(id, "x", "httpHeaderAuth", new Dictionary<string, object>()));
    }

    [Fact]
    public void WithDataVolume_replaces_the_local_bind_mount()
    {
        var n8n = RunBuilder().AddN8n("n8n").WithDataVolume("myapp-n8n-data");

        var mount = Assert.Single(n8n.Resource.Annotations.OfType<ContainerMountAnnotation>(), m => m.Target == "/home/node/.n8n");
        Assert.Equal(ContainerMountType.Volume, mount.Type);
        Assert.Equal("myapp-n8n-data", mount.Source);
        Assert.Null(n8n.Resource.DataBindMountPath);
    }

    [Fact]
    public async Task Seeded_workflows_exported_as_active_are_published_after_the_import()
    {
        var n8n = RunBuilder().AddN8n("n8n").WithWorkflowContents(
            """{ "id": "flow0000000001", "name": "On", "active": true, "nodes": [], "connections": {} }""",
            """{ "id": "flow0000000002", "name": "Off", "active": false, "nodes": [], "connections": {} }""");

        var import = Assert.Single(n8n.ApplicationBuilder.Resources, r => r.Name == "n8n-import");
        var script = (await ArgsOf(import))[1];
        Assert.Contains("n8n import:workflow --separate", script);
        Assert.Contains("n8n publish:workflow --id=flow0000000001", script);
        Assert.DoesNotContain("flow0000000002", script);
        Assert.True(script.IndexOf("import:workflow", StringComparison.Ordinal) < script.IndexOf("publish:workflow", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "id": "abc123", "active": true }""", "abc123")]
    [InlineData("""{ "id": "abc123", "active": false }""", null)]
    [InlineData("""{ "id": "abc 123", "active": true }""", null)]
    [InlineData("""{ "active": true }""", null)]
    [InlineData("""[]""", null)]
    [InlineData("""not json""", null)]
    public void ActiveWorkflowId_reads_only_active_workflows_with_a_plain_id(string json, string? expected)
    {
        Assert.Equal(expected, N8nImportExtensions.ActiveWorkflowId(json));
    }

    [Fact]
    public void The_embedded_scripts_are_the_ones_in_the_content_folder()
    {
        foreach (var name in new[] { "setup.js", "auto-login.js" })
        {
            using var stream = typeof(N8nResource).Assembly.GetManifestResourceStream($"N8n/{name}");
            Assert.NotNull(stream);
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Content", name)), new StreamReader(stream).ReadToEnd());
        }
    }

    // the hook and the setup script run in node: the harnesses drive them against a fake n8n, a fake forward-auth endpoint and a stub CLI
    [Theory]
    [InlineData("auto-login.harness.js", "auto-login.js")]
    [InlineData("setup.harness.js", "setup.js")]
    public void The_container_scripts_pass_their_harness(string harness, string script)
    {
        if (!NodeAvailable())
        {
            return; // ponytail: no node on the machine, nothing to run the scripts with; CI images have it
        }

        var start = new ProcessStartInfo("node", [Path.Combine(AppContext.BaseDirectory, harness), Path.Combine(AppContext.BaseDirectory, "Content", script)])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000), "the harness did not finish");
        Assert.True(process.ExitCode == 0, $"{output.Result}\n{error.Result}");
        Assert.Contains("all checks passed", output.Result);
    }

    private static bool NodeAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true });
            process!.WaitForExit(10_000);
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
