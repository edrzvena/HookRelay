using HookRelay.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HookRelay.Infrastructure.Data.Configurations;

public class DeliveryAttemptConfiguration : IEntityTypeConfiguration<DeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<DeliveryAttempt> b)
    {
        b.ToTable("DeliveryAttempts");
        b.HasKey(a => a.Id);
        b.Property(a => a.Trigger).HasConversion<string>().HasMaxLength(16);
        b.Property(a => a.Outcome).HasConversion<string>().HasMaxLength(16);
        b.Property(a => a.ResponseHeaders).HasColumnType("nvarchar(max)")
            .HasConversion(HeaderListJson.Converter(), HeaderListJson.Comparer());
        b.Property(a => a.ResponseBody).HasColumnType("nvarchar(max)");
        b.Property(a => a.ErrorMessage).HasMaxLength(2000);
        b.HasIndex(a => new { a.EventId, a.AttemptNumber }).HasDatabaseName("IX_DeliveryAttempts_EventId_AttemptNumber");
    }
}
