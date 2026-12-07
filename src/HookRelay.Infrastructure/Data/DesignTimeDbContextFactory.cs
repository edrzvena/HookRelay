using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HookRelay.Infrastructure.Data;

/// <summary>Lets `dotnet ef` build the context without starting a host. Connection string is only used for tooling.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=HookRelayDesignTime;Trusted_Connection=True;TrustServerCertificate=True")
            .Options);
}
