using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence.Configurations;

// 建表 SQL 在 MigrationsSql/20261129_ai_review_and_export.sql，還沒執行。

public sealed class AiReviewConsentRecordConfiguration : IEntityTypeConfiguration<AiReviewConsentRecord>
{
    public void Configure(EntityTypeBuilder<AiReviewConsentRecord> builder)
    {
        builder.ToTable("ai_review_consents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasMaxLength(16).IsRequired();
        builder.Property(x => x.At).HasColumnName("at");
        builder.HasIndex(x => new { x.UserId, x.At });
    }
}

public sealed class DataExportRecordConfiguration : IEntityTypeConfiguration<DataExportRecord>
{
    public void Configure(EntityTypeBuilder<DataExportRecord> builder)
    {
        builder.ToTable("data_exports");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        builder.Property(x => x.Payload).HasColumnName("payload");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        builder.HasIndex(x => new { x.UserId, x.CreatedAt });
    }
}
