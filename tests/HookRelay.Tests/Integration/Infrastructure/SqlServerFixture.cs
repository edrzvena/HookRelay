using Testcontainers.MsSql;

namespace HookRelay.Tests.Integration.Infrastructure;

/// <summary>One SQL Server container per test run, shared by every test in the "sql" collection.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    // Same image as docker-compose.yml; keep the two in sync.
    public const string Image = "mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04";

    private readonly MsSqlContainer _container = new MsSqlBuilder(Image)
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

[CollectionDefinition("sql")]
public class SqlCollection : ICollectionFixture<SqlServerFixture>;
