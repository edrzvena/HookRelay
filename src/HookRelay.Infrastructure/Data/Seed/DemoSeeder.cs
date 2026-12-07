using HookRelay.Core.Entities;
using HookRelay.Infrastructure.Options;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HookRelay.Infrastructure.Data.Seed;

/// <summary>
/// Creates the demo endpoint when <see cref="SeedOptions.Enabled"/> is set and no endpoint owns its token yet.
/// Existing endpoints are never modified. Safe to run from several hosts at once: the unique index on
/// <c>Token</c> decides the race and the loser's duplicate-key error is swallowed.
/// </summary>
public sealed class DemoSeeder(
    AppDbContext db, IOptions<SeedOptions> options, TimeProvider time, ILogger<DemoSeeder> logger)
{
    // SQL Server: 2601 = duplicate key in unique index, 2627 = unique constraint violation.
    private const int DuplicateKeyInIndex = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task SeedAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Enabled) return;

        if (string.IsNullOrWhiteSpace(o.Token) || string.IsNullOrWhiteSpace(o.TargetUrl))
            throw new InvalidOperationException(
                $"{SeedOptions.SectionName} is enabled but Token or TargetUrl is empty.");

        if (await db.Endpoints.AnyAsync(e => e.Token == o.Token, ct))
        {
            logger.LogInformation("Demo endpoint with token {Token} already exists; nothing to seed", o.Token);
            return;
        }

        db.Endpoints.Add(new WebhookEndpoint
        {
            Name = o.Name,
            Token = o.Token,
            TargetUrl = o.TargetUrl,
            CreatedAt = time.GetUtcNow().UtcDateTime
        });

        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Seeded demo endpoint {Name} with token {Token}", o.Name, o.Token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException
                                           {
                                               Number: DuplicateKeyInIndex or UniqueConstraintViolation
                                           })
        {
            logger.LogInformation("Demo endpoint with token {Token} was created concurrently; nothing to seed", o.Token);
        }
    }
}
