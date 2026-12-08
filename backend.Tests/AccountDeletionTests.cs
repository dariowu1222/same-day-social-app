using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Email;
using SameDaySocialApp.Infrastructure.Media;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 刪除帳號：申請後 30 天寬限期，期間登入可以復原；到期由 AccountPurgeService 真的刪。
///
/// 以前「刪除帳號」只是把暱稱改掉、帳號停用，Email、生日、貼文、訊息都還在——
/// 對外的刪除頁說會刪，實際上沒刪。這組測試釘的是兩邊都要成立：
/// 寬限期內什麼都還在（才能復原），期滿之後真的不在了（除了檢舉證據）。
/// </summary>
public sealed class AccountDeletionTests
{
    private const string Password = "Test-passw0rd";
    private const string Leaver = "user_leaver";
    private const string Friend = "user_friend";
    private const string Email = "user_leaver@example.com";
    private const string Room = "room_1";

    private static string Url(string folder, char c) => TestWorld.OwnMediaPrefix + folder + "/" + new string(c, 32) + ".jpg";

    // ── 申請與復原 ──

    [Fact]
    public void RequestingDeletionKeepsEverythingForTheGracePeriod()
    {
        var db = Seed(nameof(RequestingDeletionKeepsEverythingForTheGracePeriod));

        Assert.True(Auth(db).DeleteAccount(Leaver));

        var user = db.Users.Single(u => u.Id == Leaver);
        Assert.Equal(nameof(AccountStatus.DELETED), user.Status);
        Assert.Equal("小離", user.Nickname);
        Assert.NotNull(user.Birthday);
        Assert.NotNull(user.DeletionRequestedAt);
        Assert.Equal(AuthService.DeletionGraceDays,
            (int)Math.Round((user.PurgeAfter!.Value - user.DeletionRequestedAt!.Value).TotalDays));
        Assert.True(db.AuthAccounts.Single(a => a.UserId == Leaver).IsDisabled);
        Assert.Equal(2, db.ChatMessages.Count(m => m.SenderId == Leaver));
    }

    /// <summary>再按一次刪除不會把期限往後推</summary>
    [Fact]
    public void RequestingAgainDoesNotExtendTheDeadline()
    {
        var db = Seed(nameof(RequestingAgainDoesNotExtendTheDeadline));
        var auth = Auth(db);
        auth.DeleteAccount(Leaver);
        var first = db.Users.Single(u => u.Id == Leaver).PurgeAfter;

        auth.DeleteAccount(Leaver);

        Assert.Equal(first, db.Users.Single(u => u.Id == Leaver).PurgeAfter);
    }

    [Fact]
    public async Task LoggingInDuringTheGracePeriodAsksBeforeRestoring()
    {
        var db = Seed(nameof(LoggingInDuringTheGracePeriodAsksBeforeRestoring));
        var auth = Auth(db);
        auth.DeleteAccount(Leaver);

        var asked = await auth.LoginAsync(new LoginCommand(Email, Password), CancellationToken.None);

        Assert.Equal("ACCOUNT_PENDING_DELETION", asked.Code);
        Assert.Equal(nameof(AccountStatus.DELETED), db.Users.Single(u => u.Id == Leaver).Status);

        var restored = await auth.LoginAsync(new LoginCommand(Email, Password, Restore: true), CancellationToken.None);

        Assert.True(restored.Success);
        var user = db.Users.Single(u => u.Id == Leaver);
        Assert.Equal(nameof(AccountStatus.ACTIVE), user.Status);
        Assert.Null(user.DeletionRequestedAt);
        Assert.Null(user.PurgeAfter);
        Assert.False(db.AuthAccounts.Single(a => a.UserId == Leaver).IsDisabled);
    }

    /// <summary>密碼錯的人不能拿「要不要復原」來確認這個 Email 有沒有註冊過</summary>
    [Fact]
    public async Task AWrongPasswordNeverRevealsAPendingDeletion()
    {
        var db = Seed(nameof(AWrongPasswordNeverRevealsAPendingDeletion));
        var auth = Auth(db);
        auth.DeleteAccount(Leaver);

        var result = await auth.LoginAsync(new LoginCommand(Email, "wrong-Passw0rd", Restore: true), CancellationToken.None);

        Assert.Equal("INVALID_CREDENTIALS", result.Code);
        Assert.Equal(nameof(AccountStatus.DELETED), db.Users.Single(u => u.Id == Leaver).Status);
    }

    /// <summary>後台設成 DELETED 的帳號沒有申請日，不能自己復原，排程也不會動它</summary>
    [Fact]
    public async Task AnAdminDeletionCannotBeRestoredOrPurged()
    {
        var db = Seed(nameof(AnAdminDeletionCannotBeRestoredOrPurged));
        db.Users.Single(u => u.Id == Leaver).Status = nameof(AccountStatus.DELETED);
        db.AuthAccounts.Single(a => a.UserId == Leaver).IsDisabled = true;
        db.SaveChanges();

        var result = await Auth(db).LoginAsync(new LoginCommand(Email, Password, Restore: true), CancellationToken.None);
        var outcome = await Purger(db, new RecordingMedia()).PurgeDueAsync();

        Assert.Equal("ACCOUNT_DISABLED", result.Code);
        Assert.Equal(0, outcome.Purged);
        Assert.Equal("小離", db.Users.Single(u => u.Id == Leaver).Nickname);
    }

    // ── 到期真刪 ──

    [Fact]
    public async Task NotYetDueIsLeftAlone()
    {
        var db = Seed(nameof(NotYetDueIsLeftAlone));
        Auth(db).DeleteAccount(Leaver);

        var outcome = await Purger(db, new RecordingMedia()).PurgeDueAsync();

        Assert.Equal(0, outcome.Purged);
        Assert.NotNull(db.AuthAccounts.SingleOrDefault(a => a.UserId == Leaver));
    }

    [Fact]
    public async Task WhenDueThePersonalDataAndContentAreGone()
    {
        var db = Seed(nameof(WhenDueThePersonalDataAndContentAreGone));
        MakeDue(db);
        var media = new RecordingMedia();

        var outcome = await Purger(db, media).PurgeDueAsync();

        Assert.Equal(1, outcome.Purged);
        var shell = db.Users.Single(u => u.Id == Leaver);
        Assert.Equal(AccountPurgeService.LeftUserName, shell.Nickname);
        Assert.Null(shell.Birthday);
        Assert.Empty(shell.PhotoDataUrls);
        Assert.Equal("", shell.Bio);
        Assert.NotNull(shell.PurgedAt);
        Assert.Null(shell.PurgeAfter);
        Assert.Null(db.AuthAccounts.SingleOrDefault(a => a.UserId == Leaver));
        Assert.Empty(db.TodayEntries.Where(t => t.UserId == Leaver));
        Assert.Empty(db.ChatMessages.Where(m => m.SenderId == Leaver));
        Assert.Empty(db.RantPosts.Where(p => p.UserId == Leaver));

        // 對方的訊息與聊天室都還在；引用到他的那段拿掉
        var friendMsg = db.ChatMessages.Single(m => m.Id == "msg_friend");
        Assert.Null(friendMsg.QuotedContent);
        Assert.Equal(AccountPurgeService.LeftUserName, friendMsg.QuotedSenderName);
        Assert.Equal(2, db.ChatRoomUsers.Count(x => x.ChatRoomId == Room));

        // 檔案：大頭照、樹洞圖、聊天圖都刪
        Assert.Contains(Url("avatars", 'a'), media.Deleted);
        Assert.Contains(Url("rants", 'b'), media.Deleted);
        Assert.Contains(Url("chats", 'c'), media.Deleted);
        Assert.Equal(3, outcome.Files);

        // 再跑一次不會再動
        Assert.Equal(0, (await Purger(db, media).PurgeDueAsync()).Purged);
    }

    [Fact]
    public async Task AFileSomeoneElseStillUsesIsKept()
    {
        var db = Seed(nameof(AFileSomeoneElseStillUsesIsKept));
        // 朋友的今日剛好指到同一張圖：不能刪
        db.TodayEntries.Add(new TodayEntryRecord { Id = "today_friend", UserId = Friend, Content = "看 " + Url("rants", 'b') });
        db.SaveChanges();
        MakeDue(db);
        var media = new RecordingMedia();

        await Purger(db, media).PurgeDueAsync();

        Assert.DoesNotContain(Url("rants", 'b'), media.Deleted);
        Assert.Contains(Url("avatars", 'a'), media.Deleted);
    }

    [Fact]
    public async Task AFailedFileDeletionLeavesTheRowsForNextTime()
    {
        var db = Seed(nameof(AFailedFileDeletionLeavesTheRowsForNextTime));
        MakeDue(db);

        var outcome = await Purger(db, new RecordingMedia { Fail = true }).PurgeDueAsync();

        Assert.Equal(0, outcome.Purged);
        Assert.Equal(1, outcome.Failed);
        Assert.Equal("小離", db.Users.Single(u => u.Id == Leaver).Nickname);
        Assert.NotNull(db.AuthAccounts.SingleOrDefault(a => a.UserId == Leaver));

        var retry = await Purger(db, new RecordingMedia()).PurgeDueAsync();
        Assert.Equal(1, retry.Purged);
    }

    /// <summary>身上有保存中的檢舉，刪掉等於把證據一起刪了：整個人延後</summary>
    [Fact]
    public async Task APersonUnderLegalHoldIsDeferred()
    {
        var db = Seed(nameof(APersonUnderLegalHoldIsDeferred));
        db.Reports.Add(new ReportRecord
        {
            Id = "report_1", TargetType = "USER", TargetId = Leaver, ReporterId = Friend,
            ReportedUserId = Leaver, Category = "HARASSMENT", LegalHold = true
        });
        db.SaveChanges();
        MakeDue(db);
        var media = new RecordingMedia();

        var outcome = await Purger(db, media).PurgeDueAsync();

        Assert.Equal(0, outcome.Purged);
        Assert.Equal(1, outcome.Deferred);
        Assert.Equal(0, media.Calls);
        Assert.Equal("小離", db.Users.Single(u => u.Id == Leaver).Nickname);
        Assert.Single(db.Reports);
    }

    [Fact]
    public void TheFriendSeesALeftUserInTheChatList()
    {
        var db = Seed(nameof(TheFriendSeesALeftUserInTheChatList));
        Auth(db).DeleteAccount(Leaver);

        var room = Assert.Single(Chat(db).GetRoomOverviews(Friend));

        Assert.Equal(ChatService.LeftUserName, room.PeerNickname);
        Assert.Null(room.PeerPhotoUrl);
    }

    // ── 腳手架 ──

    private static AppDbContext Seed(string name)
    {
        var db = TestWorld.Db(name);
        var leaver = TestWorld.User(Leaver);
        leaver.Nickname = "小離";
        leaver.Birthday = new DateOnly(1995, 5, 5);
        leaver.Bio = "嗨";
        leaver.PhotoDataUrls = [Url("avatars", 'a')];
        db.Users.Add(leaver);
        db.AuthAccounts.Add(TestWorld.Account(leaver, Password));
        var friend = TestWorld.User(Friend);
        db.Users.Add(friend);
        db.AuthAccounts.Add(TestWorld.Account(friend, Password));

        db.TodayEntries.Add(new TodayEntryRecord { Id = "today_leaver", UserId = Leaver, Content = "今天好累" });
        db.RantPosts.Add(new RantPostRecord { Id = "rant_leaver", UserId = Leaver, Nickname = "小離", Content = "說說", ImageUrls = [Url("rants", 'b')] });

        db.ChatRooms.Add(new ChatRoomRecord { Id = Room });
        db.ChatRoomUsers.Add(new ChatRoomUserRecord { Id = "cru_1", ChatRoomId = Room, UserId = Leaver });
        db.ChatRoomUsers.Add(new ChatRoomUserRecord { Id = "cru_2", ChatRoomId = Room, UserId = Friend });
        db.ChatMessages.Add(new ChatMessageRecord
        {
            Id = "msg_leaver", ChatRoomId = Room, SenderId = Leaver, Content = "我的秘密",
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-3)
        });
        db.ChatMessages.Add(new ChatMessageRecord
        {
            Id = "msg_leaver_img", ChatRoomId = Room, SenderId = Leaver, Content = "[圖片]" + Url("chats", 'c'),
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2)
        });
        db.ChatMessages.Add(new ChatMessageRecord
        {
            Id = "msg_friend", ChatRoomId = Room, SenderId = Friend, Content = "收到",
            QuotedMessageId = "msg_leaver", QuotedSenderName = "小離", QuotedContent = "我的秘密",
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        });
        db.SaveChanges();
        return db;
    }

    // ── 後台改狀態 ──

    /// <summary>
    /// 後台把寬限期中（或已到期）的人改回 ACTIVE，要把到期日一起清掉。
    /// 留著的話，他之後自己再按刪除會沿用舊日期——下一次排程就真的刪，沒有 30 天可以反悔
    /// </summary>
    [Fact]
    public async Task AnAdminRestoreClearsTheOldDeadline()
    {
        var db = Seed(nameof(AnAdminRestoreClearsTheOldDeadline));
        MakeDue(db);

        Assert.True(Admin(db).Unban(Leaver, "admin_1", "誤刪"));

        var user = db.Users.Single(u => u.Id == Leaver);
        Assert.Equal(nameof(AccountStatus.ACTIVE), user.Status);
        Assert.Null(user.DeletionRequestedAt);
        Assert.Null(user.PurgeAfter);

        Assert.True(Auth(db).DeleteAccount(Leaver));
        Assert.True(db.Users.Single(u => u.Id == Leaver).PurgeAfter > DateTimeOffset.UtcNow.AddDays(AuthService.DeletionGraceDays - 1));
        Assert.Equal(0, (await Purger(db, new RecordingMedia()).PurgeDueAsync()).Purged);
        Assert.Equal("小離", db.Users.Single(u => u.Id == Leaver).Nickname);
    }

    /// <summary>
    /// 復原之後後台再標 DELETED，排程也不能拿舊日期當成已到期。
    /// （後台停權、標 DELETED 會撤銷後台 session，用到 ExecuteUpdate，InMemory 跑不了，這裡直接改狀態代替）
    /// </summary>
    [Fact]
    public async Task AnAdminDeletionAfterARestoreIsNotPurged()
    {
        var db = Seed(nameof(AnAdminDeletionAfterARestoreIsNotPurged));
        MakeDue(db);
        Assert.True(Admin(db).Unban(Leaver, "admin_1", "誤刪"));

        db.Users.Single(u => u.Id == Leaver).Status = nameof(AccountStatus.DELETED);
        db.SaveChanges();

        Assert.Equal(0, (await Purger(db, new RecordingMedia()).PurgeDueAsync()).Purged);
        Assert.Equal("小離", db.Users.Single(u => u.Id == Leaver).Nickname);
    }

    private static AdminUserService Admin(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        return new AdminUserService(services.BuildServiceProvider());
    }

    private static void MakeDue(AppDbContext db)
    {
        var user = db.Users.Single(u => u.Id == Leaver);
        user.Status = nameof(AccountStatus.DELETED);
        user.DeletionRequestedAt = DateTimeOffset.UtcNow.AddDays(-31);
        user.PurgeAfter = DateTimeOffset.UtcNow.AddDays(-1);
        db.AuthAccounts.Single(a => a.UserId == Leaver).IsDisabled = true;
        db.SaveChanges();
    }

    private static AuthService Auth(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        return new AuthService(TestWorld.Storage(), new SilentEmailSender(), services.BuildServiceProvider());
    }

    private static AccountPurgeService Purger(AppDbContext db, IMediaStorage media)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(media);
        return new AccountPurgeService(services.BuildServiceProvider()) { Pause = (_, _) => Task.CompletedTask };
    }

    private static ChatService Chat(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();
        return new ChatService(TestWorld.Storage(), new AppSettingsService(provider), provider);
    }

    private sealed class RecordingMedia : IMediaStorage
    {
        public bool Fail { get; init; }
        public int Calls { get; private set; }
        public List<string> Deleted { get; } = [];
        public bool IsConfigured => true;
        public string PublicUrlPrefix => TestWorld.OwnMediaPrefix;

        public Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<bool> DeleteAsync(IReadOnlyCollection<string> urls, CancellationToken ct = default)
        {
            Calls++;
            if (Fail) return Task.FromResult(false);
            Deleted.AddRange(urls);
            return Task.FromResult(true);
        }
    }

    private sealed class SilentEmailSender : IEmailSender
    {
        public Task SendRegistrationVerificationCodeAsync(string toEmail, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendPasswordResetCodeAsync(string toEmail, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAdminLoginCodeAsync(string toEmail, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAdminReverifyCodeAsync(string toEmail, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendReportOutcomeToReporterAsync(string toEmail, bool upheld, CancellationToken ct) => Task.CompletedTask;
        public Task SendReportOutcomeToReportedAsync(string toEmail, bool upheld, bool contentHidden, CancellationToken ct) => Task.CompletedTask;
    }
}
