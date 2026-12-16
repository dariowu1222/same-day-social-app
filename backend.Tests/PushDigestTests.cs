using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Hubs;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 彙總推播（每兩小時一次），以及它跟即時推播之間的分工。
///
/// 這一段在 2026-12-16 之前沒有任何測試，因為送信那一步綁死在 Firebase 上。
/// 拆出 IPushSender 之後才測得到，所以前幾個測試釘的是它原本就有的行為，
/// 後面才是新加的：已經即時通知過的事，兩小時後不要再報一次。
/// </summary>
public sealed class PushDigestTests
{
    private const string Ann = "user_ann";
    private const string Bob = "user_bob";
    private const string Room = "room_1";

    [Fact]
    public async Task AnUnreadMessageIsSummarisedOnceAndNotRepeated()
    {
        var world = Build(nameof(AnUnreadMessageIsSummarisedOnceAndNotRepeated));
        world.AddMessage(Ann, minutesAgo: 30);

        var first = await world.Run();

        Assert.Equal("OK", first.Reason);
        Assert.Equal(1, first.Pushed);
        var sent = Assert.Single(world.Sender.Sends);
        Assert.Equal(["token-bob"], sent.Tokens);
        Assert.Equal("你有 1 則新訊息", sent.Body);
        Assert.Equal(Room, sent.RoomId);
        Assert.Null(sent.Kind);                     // 沒指定種類＝彙總

        // 之後沒有新東西，就不該每兩小時再說一次同一句話
        var second = await world.Run();

        Assert.Equal(0, second.Pushed);
        Assert.Single(world.Sender.Sends);
    }

    [Fact]
    public async Task TheSenderIsNotToldAboutTheirOwnMessage()
    {
        var world = Build(nameof(TheSenderIsNotToldAboutTheirOwnMessage));
        world.AddToken(Ann, "token-ann");
        world.AddMessage(Ann, minutesAgo: 30);

        await world.Run();

        Assert.Equal(["token-bob"], Assert.Single(world.Sender.Sends).Tokens);
    }

    [Fact]
    public async Task AMessageAlreadyPushedInstantlyIsNotRepeatedTwoHoursLater()
    {
        var world = Build(nameof(AMessageAlreadyPushedInstantlyIsNotRepeatedTwoHoursLater));
        var sentAt = world.AddMessage(Ann, minutesAgo: 30);
        world.Ledger!.MarkMessage(Bob, Room, sentAt);

        var result = await world.Run();

        Assert.Equal(0, result.Pushed);
        Assert.Empty(world.Sender.Sends);
    }

    /// <summary>
    /// 即時推播在對方讀之前只推第一則。後面沒推的那幾則就是彙總推播要交代的。
    /// </summary>
    [Fact]
    public async Task MessagesThatCameAfterTheInstantPushAreStillSummarised()
    {
        var world = Build(nameof(MessagesThatCameAfterTheInstantPushAreStillSummarised));
        var first = world.AddMessage(Ann, minutesAgo: 30);
        world.Ledger!.MarkMessage(Bob, Room, first);
        world.AddMessage(Ann, minutesAgo: 20);
        world.AddMessage(Ann, minutesAgo: 10);

        var result = await world.Run();

        Assert.Equal(1, result.Pushed);
        Assert.Equal("你有 2 則新訊息", Assert.Single(world.Sender.Sends).Body);
    }

    /// <summary>資料庫把時間進位到微秒時，讀回來的值會比紀錄簿裡的大一點點。</summary>
    [Fact]
    public async Task ATimestampRoundedByTheDatabaseStillCountsAsCovered()
    {
        var world = Build(nameof(ATimestampRoundedByTheDatabaseStillCountsAsCovered));
        var stored = world.AddMessage(Ann, minutesAgo: 30);
        world.Ledger!.MarkMessage(Bob, Room, stored.AddTicks(-5));

        var result = await world.Run();

        Assert.Equal(0, result.Pushed);
    }

    [Fact]
    public async Task AMatchAlreadyPushedInstantlyIsNotRepeated()
    {
        var world = Build(nameof(AMatchAlreadyPushedInstantlyIsNotRepeated));
        var createdAt = world.AddNotification("MATCH", minutesAgo: 30);
        world.Ledger!.MarkMatch(Bob, createdAt.AddMilliseconds(40));

        var result = await world.Run();

        Assert.Equal(0, result.Pushed);
        Assert.Empty(world.Sender.Sends);
    }

    [Fact]
    public async Task ALaterMatchThatWasNotPushedIsStillSummarised()
    {
        var world = Build(nameof(ALaterMatchThatWasNotPushedIsStillSummarised));
        var first = world.AddNotification("MATCH", minutesAgo: 30);
        world.Ledger!.MarkMatch(Bob, first.AddMilliseconds(40));
        world.AddNotification("MATCH", minutesAgo: 10);      // 這一次因為安靜時段沒推出去

        var result = await world.Run();

        Assert.Equal(1, result.Pushed);
        Assert.Equal("你有 2 則新通知", Assert.Single(world.Sender.Sends).Body);
    }

    [Fact]
    public async Task RantNotificationsAreNotTouchedByInstantPush()
    {
        var world = Build(nameof(RantNotificationsAreNotTouchedByInstantPush));
        var match = world.AddNotification("MATCH", minutesAgo: 30);
        world.Ledger!.MarkMatch(Bob, match.AddMilliseconds(40));
        world.AddNotification("RANT_REPLY", minutesAgo: 20);

        var result = await world.Run();

        Assert.Equal(1, result.Pushed);
        Assert.Equal("你有 1 則新通知", Assert.Single(world.Sender.Sends).Body);
    }

    [Fact]
    public async Task WithoutInstantPushTheDigestBehavesAsBefore()
    {
        var world = Build(nameof(WithoutInstantPushTheDigestBehavesAsBefore), withLedger: false);
        world.AddMessage(Ann, minutesAgo: 30);
        world.AddNotification("MATCH", minutesAgo: 20);

        var result = await world.Run();

        Assert.Equal(1, result.Pushed);
        Assert.Equal("你有 1 則新訊息、1 則新通知", Assert.Single(world.Sender.Sends).Body);
    }

    [Fact]
    public async Task NothingRunsUntilPushIsConnected()
    {
        var world = Build(nameof(NothingRunsUntilPushIsConnected));
        world.Sender.IsConfigured = false;
        world.AddMessage(Ann, minutesAgo: 30);

        Assert.Equal("NOT_CONFIGURED", (await world.Run()).Reason);
        Assert.Empty(world.Sender.Sends);
    }

    // ── 兩個事件來源真的會把工作丟進佇列 ──

    [Fact]
    public async Task SendingAMessageQueuesAPushForTheOtherPersonOnly()
    {
        var world = Build(nameof(SendingAMessageQueuesAPushForTheOtherPersonOnly));
        var queue = new InstantPushQueue(world.Sender, Options.Create(new PushOptions()));
        var provider = new ServiceCollection().AddSingleton(world.Db).BuildServiceProvider();
        var chat = new ChatService(TestWorld.Storage(), new AppSettingsService(provider), provider);

        var controller = new ChatsController(chat, TestWorld.MediaUrls(), new SilentHub())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Ann)], "test")),
                    RequestServices = new ServiceCollection().AddSingleton(queue).BuildServiceProvider(),
                },
            },
        };

        var response = await controller.SendMessage(Room, new SendMessageRequest("下班了嗎"));

        var message = response.Value!.Data!;
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(new InstantPushQueue.MessageJob(Bob, Room, Ann, message.CreatedAt), job);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void CompletingAMatchQueuesAPushForTheOtherPerson()
    {
        var db = TestWorld.Db(nameof(CompletingAMatchQueuesAPushForTheOtherPerson));
        db.Users.AddRange(TestWorld.User(Ann), TestWorld.User(Bob));
        // Bob 早就對 Ann 按過同頻；現在輪到 Ann 按，配對在 Ann 這個請求裡成立
        db.Matches.AddRange(NewMatch("match_ann_bob", Ann, Bob, liked: false), NewMatch("match_bob_ann", Bob, Ann, liked: true));
        db.SaveChanges();

        var sender = new FakePushSender();
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(TestWorld.Storage());
        services.AddSingleton(sp => new AppSettingsService(sp));
        services.AddSingleton(sp => new ChatService(
            sp.GetRequiredService<JsonStorageService>(), sp.GetRequiredService<AppSettingsService>(), sp));
        services.AddSingleton(sp => new NotificationService(sp.GetRequiredService<JsonStorageService>(), sp));
        services.AddSingleton(new InstantPushQueue(sender, Options.Create(new PushOptions())));
        var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<InstantPushQueue>();

        var before = DateTimeOffset.UtcNow;
        var outcome = new MatchService(TestWorld.Storage(), provider).Like("match_ann_bob", Ann);

        Assert.Equal(LikeStatus.Ok, outcome.Status);
        Assert.True(outcome.Result!.IsMutual);

        Assert.True(queue.Reader.TryRead(out var job));
        var match = Assert.IsType<InstantPushQueue.MatchJob>(job);
        Assert.Equal(Bob, match.RecipientId);                       // 按下去的 Ann 就在畫面前，不必推給她
        Assert.Equal(outcome.Result.ChatRoomId, match.RoomId);
        Assert.False(queue.Reader.TryRead(out _));

        // 彙總推播靠「通知的時間不晚於這筆工作的時間」判斷已經即時推過
        var notification = db.Notifications.Single(x => x.RecipientId == Bob && x.Type == "MATCH");
        Assert.InRange(notification.CreatedAt, before, match.EventAt);
    }

    // ── 測試資料 ──

    private static MatchRecordEntity NewMatch(string id, string userId, string matchedUserId, bool liked)
        => new()
        {
            Id = id,
            UserId = userId,
            MatchedUserId = matchedUserId,
            MatchScore = 50,
            MatchType = SameDaySocialApp.Domain.Enums.MatchType.SAME_EVENT.ToString(),
            SharedTags = [],
            Reason = "同樣被工作壓著",
            Icebreaker = "今天也辛苦了",
            UserLiked = liked,
        };

    private static World Build(string databaseName, bool withLedger = true)
    {
        var db = TestWorld.Db(databaseName);
        var joined = DateTimeOffset.UtcNow.AddDays(-3);

        db.Users.AddRange(TestWorld.User(Ann), TestWorld.User(Bob));
        db.ChatRooms.Add(new ChatRoomRecord { Id = Room });
        db.ChatRoomUsers.AddRange(
            new ChatRoomUserRecord { Id = "member_ann", ChatRoomId = Room, UserId = Ann, JoinedAt = joined },
            new ChatRoomUserRecord { Id = "member_bob", ChatRoomId = Room, UserId = Bob, JoinedAt = joined });
        db.SaveChanges();

        var world = new World(db, withLedger ? new InstantPushLedger() : null);
        world.AddToken(Bob, "token-bob");
        return world;
    }

    private sealed class World(AppDbContext db, InstantPushLedger? ledger)
    {
        public AppDbContext Db { get; } = db;
        public FakePushSender Sender { get; } = new();
        public InstantPushLedger? Ledger { get; } = ledger;

        /// <summary>每次都是一個新的 PushService，跟正式環境每個請求一個一樣。</summary>
        public Task<PushDigestResult> Run()
        {
            var services = new ServiceCollection().AddSingleton(Db);
            if (Ledger != null) services.AddSingleton(Ledger);

            // 起迄相同＝沒有安靜時段。測試不能因為半夜跑就變成另一個結果。
            var options = Options.Create(new PushOptions { QuietStartHour = 0, QuietEndHour = 0 });

            return new PushService(services.BuildServiceProvider(), Sender, options, NullLogger<PushService>.Instance)
                .RunDigestAsync(CancellationToken.None);
        }

        public void AddToken(string userId, string token)
        {
            Db.DeviceTokens.Add(new DeviceTokenRecord { Id = $"dev_{token}", UserId = userId, Token = token });
            Db.SaveChanges();
        }

        public DateTimeOffset AddMessage(string senderId, int minutesAgo)
        {
            var createdAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
            Db.ChatMessages.Add(new ChatMessageRecord
            {
                Id = $"msg_{Guid.NewGuid():N}", ChatRoomId = Room, SenderId = senderId, Content = "嗨", CreatedAt = createdAt,
            });
            Db.SaveChanges();
            return createdAt;
        }

        public DateTimeOffset AddNotification(string type, int minutesAgo)
        {
            var createdAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
            Db.Notifications.Add(new NotificationRecord
            {
                Id = $"notif_{Guid.NewGuid():N}", RecipientId = Bob, Type = type, Title = "t", Body = "b", CreatedAt = createdAt,
            });
            Db.SaveChanges();
            return createdAt;
        }
    }

    /// <summary>不做事的即時連線。這裡只在意推播佇列。</summary>
    private sealed class SilentHub : IHubContext<ChatHub>
    {
        public IHubClients Clients { get; } = new NoClients();
        public IGroupManager Groups { get; } = new NoGroups();

        private sealed class NoClients : IHubClients
        {
            private static readonly IClientProxy Nobody = new NoProxy();
            public IClientProxy All => Nobody;
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Nobody;
            public IClientProxy Client(string connectionId) => Nobody;
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Nobody;
            public IClientProxy Group(string groupName) => Nobody;
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Nobody;
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => Nobody;
            public IClientProxy User(string userId) => Nobody;
            public IClientProxy Users(IReadOnlyList<string> userIds) => Nobody;
        }

        private sealed class NoProxy : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }

        private sealed class NoGroups : IGroupManager
        {
            public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }
    }
}
