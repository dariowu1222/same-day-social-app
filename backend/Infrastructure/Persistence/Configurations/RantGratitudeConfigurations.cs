using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence.Configurations;

// 建表 SQL 在 MigrationsSql/20261129_rant_gratitude.sql，還沒在正式資料庫執行。
// 付費功能（這一整組，含免費的感謝與收藏）關閉時沒有任何程式碰這三張表。

public sealed class RantReplyThankRecordConfiguration : IEntityTypeConfiguration<RantReplyThankRecord>
{
    public void Configure(EntityTypeBuilder<RantReplyThankRecord> builder)
    {
        builder.ToTable("rant_reply_thanks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.RantPostId).HasColumnName("rant_post_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.RantReplyId).HasColumnName("rant_reply_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ThankerId).HasColumnName("thanker_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReplyAuthorId).HasColumnName("reply_author_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PresetId).HasColumnName("preset_id").HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(x => x.RantReplyId).IsUnique();
        builder.HasIndex(x => x.ReplyAuthorId);
    }
}

public sealed class RantReplyBookmarkRecordConfiguration : IEntityTypeConfiguration<RantReplyBookmarkRecord>
{
    public void Configure(EntityTypeBuilder<RantReplyBookmarkRecord> builder)
    {
        builder.ToTable("rant_reply_bookmarks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.RantPostId).HasColumnName("rant_post_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.RantReplyId).HasColumnName("rant_reply_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReplyAuthorId).HasColumnName("reply_author_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(x => new { x.UserId, x.RantReplyId }).IsUnique();
        builder.HasIndex(x => x.ReplyAuthorId);
    }
}

public sealed class RantCardDismissalRecordConfiguration : IEntityTypeConfiguration<RantCardDismissalRecord>
{
    public void Configure(EntityTypeBuilder<RantCardDismissalRecord> builder)
    {
        builder.ToTable("rant_card_dismissals");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        builder.Property(x => x.UserId).HasColumnName("user_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.RantPostId).HasColumnName("rant_post_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(x => new { x.UserId, x.RantPostId }).IsUnique();
    }
}
