using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence.Configurations;

/// <summary>review_artifacts 表。建表 SQL 在 MigrationsSql/20261129_review_artifacts.sql，還沒執行。</summary>
public sealed class ReviewArtifactRecordConfiguration : IEntityTypeConfiguration<ReviewArtifactRecord>
{
    public void Configure(EntityTypeBuilder<ReviewArtifactRecord> builder)
    {
        builder.ToTable("review_artifacts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        builder.Property(x => x.Period).HasColumnName("period").HasMaxLength(16).IsRequired();
        builder.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(x => new { x.UserId, x.Kind, x.Period }).IsUnique();
    }
}
