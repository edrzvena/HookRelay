using System.Data;
using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Mappers;
using HookRelay.Infrastructure.Data;
using HookRelay.Infrastructure.Data.Configurations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace HookRelay.Infrastructure.Repositories;

/// <remarks>
/// Claim, complete and release are atomic concurrency operations and run directly against the database
/// (raw SQL / ExecuteUpdate) instead of through <see cref="IUnitOfWork"/>; see the documented R9 deviation.
/// </remarks>
public class EventRepository(AppDbContext db) : IEventRepository
{
    // Same generator EF uses for Guid keys on SQL Server, so attempt ids stay ordered for the clustered index.
    private static readonly SequentialGuidValueGenerator AttemptIds = new();

    // One statement: the CTE picks and locks the rows (UPDLOCK; READPAST skips rows other workers hold;
    // ROWLOCK prevents page locks that would hide unrelated rows), the UPDATE claims them, and OUTPUT
    // returns everything the worker needs. A single statement is atomic on its own (no explicit transaction
    // needed) and Events is touched exactly once, so there is no follow-up read of locked rows to block or
    // deadlock on. TargetUrl comes from a FROM-clause join because OUTPUT may not read inserted.* columns of a
    // base table that is not being modified.
    //
    // UPDLOCK holds a lock on every row the plan *reads*, so the plan must read only the rows it claims:
    // the filtered claim index yields due rows already in NextAttemptAt order and TOP stops after the batch.
    // A plan that sorts all candidates would U-lock every one of them and other workers would READPAST into
    // an empty result. The statuses are literals (shared with the index filter) because a filtered index
    // cannot be matched against parameters; the INDEX hint pins this access path regardless of statistics.
    private const string ClaimSql = $"""
        WITH due AS (
            SELECT TOP (@batch)
                e.Id, e.EndpointId, e.Method, e.[Path], e.QueryString, e.Headers, e.Body, e.ContentType,
                e.AttemptCount, e.CycleAttemptCount, e.NextTrigger, e.NextAttemptAt, e.IsTest,
                e.[Status], e.LockedBy, e.LockedUntil
            FROM [relay].[Events] e WITH (UPDLOCK, READPAST, ROWLOCK, INDEX({WebhookEventConfiguration.ClaimIndexName}))
            JOIN [relay].[Endpoints] p ON p.Id = e.EndpointId
            WHERE e.[Status] IN ({WebhookEventConfiguration.ClaimableStatusesSql})
              AND e.NextAttemptAt <= @now
              AND p.IsPaused = 0
              AND p.ArchivedAt IS NULL
            ORDER BY e.NextAttemptAt)
        UPDATE d
        SET [Status] = @delivering, LockedBy = @workerId, LockedUntil = @leaseUntil
        OUTPUT inserted.Id, inserted.EndpointId, ep.TargetUrl, inserted.Method, inserted.[Path],
               inserted.QueryString, inserted.Headers, inserted.Body, inserted.ContentType, inserted.AttemptCount,
               inserted.CycleAttemptCount, inserted.NextTrigger, inserted.NextAttemptAt, inserted.IsTest
        FROM due d
        JOIN [relay].[Endpoints] ep ON ep.Id = d.EndpointId;
        """;

    private const int MaxErrorLength = 2000;

    private const string InsertAttemptSql = """
        INSERT INTO [relay].[DeliveryAttempts]
            ([Id], [EventId], [AttemptNumber], [Trigger], [StartedAt], [DurationMs], [Outcome], [StatusCode],
             [ResponseHeaders], [ResponseBody], [ResponseBodyTruncated], [ErrorMessage], [ScheduledNextAttemptAt])
        VALUES
            (@id, @eventId, @attemptNumber, @trigger, @startedAt, @durationMs, @outcome, @statusCode,
             @responseHeaders, @responseBody, @responseBodyTruncated, @errorMessage, @scheduledNextAttemptAt);
        """;

    public void Add(WebhookEvent evt) => db.Events.Add(evt);

    public async Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(
        string workerId, int batchSize, DateTime nowUtc, DateTime leaseUntilUtc, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var rows = await db.Database.SqlQueryRaw<ClaimedRow>(ClaimSql,
                Param("@batch", SqlDbType.Int, batchSize),
                Param("@delivering", SqlDbType.NVarChar, nameof(EventStatus.Delivering), 16),
                Param("@now", SqlDbType.DateTime2, nowUtc),
                // No explicit size: an over-long id must fail loudly, not be silently cut (it would never match again).
                Param("@workerId", SqlDbType.NVarChar, workerId),
                Param("@leaseUntil", SqlDbType.DateTime2, leaseUntilUtc))
            .ToListAsync(ct);

        // OUTPUT rows come back in no particular order.
        return rows
            .OrderBy(r => r.NextAttemptAt).ThenBy(r => r.Id)
            .Select(r => new ClaimedEvent(
                r.Id, r.EndpointId, r.TargetUrl, r.Method, r.Path, r.QueryString,
                HeaderListJson.Deserialize(r.Headers), r.Body, r.ContentType,
                r.AttemptCount, r.CycleAttemptCount, Enum.Parse<AttemptTrigger>(r.NextTrigger), r.IsTest))
            .ToList();
    }

    public async Task<bool> CompleteAttemptAsync(
        DeliveryAttempt attempt, EventOutcomeUpdate update, string workerId, CancellationToken ct)
    {
        // LastError is nvarchar(2000): a longer value would fail the UPDATE and roll back the attempt, so the
        // event would be retried forever without a recorded attempt.
        if (update.LastError is { Length: > MaxErrorLength } longError)
            update = update with { LastError = longError[..MaxErrorLength] };

        if (attempt.Id == Guid.Empty) attempt.Id = AttemptIds.Next(null!);   // the generator ignores the entry

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // Event first: take the row's exclusive lock before touching the child table.
        var updated = await db.Events
            .Where(e => e.Id == attempt.EventId && e.Status == EventStatus.Delivering && e.LockedBy == workerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, update.Status)
                .SetProperty(e => e.AttemptCount, update.AttemptCount)
                .SetProperty(e => e.CycleAttemptCount, update.CycleAttemptCount)
                .SetProperty(e => e.NextAttemptAt, update.NextAttemptAt)
                .SetProperty(e => e.DeliveredAt, update.DeliveredAt)
                .SetProperty(e => e.LastError, update.LastError)
                .SetProperty(e => e.NextTrigger, AttemptTrigger.Automatic)
                .SetProperty(e => e.LockedBy, (string?)null)
                .SetProperty(e => e.LockedUntil, (DateTime?)null), ct);

        // Every attempt is recorded, even when a late worker lost its lease.
        await db.Database.ExecuteSqlRawAsync(InsertAttemptSql, [
            Param("@id", SqlDbType.UniqueIdentifier, attempt.Id),
            Param("@eventId", SqlDbType.UniqueIdentifier, attempt.EventId),
            Param("@attemptNumber", SqlDbType.Int, attempt.AttemptNumber),
            Param("@trigger", SqlDbType.NVarChar, attempt.Trigger.ToString(), 16),
            Param("@startedAt", SqlDbType.DateTime2, attempt.StartedAt),
            Param("@durationMs", SqlDbType.Int, attempt.DurationMs),
            Param("@outcome", SqlDbType.NVarChar, attempt.Outcome.ToString(), 16),
            Param("@statusCode", SqlDbType.Int, attempt.StatusCode),
            Param("@responseHeaders", SqlDbType.NVarChar, HeaderListJson.Serialize(attempt.ResponseHeaders), -1),
            Param("@responseBody", SqlDbType.NVarChar, attempt.ResponseBody, -1),
            Param("@responseBodyTruncated", SqlDbType.Bit, attempt.ResponseBodyTruncated),
            // Size = column length (nvarchar(2000)): SqlClient cuts a longer message to fit instead of failing the insert.
            Param("@errorMessage", SqlDbType.NVarChar, attempt.ErrorMessage, MaxErrorLength),
            Param("@scheduledNextAttemptAt", SqlDbType.DateTime2, attempt.ScheduledNextAttemptAt),
        ], ct);

        await tx.CommitAsync(ct);
        return updated == 1;
    }

    public async Task ReleaseClaimAsync(Guid eventId, string workerId, DateTime nextAttemptAtUtc, CancellationToken ct) =>
        await db.Events
            .Where(e => e.Id == eventId && e.Status == EventStatus.Delivering && e.LockedBy == workerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EventStatus.Retrying)
                .SetProperty(e => e.NextAttemptAt, nextAttemptAtUtc)
                .SetProperty(e => e.LockedBy, (string?)null)
                .SetProperty(e => e.LockedUntil, (DateTime?)null), ct);

    public Task<WebhookEvent?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.Events.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<PagedResult<EventListItemDto>> GetPageAsync(EventFilter filter, CancellationToken ct)
    {
        var query = db.Events.AsNoTracking()
            .Where(e => (filter.Status == null || e.Status == filter.Status)
                        && (filter.EndpointId == null || e.EndpointId == filter.EndpointId));
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(e => e.ReceivedAt).ThenByDescending(e => e.Id)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize)
            .Select(e => new EventListItemDto(
                e.Id, e.EndpointId, e.Endpoint!.Name, e.ReceivedAt, e.Method, e.Path, e.Status, e.AttemptCount,
                e.NextAttemptAt, e.LastError, e.IsTest))
            .ToListAsync(ct);
        return new PagedResult<EventListItemDto>(items, filter.Page, filter.PageSize, total);
    }

    public async Task<EventDetailDto?> GetDetailAsync(Guid id, CancellationToken ct) =>
        (await db.Events.AsNoTracking()
            .Include(e => e.Endpoint).Include(e => e.Attempts)
            .FirstOrDefaultAsync(e => e.Id == id, ct))?.ToDetailDto();

    public async Task<DashboardStatsDto> GetStatsAsync(DateTime sinceUtc, CancellationToken ct)
    {
        var all = await db.Events.AsNoTracking()
            .GroupBy(e => e.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        var recent = await db.Events.AsNoTracking().Where(e => e.ReceivedAt >= sinceUtc)
            .GroupBy(e => e.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);

        int Recent(EventStatus s) => recent.FirstOrDefault(r => r.Status == s)?.Count ?? 0;
        var delivered = Recent(EventStatus.Delivered);
        var failed = Recent(EventStatus.Failed);
        return new DashboardStatsDto(
            StatusCounts.Complete(all.ToDictionary(r => r.Status, r => r.Count)),
            recent.Sum(r => r.Count), delivered, failed,
            delivered + failed == 0 ? null : (double)delivered / (delivered + failed));
    }

    public Task<int> RequeueFailedAsync(Guid endpointId, DateTime nowUtc, CancellationToken ct) =>
        db.Events
            .Where(e => e.EndpointId == endpointId && e.Status == EventStatus.Failed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EventStatus.Pending)
                .SetProperty(e => e.CycleAttemptCount, 0)
                .SetProperty(e => e.NextAttemptAt, nowUtc)
                .SetProperty(e => e.NextTrigger, AttemptTrigger.Replay)
                .SetProperty(e => e.DeliveredAt, (DateTime?)null)
                .SetProperty(e => e.LastError, (string?)null)
                .SetProperty(e => e.LockedBy, (string?)null)
                .SetProperty(e => e.LockedUntil, (DateTime?)null), ct);

    public Task<int> RecoverExpiredLeasesAsync(DateTime nowUtc, CancellationToken ct) =>
        db.Events
            .Where(e => e.Status == EventStatus.Delivering && e.LockedUntil < nowUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EventStatus.Retrying)
                .SetProperty(e => e.NextAttemptAt, nowUtc)
                .SetProperty(e => e.LockedBy, (string?)null)
                .SetProperty(e => e.LockedUntil, (DateTime?)null), ct);

    public Task<int> DeleteDeliveredOlderThanAsync(DateTime cutoffUtc, CancellationToken ct) =>
        db.Events
            .Where(e => e.Status == EventStatus.Delivered && e.DeliveredAt < cutoffUtc)
            .ExecuteDeleteAsync(ct);

    private static SqlParameter Param(string name, SqlDbType type, object? value, int size = 0)
    {
        var p = new SqlParameter(name, type) { Value = value ?? DBNull.Value };
        if (size != 0) p.Size = size;
        return p;
    }

    /// <summary>Shape of the claim statement's OUTPUT; mapped to <see cref="ClaimedEvent"/> in code.</summary>
    private sealed class ClaimedRow
    {
        public Guid Id { get; init; }
        public Guid EndpointId { get; init; }
        public string TargetUrl { get; init; } = string.Empty;
        public string Method { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public string QueryString { get; init; } = string.Empty;
        public string Headers { get; init; } = string.Empty;
        public byte[] Body { get; init; } = [];
        public string? ContentType { get; init; }
        public int AttemptCount { get; init; }
        public int CycleAttemptCount { get; init; }
        public string NextTrigger { get; init; } = string.Empty;
        public DateTime NextAttemptAt { get; init; }
        public bool IsTest { get; init; }
    }
}
