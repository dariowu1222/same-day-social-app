using Microsoft.EntityFrameworkCore;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<UserRecord> Users => Set<UserRecord>();
    public DbSet<AuthAccountRecord> AuthAccounts => Set<AuthAccountRecord>();
    public DbSet<RegistrationVerificationTokenRecord> RegistrationVerificationTokens => Set<RegistrationVerificationTokenRecord>();
    public DbSet<PasswordResetTokenRecord> PasswordResetTokens => Set<PasswordResetTokenRecord>();
    public DbSet<TodayEntryRecord> TodayEntries => Set<TodayEntryRecord>();
    public DbSet<MatchRecordEntity> Matches => Set<MatchRecordEntity>();
    public DbSet<RantPostRecord> RantPosts => Set<RantPostRecord>();
    public DbSet<RantReplyRecord> RantReplies => Set<RantReplyRecord>();
    public DbSet<RantReactionRecord> RantReactions => Set<RantReactionRecord>();
    public DbSet<RantReportRecord> RantReports => Set<RantReportRecord>();
    public DbSet<SocialTaskRecord> Tasks => Set<SocialTaskRecord>();
    public DbSet<TaskParticipantRecord> TaskParticipants => Set<TaskParticipantRecord>();
    public DbSet<ChatRoomRecord> ChatRooms => Set<ChatRoomRecord>();
    public DbSet<ChatRoomUserRecord> ChatRoomUsers => Set<ChatRoomUserRecord>();
    public DbSet<ChatMessageRecord> ChatMessages => Set<ChatMessageRecord>();
    public DbSet<ChatMemberSettingRecord> ChatMemberSettings => Set<ChatMemberSettingRecord>();
    public DbSet<UserBlockRecord> UserBlocks => Set<UserBlockRecord>();
    public DbSet<ChatReportRecord> ChatReports => Set<ChatReportRecord>();
    public DbSet<UserSettingRecord> UserSettings => Set<UserSettingRecord>();
    public DbSet<NotificationRecord> Notifications => Set<NotificationRecord>();
    public DbSet<ReportRecord> Reports => Set<ReportRecord>();
    public DbSet<ModerationAuditRecord> ModerationAudits => Set<ModerationAuditRecord>();
    public DbSet<AdminLoginCodeRecord> AdminLoginCodes => Set<AdminLoginCodeRecord>();
    public DbSet<AdminSessionRecord> AdminSessions => Set<AdminSessionRecord>();
    public DbSet<AccountSanctionRecord> AccountSanctions => Set<AccountSanctionRecord>();
    public DbSet<DeviceTokenRecord> DeviceTokens => Set<DeviceTokenRecord>();
    public DbSet<PushDigestStateRecord> PushDigestStates => Set<PushDigestStateRecord>();
    public DbSet<AiUsageLogRecord> AiUsageLogs => Set<AiUsageLogRecord>();
    public DbSet<AppSettingRecord> AppSettings => Set<AppSettingRecord>();

    /// <summary>付費功能的購買紀錄。表還沒在正式資料庫建立；付費功能關閉時沒有程式碰它。</summary>
    public DbSet<PurchaseRecord> Purchases => Set<PurchaseRecord>();

    // 樹洞的感謝、收藏、收起卡片。表還沒在正式資料庫建立；付費功能關閉時沒有程式碰它們。
    public DbSet<RantReplyThankRecord> RantReplyThanks => Set<RantReplyThankRecord>();
    public DbSet<RantReplyBookmarkRecord> RantReplyBookmarks => Set<RantReplyBookmarkRecord>();
    public DbSet<RantCardDismissalRecord> RantCardDismissals => Set<RantCardDismissalRecord>();

    /// <summary>回顧成品（每月心情卡、年度回顧冊）。表還沒在正式資料庫建立。</summary>
    public DbSet<ReviewArtifactRecord> ReviewArtifacts => Set<ReviewArtifactRecord>();

    /// <summary>每個人目前套用的外觀。表還沒在正式資料庫建立。</summary>
    public DbSet<UserAppearanceRecord> UserAppearances => Set<UserAppearanceRecord>();

    // AI 月回顧的同意紀錄、原始資料匯出。表還沒在正式資料庫建立。
    public DbSet<AiReviewConsentRecord> AiReviewConsents => Set<AiReviewConsentRecord>();
    public DbSet<DataExportRecord> DataExports => Set<DataExportRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
