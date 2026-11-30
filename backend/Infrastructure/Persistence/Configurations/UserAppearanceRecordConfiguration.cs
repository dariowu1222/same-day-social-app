using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence.Configurations;

/// <summary>user_appearance 表。建表 SQL 在 MigrationsSql/20261129_user_appearance.sql，還沒執行。</summary>
public sealed class UserAppearanceRecordConfiguration : IEntityTypeConfiguration<UserAppearanceRecord>
{
    public void Configure(EntityTypeBuilder<UserAppearanceRecord> builder)
    {
        builder.ToTable("user_appearance");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Type).HasColumnName("type").HasMaxLength(16).IsRequired();
        builder.Property(x => x.ItemId).HasColumnName("item_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(x => new { x.UserId, x.Type }).IsUnique();
    }
}
