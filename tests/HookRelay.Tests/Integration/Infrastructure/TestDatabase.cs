using HookRelay.Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Tests.Integration.Infrastructure;

/// <summary>A uniquely named, fully migrated database dropped on dispose.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _serverConnectionString;
    private readonly string _name;

    private TestDatabase(string serverConnectionString, string name, string connectionString)
    {
        _serverConnectionString = serverConnectionString;
        _name = name;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync(SqlServerFixture sql)
    {
        var name = "hr_" + Guid.NewGuid().ToString("N");
        var builder = new SqlConnectionStringBuilder(sql.ConnectionString) { InitialCatalog = name };
        var db = new TestDatabase(sql.ConnectionString, name, builder.ConnectionString);
        await using var ctx = db.NewContext();
        await ctx.Database.MigrateAsync();
        return db;
    }

    public AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);

    public async ValueTask DisposeAsync()
    {
        await using var conn = new SqlConnection(_serverConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}];";
        await cmd.ExecuteNonQueryAsync();
    }
}
