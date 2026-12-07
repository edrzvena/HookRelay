using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HookRelay.Infrastructure.Data.Configurations;

public class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    /// <summary>Statuses a worker may claim, as the SQL literals EF stores (enum names via HasConversion&lt;string&gt;()).</summary>
    public const string ClaimableStatusesSql = $"N'{nameof(EventStatus.Pending)}', N'{nameof(EventStatus.Retrying)}'";

    /// <summary>
    /// Queue index for the claim: only claimable rows, ordered by due time, so <c>TOP (n) ... ORDER BY NextAttemptAt</c>
    /// reads (and UPDLOCKs) just the rows it claims instead of sorting, and locking, every candidate.
    /// </summary>
    public const string ClaimIndexName = "IX_Events_Claimable_NextAttemptAt";

    public void Configure(EntityTypeBuilder<WebhookEvent> b)
    {
        b.ToTable("Events");
        b.HasKey(e => e.Id);
        b.Property(e => e.Method).HasMaxLength(16).IsRequired();
        b.Property(e => e.Path).HasMaxLength(2048).IsRequired();
        b.Property(e => e.QueryString).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(e => e.Headers).HasColumnType("nvarchar(max)")
            .HasConversion(HeaderListJson.Converter(), HeaderListJson.Comparer());
        b.Property(e => e.Body).HasColumnType("varbinary(max)");
        b.Property(e => e.ContentType).HasMaxLength(256);
        b.Property(e => e.SourceIp).HasMaxLength(64);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.NextTrigger).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.LockedBy).HasMaxLength(128);
        b.Property(e => e.LastError).HasMaxLength(2000);
        b.Property(e => e.IsTest).HasDefaultValue(false);
        b.Property(e => e.RowVersion).IsRowVersion();

        b.HasOne(e => e.Endpoint).WithMany().HasForeignKey(e => e.EndpointId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(e => e.Attempts).WithOne().HasForeignKey(a => a.EventId).OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(e => new { e.Status, e.NextAttemptAt }).HasDatabaseName("IX_Events_Status_NextAttemptAt");
        b.HasIndex(e => e.NextAttemptAt).HasDatabaseName(ClaimIndexName)
            .HasFilter($"[Status] IN ({ClaimableStatusesSql})");
        b.HasIndex(e => new { e.EndpointId, e.ReceivedAt }).HasDatabaseName("IX_Events_EndpointId_ReceivedAt");
        b.HasIndex(e => e.ReceivedAt).HasDatabaseName("IX_Events_ReceivedAt");
    }
}
