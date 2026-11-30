using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence.Configurations;

/// <summary>
/// purchases 表。建表 SQL 在 MigrationsSql/20261129_purchases.sql，還沒在正式資料庫執行——
/// 付費功能關閉時沒有任何程式會碰這張表，所以分支合併回 main 也不需要先建表。
/// </summary>
public sealed class PurchaseRecordConfiguration : IEntityTypeConfiguration<PurchaseRecord>
{
    public void Configure(EntityTypeBuilder<PurchaseRecord> builder)
    {
        builder.ToTable("purchases");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ProductId).HasColumnName("product_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PurchaseToken).HasColumnName("purchase_token").HasMaxLength(512).IsRequired();
        builder.Property(x => x.OrderId).HasColumnName("order_id").HasMaxLength(128);
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        builder.Property(x => x.PriceTwd).HasColumnName("price_twd");
        builder.Property(x => x.IsTrial).HasColumnName("is_trial");
        builder.Property(x => x.AutoRenew).HasColumnName("auto_renew");
        builder.Property(x => x.StartsAt).HasColumnName("starts_at");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        builder.Property(x => x.PriceLocked).HasColumnName("price_locked");
        builder.Property(x => x.GraceUntil).HasColumnName("grace_until");
        builder.Property(x => x.TrialReminderSentAt).HasColumnName("trial_reminder_sent_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(x => x.PurchaseToken).IsUnique();
        builder.HasIndex(x => x.UserId);
    }
}
