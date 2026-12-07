using Testcontainers.MsSql;

namespace HookRelay.Tests.Integration.Infrastructure;

/// <summary>One SQL Server container per test run, shared by every test in the "sql" collection.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    // Keep in sync with docker-compose (Task 14 pins the exact CU).
    public const string Image = "mcr.microsoft.com/mssql/server:2022-latest";

    private readonly MsSqlContainer _container = new MsSqlBuilder(Image)
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

[CollectionDefinition("sql")]
public class SqlCollection : ICollectionFixture<SqlServerFixture>;
