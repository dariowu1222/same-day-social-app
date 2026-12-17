using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>測試用的送信端：不碰 Firebase，只記下被要求送了什麼。</summary>
internal sealed class FakePushSender : IPushSender
{
    public sealed record Sent(List<string> Tokens, string Title, string Body, string? RoomId, PushKind? Kind);

    public bool IsConfigured { get; set; } = true;

    public List<Sent> Sends { get; } = [];

    /// <summary>不設就是每個 token 都送達。</summary>
    public Func<List<string>, PushSendResult>? Respond { get; set; }

    public Task<PushSendResult> SendAsync(
        List<string> tokens, string title, string body, string? roomId, CancellationToken ct, PushKind? kind = null)
    {
        Sends.Add(new Sent([.. tokens], title, body, roomId, kind));
        return Task.FromResult(Respond?.Invoke(tokens) ?? new PushSendResult(tokens.Count, []));
    }
}

/// <summary>
/// 即時推播：聊天新訊息與配對成功。
///
/// 這組測試釘的是「該不該推」的每一關。推播最怕兩件事：該安靜的時候響了
/// （使用者關掉通知，之後什麼都收不到），以及該響的時候沒響而且沒人知道。
/// 所以每一關各有一個「擋下來」和一個「旁邊那種情況照樣送」。
/// </summary>
public sealed class InstantPushTests
{
    private const string Ann = "user_ann";      // 傳訊息的人
    private const string Bob = "user_bob";      // 收訊息的人
    private const string Room = "room_1";
    private const string BobToken = "token-bob";

    // 台北時間 2026-12-16 中午。預設的安靜時段是 23–08 點。
    private static readonly DateTimeOffset Noon = new(2026, 12, 16, 4, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Joined = Noon.AddDays(-3);

    // ── 聊天新訊息 ──

    [Fact]
    public async Task ANewMessageIsPushedWithTheSendersNameAndNoContent()
    {
        var world = Build(nameof(ANewMessageIsPushedWithTheSendersNameAndNoContent));

        var outcome = await world.Message(Noon);

        Assert.Equal(InstantPushOutcome.Sent, outcome);
        var sent = Assert.Single(world.Sender.Sends);
        Assert.Equal([BobToken], sent.Tokens);
        Assert.Equal("小安", sent.Title);
        Assert.Equal(InstantPushDispatcher.MessageBody, sent.Body);
        Assert.Equal(Room, sent.RoomId);                    // 點通知要能直接開那間房
        Assert.Equal("message", sent.Kind!.Type);
        Assert.Equal("tongpin-room-" + Room, sent.Kind.Group);
    }

    [Fact]
    public async Task TenMessagesInARowRingOnlyOnce()
    {
        var world = Build(nameof(TenMessagesInARowRingOnlyOnce));

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
        for (var i = 1; i < 10; i++)
        {
            Assert.Equal(InstantPushOutcome.AlreadyNotified, await world.Message(Noon.AddSeconds(i)));
        }

        Assert.Single(world.Sender.Sends);
    }

    [Fact]
    public async Task OnceTheRecipientHasReadTheNextMessageRingsAgain()
    {
        var world = Build(nameof(OnceTheRecipientHasReadTheNextMessageRingsAgain));
        await world.Message(Noon);

        world.ReadUpTo(Noon);

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon.AddMinutes(5)));
        Assert.Equal(2, world.Sender.Sends.Count);
    }

    /// <summary>
    /// 資料庫的時間只到微秒。同一則訊息讀回來會比手上這個小不到一微秒——
    /// 沒有留餘裕的話，「剛好讀到被通知的那一則」會被判成還沒讀，
    /// 這個人之後就再也收不到這個對話的即時推播。
    /// </summary>
    [Fact]
    public async Task AReadMarkerTruncatedToMicrosecondsStillCountsAsRead()
    {
        var world = Build(nameof(AReadMarkerTruncatedToMicrosecondsStillCountsAsRead));
        var first = Noon.AddTicks(7);               // 有不到一微秒的尾數
        await world.Message(first);

        world.ReadUpTo(Noon);                       // 資料庫裡存的是去掉尾數之後的值

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon.AddMinutes(5)));
    }

    [Fact]
    public async Task AMessageTheRecipientAlreadyReadIsNotPushed()
    {
        var world = Build(nameof(AMessageTheRecipientAlreadyReadIsNotPushed));

        // 對方就開著這個對話，訊息一到就讀掉了（已讀水位去掉了不到一微秒的尾數）
        world.ReadUpTo(Noon);

        Assert.Equal(InstantPushOutcome.AlreadyRead, await world.Message(Noon.AddTicks(7)));
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task SomeoneWithoutADeviceGetsNothing()
    {
        var world = Build(nameof(SomeoneWithoutADeviceGetsNothing), withToken: false);

        Assert.Equal(InstantPushOutcome.NoDevice, await world.Message(Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task EveryDeviceOfTheRecipientGetsItOnce()
    {
        var world = Build(nameof(EveryDeviceOfTheRecipientGetsItOnce));
        world.AddToken(Bob, "token-bob-tablet");
        world.AddToken(Ann, "token-ann");            // 傳訊息的人自己的裝置不該收到

        await world.Message(Noon);

        var sent = Assert.Single(world.Sender.Sends);
        Assert.Equal(["token-bob", "token-bob-tablet"], sent.Tokens.Order().ToList());
    }

    [Fact]
    public async Task TurningOffMessageNotificationsStopsIt()
    {
        var world = Build(nameof(TurningOffMessageNotificationsStopsIt));
        world.Settings(Bob, notifyMessage: false);

        Assert.Equal(InstantPushOutcome.TurnedOff, await world.Message(Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task TurningOffOnlyMatchNotificationsDoesNotStopMessages()
    {
        var world = Build(nameof(TurningOffOnlyMatchNotificationsDoesNotStopMessages));
        world.Settings(Bob, notifyMatch: false);

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
    }

    [Fact]
    public async Task AMutedConversationStaysQuiet()
    {
        var world = Build(nameof(AMutedConversationStaysQuiet));
        world.RoomSetting(Bob, muted: true);

        Assert.Equal(InstantPushOutcome.Muted, await world.Message(Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task MutingIsPerPersonNotPerRoom()
    {
        var world = Build(nameof(MutingIsPerPersonNotPerRoom));
        world.RoomSetting(Ann, muted: true);         // 靜音的是傳訊息的人自己，不是收件人

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
    }

    [Fact]
    public async Task TheNoteNameTheRecipientGaveWinsOverTheNickname()
    {
        var world = Build(nameof(TheNoteNameTheRecipientGaveWinsOverTheNickname));
        world.RoomSetting(Bob, noteName: "河堤那位");

        await world.Message(Noon);

        Assert.Equal("河堤那位", Assert.Single(world.Sender.Sends).Title);
    }

    [Fact]
    public async Task ASenderWithoutANameFallsBackToTheAppName()
    {
        var world = Build(nameof(ASenderWithoutANameFallsBackToTheAppName));
        world.Db.Users.Single(x => x.Id == Ann).Nickname = "  ";
        world.Db.SaveChanges();

        await world.Message(Noon);

        var sent = Assert.Single(world.Sender.Sends);
        Assert.Equal(InstantPushDispatcher.AppTitle, sent.Title);
        Assert.Equal(InstantPushDispatcher.AnonymousMessageBody, sent.Body);
    }

    /// <summary>
    /// 跟彙總推播、聊天室唯讀同一條規則：收件人檢舉過這個人而且審核成立，
    /// 就不再為他的訊息響。
    /// </summary>
    [Fact]
    public async Task AnUpheldReportAgainstTheSenderSilencesTheirMessages()
    {
        var world = Build(nameof(AnUpheldReportAgainstTheSenderSilencesTheirMessages));
        world.Report(reporter: Bob, reported: Ann, ReportStatus.RESOLVED);

        Assert.Equal(InstantPushOutcome.Reported, await world.Message(Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Theory]
    [InlineData(ReportStatus.PENDING, ReportCategory.HARASSMENT)]     // 還沒審的不算，否則一封誤報就能讓人收不到通知
    [InlineData(ReportStatus.DISMISSED, ReportCategory.HARASSMENT)]
    [InlineData(ReportStatus.RESOLVED, ReportCategory.SELF_HARM)]     // 擔心對方的人更需要知道他回了什麼
    public async Task OtherReportsDoNotSilenceAnyone(ReportStatus status, ReportCategory category)
    {
        var world = Build(nameof(OtherReportsDoNotSilenceAnyone) + status + category);
        world.Report(reporter: Bob, reported: Ann, status, category);

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
    }

    [Fact]
    public async Task AReportInTheOtherDirectionDoesNotSilenceTheRecipient()
    {
        var world = Build(nameof(AReportInTheOtherDirectionDoesNotSilenceTheRecipient));
        world.Report(reporter: Ann, reported: Bob, ReportStatus.RESOLVED);

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
    }

    [Fact]
    public async Task SomeoneWhoLeftTheRoomIsNotPushed()
    {
        var world = Build(nameof(SomeoneWhoLeftTheRoomIsNotPushed));
        world.Db.ChatRoomUsers.Remove(world.Db.ChatRoomUsers.Single(x => x.UserId == Bob));
        world.Db.SaveChanges();

        Assert.Equal(InstantPushOutcome.NotInRoom, await world.Message(Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Theory]
    [InlineData(22, 59, false)]
    [InlineData(23, 0, true)]
    [InlineData(3, 30, true)]
    [InlineData(7, 59, true)]
    [InlineData(8, 0, false)]
    public async Task NothingRingsDuringQuietHours(int taipeiHour, int minute, bool quiet)
    {
        var world = Build(nameof(NothingRingsDuringQuietHours) + taipeiHour + minute);
        var at = new DateTimeOffset(2026, 12, 16, taipeiHour, minute, 0, TimeSpan.FromHours(8));

        var outcome = await world.Message(at, now: at);

        Assert.Equal(quiet ? InstantPushOutcome.Quiet : InstantPushOutcome.Sent, outcome);
        Assert.Equal(quiet ? 0 : 1, world.Sender.Sends.Count);
    }

    /// <summary>
    /// 一台都沒送到就不能記成「通知過了」——記了的話，他下一則訊息也不會推，
    /// 而他其實什麼都沒收到。
    /// </summary>
    [Fact]
    public async Task AFailedSendIsRetriedOnTheNextMessageAndDeadTokensAreDropped()
    {
        var world = Build(nameof(AFailedSendIsRetriedOnTheNextMessageAndDeadTokensAreDropped));
        world.Sender.Respond = tokens => new PushSendResult(0, [.. tokens]);

        Assert.Equal(InstantPushOutcome.SendFailed, await world.Message(Noon));
        Assert.Empty(world.Db.DeviceTokens.Where(x => x.UserId == Bob));

        // 他重新開 App、註冊了新的 token
        world.AddToken(Bob, "token-bob-new");
        world.Sender.Respond = null;

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon.AddMinutes(1)));
        Assert.Equal(["token-bob-new"], world.Sender.Sends[^1].Tokens);
    }

    [Fact]
    public async Task ADeadTokenOnOneDeviceDoesNotCostTheOther()
    {
        var world = Build(nameof(ADeadTokenOnOneDeviceDoesNotCostTheOther));
        world.AddToken(Bob, "token-bob-old");
        world.Sender.Respond = _ => new PushSendResult(1, ["token-bob-old"]);

        Assert.Equal(InstantPushOutcome.Sent, await world.Message(Noon));
        Assert.Equal([BobToken], world.Db.DeviceTokens.Where(x => x.UserId == Bob).Select(x => x.Token).ToList());
    }

    // ── 配對成功 ──

    [Fact]
    public async Task AMatchIsPushedAndOpensTheNewRoom()
    {
        var world = Build(nameof(AMatchIsPushedAndOpensTheNewRoom));

        var outcome = await world.Match(Room, Noon);

        Assert.Equal(InstantPushOutcome.Sent, outcome);
        var sent = Assert.Single(world.Sender.Sends);
        Assert.Equal(InstantPushDispatcher.MatchTitle, sent.Title);
        Assert.Equal(InstantPushDispatcher.MatchBody, sent.Body);
        Assert.Equal(Room, sent.RoomId);
        Assert.Equal("match", sent.Kind!.Type);
        // 跟這間房的訊息同一組：對方傳來第一句話時，通知列上還是只有一則
        Assert.Equal(PushKind.Message(Room).Group, sent.Kind.Group);
    }

    [Fact]
    public async Task AMatchWithoutARoomIsStillPushed()
    {
        var world = Build(nameof(AMatchWithoutARoomIsStillPushed));

        // 聊天對象額度滿了：配對成立，但房間還開不起來
        Assert.Equal(InstantPushOutcome.Sent, await world.Match(null, Noon));

        var sent = Assert.Single(world.Sender.Sends);
        Assert.Null(sent.RoomId);
        Assert.Equal("tongpin-match", sent.Kind!.Group);
    }

    [Fact]
    public async Task TurningOffMatchNotificationsStopsIt()
    {
        var world = Build(nameof(TurningOffMatchNotificationsStopsIt));
        world.Settings(Bob, notifyMatch: false);

        Assert.Equal(InstantPushOutcome.TurnedOff, await world.Match(Room, Noon));
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task TurningOffOnlyMessageNotificationsDoesNotStopMatches()
    {
        var world = Build(nameof(TurningOffOnlyMessageNotificationsDoesNotStopMatches));
        world.Settings(Bob, notifyMessage: false);

        Assert.Equal(InstantPushOutcome.Sent, await world.Match(Room, Noon));
    }

    [Fact]
    public async Task AMatchDuringQuietHoursWaitsForTheDigest()
    {
        var world = Build(nameof(AMatchDuringQuietHoursWaitsForTheDigest));
        var midnight = new DateTimeOffset(2026, 12, 16, 0, 30, 0, TimeSpan.FromHours(8));

        Assert.Equal(InstantPushOutcome.Quiet, await world.Match(Room, midnight));

        // 沒推出去就不能記成推過了，否則早上的彙總推播也會跳過它
        Assert.False(world.Ledger.CoversMatch(Bob, midnight));
    }

    // ── 佇列 ──

    [Fact]
    public void NothingIsQueuedUntilPushIsConnected()
    {
        var queue = new InstantPushQueue(new FakePushSender { IsConfigured = false }, Options.Create(new PushOptions()));

        queue.MessageSent(Room, Ann, [Bob], Noon);
        queue.Matched(Bob, Room, Noon);

        Assert.False(queue.IsActive);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void TheSwitchTurnsInstantPushOffOnItsOwn()
    {
        var queue = new InstantPushQueue(
            new FakePushSender(), Options.Create(new PushOptions { InstantEnabled = false }));

        queue.MessageSent(Room, Ann, [Bob], Noon);
        queue.Matched(Bob, Room, Noon);

        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void TheSenderIsNeverToldAboutTheirOwnMessage()
    {
        var queue = new InstantPushQueue(new FakePushSender(), Options.Create(new PushOptions()));

        queue.MessageSent(Room, Ann, [Ann, Bob, ""], Noon);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(new InstantPushQueue.MessageJob(Bob, Room, Ann, Noon), job);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void AMatchQueuesOneJobForTheOtherPerson()
    {
        var queue = new InstantPushQueue(new FakePushSender(), Options.Create(new PushOptions()));

        queue.Matched(Bob, null, Noon);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(new InstantPushQueue.MatchJob(Bob, null, Noon), job);
    }

    // ── 紀錄簿 ──

    [Fact]
    public void TheLedgerOnlyMovesForward()
    {
        var ledger = new InstantPushLedger();
        ledger.MarkMessage(Bob, Room, Noon);
        ledger.MarkMessage(Bob, Room, Noon.AddMinutes(-10));     // 亂序抵達的舊紀錄

        Assert.True(ledger.CoversMessage(Bob, Room, Noon));
        Assert.False(ledger.CoversMessage(Bob, Room, Noon.AddSeconds(1)));
    }

    [Fact]
    public void TheLedgerKeepsPeopleAndRoomsApart()
    {
        var ledger = new InstantPushLedger();
        ledger.MarkMessage(Bob, Room, Noon);

        Assert.False(ledger.CoversMessage(Ann, Room, Noon));
        Assert.False(ledger.CoversMessage(Bob, "room_2", Noon));
        Assert.False(ledger.HasUnreadNotice(Ann, Room, Joined));
        Assert.True(ledger.HasUnreadNotice(Bob, Room, Joined));
    }

    // ── 安靜時段 ──

    [Theory]
    [InlineData(23, 8, 23, true)]
    [InlineData(23, 8, 7, true)]
    [InlineData(23, 8, 8, false)]
    [InlineData(23, 8, 22, false)]
    [InlineData(13, 15, 13, true)]      // 不跨午夜的區間
    [InlineData(13, 15, 15, false)]
    [InlineData(13, 15, 12, false)]
    [InlineData(0, 0, 3, false)]        // 起迄相同＝沒有安靜時段
    public void QuietHoursAreReadInTaipeiTime(int start, int end, int taipeiHour, bool quiet)
    {
        var options = new PushOptions { QuietStartHour = start, QuietEndHour = end };
        var at = new DateTimeOffset(2026, 12, 16, taipeiHour, 30, 0, TimeSpan.FromHours(8)).ToUniversalTime();

        Assert.Equal(quiet, PushClock.IsQuiet(options, at));
    }

    // ── 測試資料 ──

    private static World Build(string databaseName, bool withToken = true)
    {
        var db = TestWorld.Db(databaseName);

        var ann = TestWorld.User(Ann);
        ann.Nickname = "小安";
        var bob = TestWorld.User(Bob);
        bob.Nickname = "阿博";
        db.Users.AddRange(ann, bob);

        db.ChatRooms.Add(new ChatRoomRecord { Id = Room });
        db.ChatRoomUsers.AddRange(
            new ChatRoomUserRecord { Id = "member_ann", ChatRoomId = Room, UserId = Ann, JoinedAt = Joined },
            new ChatRoomUserRecord { Id = "member_bob", ChatRoomId = Room, UserId = Bob, JoinedAt = Joined });
        db.SaveChanges();

        var world = new World(db);
        if (withToken) world.AddToken(Bob, BobToken);
        return world;
    }

    private sealed class World(AppDbContext db)
    {
        public AppDbContext Db { get; } = db;
        public FakePushSender Sender { get; } = new();
        public InstantPushLedger Ledger { get; } = new();
        public PushOptions Options { get; } = new();

        public Task<InstantPushOutcome> Message(DateTimeOffset sentAt, DateTimeOffset? now = null)
            => InstantPushDispatcher.HandleAsync(
                Db, Sender, Ledger, Options,
                new InstantPushQueue.MessageJob(Bob, Room, Ann, sentAt),
                now ?? Noon, CancellationToken.None);

        public Task<InstantPushOutcome> Match(string? roomId, DateTimeOffset at)
            => InstantPushDispatcher.HandleAsync(
                Db, Sender, Ledger, Options,
                new InstantPushQueue.MatchJob(Bob, roomId, at),
                at, CancellationToken.None);

        public void AddToken(string userId, string token)
        {
            Db.DeviceTokens.Add(new DeviceTokenRecord { Id = $"dev_{token}", UserId = userId, Token = token });
            Db.SaveChanges();
        }

        /// <summary>跟 ChatService.MarkRoomRead 做的事一樣：水位推到某一則訊息的時間。</summary>
        public void ReadUpTo(DateTimeOffset messageAt)
        {
            Db.ChatRoomUsers.Single(x => x.ChatRoomId == Room && x.UserId == Bob).LastReadAt = messageAt;
            Db.SaveChanges();
        }

        public void Settings(string userId, bool notifyMessage = true, bool notifyMatch = true)
        {
            Db.UserSettings.Add(new UserSettingRecord
            {
                UserId = userId, NotifyMessage = notifyMessage, NotifyMatch = notifyMatch,
            });
            Db.SaveChanges();
        }

        public void RoomSetting(string userId, bool muted = false, string? noteName = null)
        {
            Db.ChatMemberSettings.Add(new ChatMemberSettingRecord
            {
                Id = $"setting_{userId}", ChatRoomId = Room, UserId = userId, Muted = muted, NoteName = noteName,
            });
            Db.SaveChanges();
        }

        public void Report(
            string reporter, string reported, ReportStatus status,
            ReportCategory category = ReportCategory.HARASSMENT)
        {
            Db.Reports.Add(new ReportRecord
            {
                Id = $"report_{Guid.NewGuid():N}",
                TargetType = ReportTargetType.USER.ToString(),
                TargetId = reported,
                ReporterId = reporter,
                ReportedUserId = reported,
                Category = category.ToString(),
                Status = status.ToString(),
            });
            Db.SaveChanges();
        }
    }
}
