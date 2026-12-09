using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Builders;
using Xunit;

namespace Nextended.Aspire.Hosting.N8n.Tests;

public class N8nDatabaseTests
{
    private static IDistributedApplicationBuilder Builder()
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions { Args = [] });
        builder.Configuration["DcpPublisher:CliPath"] = "unused";
        builder.Configuration["DcpPublisher:DashboardPath"] = "unused";
        return builder;
    }

    private static IEnumerable<string> Waits(IResource resource) =>
        resource.Annotations.OfType<WaitAnnotation>().Select(w => w.Resource.Name);

    [Fact]
    public void A_database_on_another_server_replaces_the_automatic_one_and_its_waits()
    {
        var builder = Builder();
        var shared = builder.AddPostgres("shared-pg");
        var n8n = builder.AddN8n("n8n");
        Assert.Contains(builder.Resources, r => r.Name == "n8n-pg");

        n8n.WithDatabase(shared);

        // nothing waits for a resource that is no longer part of the app (n8n stayed "Waiting for dependencies: n8n-pg")
        var names = builder.Resources.Select(r => r.Name).ToHashSet();
        Assert.All(Waits(n8n.Resource), wait => Assert.Contains(wait, names));
        Assert.DoesNotContain("n8n-pg", names);
        Assert.Contains("n8n-db", Waits(n8n.Resource));
        var database = Assert.Single(builder.Resources.OfType<PostgresDatabaseResource>(), d => d.Name == "n8n-db");
        Assert.Equal("shared-pg", database.Parent.Name);
    }

    [Fact]
    public void Sqlite_removes_the_automatic_server_and_every_wait_on_it()
    {
        var builder = Builder();
        var n8n = builder.AddN8n("n8n").WithSqlite();

        var names = builder.Resources.Select(r => r.Name).ToHashSet();
        Assert.All(Waits(n8n.Resource), wait => Assert.Contains(wait, names));
        Assert.DoesNotContain("n8n-pg", names);
        Assert.True(n8n.Resource.UsesSqlite);
    }
}
