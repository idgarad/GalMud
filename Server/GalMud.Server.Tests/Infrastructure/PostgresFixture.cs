using Testcontainers.PostgreSql;

namespace GalMud.Server.Tests.Infrastructure;

/// <summary>
/// Starts one disposable PostgreSQL container for the whole test run and removes it afterwards.
/// Tests isolate their data by using unique account names, so they can share the database.
/// Requires a running Docker engine.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine")
        .Build();

    /// <summary>Connection string of the running container. Valid only after <see cref="InitializeAsync"/>.</summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <inheritdoc />
    public Task InitializeAsync() => _container.StartAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>Shares one <see cref="PostgresFixture"/> across every test class in the collection.</summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresFixture>
{
    /// <summary>Collection name used by <c>[Collection]</c> attributes.</summary>
    public const string Name = "database";
}
