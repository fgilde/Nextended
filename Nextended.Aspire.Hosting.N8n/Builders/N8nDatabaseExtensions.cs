using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Nextended.Aspire.Hosting.N8n.Resources;
using static Nextended.Aspire.Hosting.N8n.Helpers.N8nLogger;

namespace Nextended.Aspire.Hosting.N8n.Builders;

/// <summary>
/// Provides extension methods for configuring the n8n database backend.
/// </summary>
public static class N8nDatabaseExtensions
{
    /// <summary>
    /// Configures n8n to use an existing Aspire PostgreSQL database resource instead of the
    /// auto-created backend. The auto-created PostgreSQL container (if any) is removed.
    /// Call this before <c>WithQueueMode()</c>.
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="database">The PostgreSQL database resource n8n should connect to.</param>
    public static IResourceBuilder<N8nResource> WithDatabase(
        this IResourceBuilder<N8nResource> builder,
        IResourceBuilder<PostgresDatabaseResource> database)
    {
        ArgumentNullException.ThrowIfNull(database);

        RemoveAutoDatabase(builder);

        var resource = builder.Resource;
        resource.Database = database;
        resource.UsesSqlite = false;
        resource.OwnsDatabase = false;

        builder.WaitFor(database);
        LogInformation($"n8n '{resource.Name}' uses external database '{database.Resource.Name}'.");
        return builder;
    }

    /// <summary>
    /// Configures n8n to use a database on an existing Aspire PostgreSQL server resource.
    /// A logical database is added to the server and used as the n8n backend.
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="postgresServer">The PostgreSQL server resource.</param>
    /// <param name="databaseName">The name of the database to create/use. Default: "n8n".</param>
    public static IResourceBuilder<N8nResource> WithDatabase(
        this IResourceBuilder<N8nResource> builder,
        IResourceBuilder<PostgresServerResource> postgresServer,
        string databaseName = N8nBuilderExtensions.Defaults.DatabaseName)
    {
        ArgumentNullException.ThrowIfNull(postgresServer);
        // the automatic database has the same name: gone first, or the new one is refused as a duplicate
        RemoveAutoDatabase(builder);
        var database = postgresServer.AddDatabase($"{builder.Resource.Name}-db", databaseName);
        return builder.WithDatabase(database);
    }

    /// <summary>
    /// n8n connects as a role of its own that owns its database only, instead of the server's admin (with a shared server the admin of every database there).
    /// The start command creates the role (or sets its password), creates the database when it is missing (publish mode: Aspire creates no databases there)
    /// and hands it what an admin created in it, with the server's admin credentials; those are removed before n8n starts, so no workflow sees them.
    /// The workflow import of <c>WithWorkflows</c> still runs as the admin (its objects move to the role on the next start).
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    /// <param name="password">The role's password (a secret parameter, stable).</param>
    /// <param name="role">The role name. Default "n8n".</param>
    public static IResourceBuilder<N8nResource> WithDatabaseRole(
        this IResourceBuilder<N8nResource> builder,
        IResourceBuilder<ParameterResource> password,
        string role = N8nBuilderExtensions.Defaults.DatabaseName)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        if (role.Length > 63 || !role.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
            throw new ArgumentException($"A role name is up to 63 lower case letters, digits and underscores — {role}", nameof(role));

        builder.Resource.DatabaseRole = role;
        builder.Resource.DatabaseRolePassword = password.Resource;
        N8nStartCommand.Ensure(builder);
        return builder;
    }

    /// <summary>
    /// Configures n8n to use the bundled SQLite database instead of PostgreSQL.
    /// The auto-created PostgreSQL container (if any) is removed. Data is persisted in the
    /// n8n data directory (bind mount locally, volume in publish mode).
    /// </summary>
    /// <param name="builder">The n8n resource builder.</param>
    public static IResourceBuilder<N8nResource> WithSqlite(
        this IResourceBuilder<N8nResource> builder)
    {
        RemoveAutoDatabase(builder);
        builder.Resource.UsesSqlite = true;
        LogInformation($"n8n '{builder.Resource.Name}' uses the bundled SQLite database.");
        return builder;
    }

    /// <summary>
    /// Removes the PostgreSQL backend that <c>AddN8n</c> created automatically, including the
    /// matching <see cref="WaitAnnotation"/> on the n8n resource. No-op for an external database.
    /// </summary>
    private static void RemoveAutoDatabase(IResourceBuilder<N8nResource> builder)
    {
        var resource = builder.Resource;
        if (!resource.OwnsDatabase)
            return;

        var app = builder.ApplicationBuilder;

        // the waits on the automatic database and on its server: left behind, n8n would wait for a resource that never starts
        var removed = new HashSet<IResource>();
        if (resource.Database is { } autoDb)
            removed.Add(autoDb.Resource);
        if (resource.PostgresServer is { } autoServer)
            removed.Add(autoServer.Resource);

        var staleWaits = resource.Annotations
            .OfType<WaitAnnotation>()
            .Where(w => removed.Contains(w.Resource))
            .Cast<IResourceAnnotation>()
            .ToList();
        foreach (var annotation in staleWaits)
            resource.Annotations.Remove(annotation);

        foreach (var stale in removed)
            app.Resources.Remove(stale);

        resource.Database = null;
        resource.PostgresServer = null;
        resource.OwnsDatabase = false;
    }
}
