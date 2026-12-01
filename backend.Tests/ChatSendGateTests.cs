using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Hubs;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 送訊息之前的那幾關：不是成員、檢舉成立凍結、閒置到期、對方帳號不能用。
///
/// 這幾關以前各自去問一次資料庫，現在併成一次（ChatService.GetSendGate）。
/// 併起來最怕的是哪一關悄悄不見了、或兩關的代碼對調——凍結與到期在畫面上
/// 說的話完全不同。所以這裡每一關都從端點打進去，看回來的代碼。
/// </summary>
public sealed class ChatSendGateTests
{
    private const string Me = "user_me";
    private const string Peer = "user_peer";
    private const string Stranger = "user_stranger";
    private const string RoomId = "chat_ours";

    // ── 端點：每一關回的代碼 ──

    [Fact]
    public async Task AnOrdinaryRoomLetsTheMessageThrough()
    {
        var world = Build(nameof(AnOrdinaryRoomLetsTheMessageThrough));

        var result = await world.Send(Me, "嗨");

        Assert.Equal("嗨", Assert.IsType<ApiResponse<ChatMessage>>(result.Value).Data!.Content);
        Assert.Single(world.Db.ChatMessages);
    }

    [Fact]
    public async Task SomebodyWhoIsNotInTheRoomIsTurnedAway()
    {
        var world = Build(nameof(SomebodyWhoIsNotInTheRoomIsTurnedAway));

        var result = await world.Send(Stranger, "讓我進去");

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Empty(world.Db.ChatMessages);
    }

    [Fact]
    public async Task ARoomThatDoesNotExistIsTurnedAwayTheSameWay()
    {
        var world = Build(nameof(ARoomThatDoesNotExistIsTurnedAwayTheSameWay));

        var result = await world.Send(Me, "有人嗎", roomId: "chat_nowhere");

        Assert.IsType<ForbidResult>(result.Result);
    }

    [Fact]
    public async Task AnUpheldReportMakesTheRoomReadOnlyForTheReporter()
    {
        var world = Build(nameof(AnUpheldReportMakesTheRoomReadOnlyForTheReporter));
        world.Report(Me, Peer, ReportStatus.RESOLVED);

        AssertRejected(await world.Send(Me, "還在嗎"), "CHAT_ROOM_REPORTED");
        Assert.Empty(world.Db.ChatMessages);
    }

    /// <summary>
    /// 凍結只對檢舉人生效。被檢舉的人照常傳得進來——不然他從「訊息送不出去」
    /// 就能反推自己被檢舉了。
    /// </summary>
    [Fact]
    public async Task TheReportedPersonCanStillSend()
    {
        var world = Build(nameof(TheReportedPersonCanStillSend));
        world.Report(Me, Peer, ReportStatus.RESOLVED);

        var result = await world.Send(Peer, "怎麼了");

        Assert.NotNull(result.Value);
    }

    /// <summary>送出檢舉、還沒審：兩個人照常聊天。按送出就凍結的話，一次誤報就能把對話鎖死。</summary>
    [Theory]
    [InlineData(ReportStatus.PENDING)]
    [InlineData(ReportStatus.DISMISSED)]
    public async Task AReportThatWasNotUpheldChangesNothing(ReportStatus status)
    {
        var world = Build(nameof(AReportThatWasNotUpheldChangesNothing) + status);
        world.Report(Me, Peer, status);

        Assert.NotNull((await world.Send(Me, "還在嗎")).Value);
    }

    /// <summary>「擔心對方想傷害自己」是替朋友求救，不能把那條線剪掉。</summary>
    [Fact]
    public async Task AWorriedReportNeverCutsTheConversation()
    {
        var world = Build(nameof(AWorriedReportNeverCutsTheConversation));
        world.Report(Me, Peer, ReportStatus.RESOLVED, ReportCategory.SELF_HARM);

        Assert.NotNull((await world.Send(Me, "我在")).Value);
    }

    /// <summary>檢舉的是別人，這間房不受影響。</summary>
    [Fact]
    public async Task AReportAboutSomebodyElseDoesNotFreezeThisRoom()
    {
        var world = Build(nameof(AReportAboutSomebodyElseDoesNotFreezeThisRoom));
        world.Report(Me, Stranger, ReportStatus.RESOLVED);

        Assert.NotNull((await world.Send(Me, "嗨")).Value);
    }

    [Fact]
    public async Task AnExpiredRoomSaysItExpired()
    {
        var world = Build(nameof(AnExpiredRoomSaysItExpired));
        world.Expire();

        AssertRejected(await world.Send(Me, "好久不見"), "CHAT_ROOM_EXPIRED");
        Assert.Empty(world.Db.ChatMessages);
    }

    /// <summary>
    /// 兩個原因同時成立時，說的是檢舉那一個——跟併查詢之前的順序一樣。
    /// 順序不是隨便排的：前端依代碼換說明文字，換了順序使用者看到的原因就變了。
    /// </summary>
    [Fact]
    public async Task WhenBothApplyTheReportIsTheOneNamed()
    {
        var world = Build(nameof(WhenBothApplyTheReportIsTheOneNamed));
        world.Report(Me, Peer, ReportStatus.RESOLVED);
        world.Expire();

        AssertRejected(await world.Send(Me, "還在嗎"), "CHAT_ROOM_REPORTED");
    }

    [Theory]
    [InlineData(AccountStatus.SUSPENDED, "CHAT_PEER_SUSPENDED")]
    [InlineData(AccountStatus.BANNED, "CHAT_PEER_BANNED")]
    [InlineData(AccountStatus.DELETED, "CHAT_PEER_DELETED")]
    public async Task APeerWhoCannotReadItStopsTheMessage(AccountStatus status, string code)
    {
        var world = Build(
            nameof(APeerWhoCannotReadItStopsTheMessage) + status, status,
            status == AccountStatus.SUSPENDED ? TestWorld.StillSuspended : null);

        AssertRejected(await world.Send(Me, "你還好嗎"), code);
        Assert.Empty(world.Db.ChatMessages);
    }

    [Fact]
    public async Task APeerWhoseSuspensionRanOutIsReachableAgain()
    {
        var world = Build(
            nameof(APeerWhoseSuspensionRanOutIsReachableAgain), AccountStatus.SUSPENDED, TestWorld.SuspensionOver);

        Assert.NotNull((await world.Send(Me, "歡迎回來")).Value);
    }

    /// <summary>
    /// 內容不合格的訊息，回的是內容的錯——不能因為檢查提前做了，
    /// 就變成先說「這間房到期了」。順序跟以前一樣：成員 → 內容 → 凍結 → 到期 → 對方。
    /// </summary>
    [Fact]
    public async Task ContentProblemsAreStillReportedBeforeRoomProblems()
    {
        var world = Build(nameof(ContentProblemsAreStillReportedBeforeRoomProblems));
        world.Expire();

        AssertRejected(await world.Send(Me, "https://evil.example/pixel.png"), "INVALID_MEDIA_URL");
    }

    // ── 送出之後通知誰 ──

    /// <summary>
    /// 「這間房有新訊息」只推給對方，不推給自己。名單現在來自同一次查詢，
    /// 以前是送出之後另外再問一次這間房有誰。
    /// </summary>
    [Fact]
    public async Task TheUnreadNudgeGoesToThePeerAndNotBackToTheSender()
    {
        var world = Build(nameof(TheUnreadNudgeGoesToThePeerAndNotBackToTheSender));

        await world.Send(Me, "嗨");

        Assert.Equal([ChatHub.RoomGroup(RoomId)], world.Hub.Sent("messageReceived"));
        Assert.Equal([ChatHub.UserGroup(Peer)], world.Hub.Sent("roomActivity"));
    }

    /// <summary>對方已經退出的一人房：訊息照送，沒有人要通知。</summary>
    [Fact]
    public async Task ARoomWithNobodyElseInItNudgesNobody()
    {
        var world = Build(nameof(ARoomWithNobodyElseInItNudgesNobody));
        world.Db.ChatRoomUsers.Remove(world.Db.ChatRoomUsers.Single(x => x.UserId == Peer));
        world.Db.SaveChanges();

        Assert.NotNull((await world.Send(Me, "有人嗎")).Value);
        Assert.Empty(world.Hub.Sent("roomActivity"));
    }

    // ── 服務層：跟原本各自查的那幾支要講同一件事 ──

    /// <summary>
    /// 聊天列表上的「這間房已凍結」走的是 GetFrozenRoomIds，送出時走 GetSendGate。
    /// 兩邊各說各話的話，列表上寫著凍結卻傳得出去（或反過來）。
    /// </summary>
    [Theory]
    [InlineData(ReportStatus.RESOLVED, ReportCategory.HARASSMENT)]
    [InlineData(ReportStatus.RESOLVED, ReportCategory.SELF_HARM)]
    [InlineData(ReportStatus.PENDING, ReportCategory.HARASSMENT)]
    [InlineData(ReportStatus.DISMISSED, ReportCategory.HARASSMENT)]
    public void TheGateAndTheRoomListAgreeOnWhatIsFrozen(ReportStatus status, ReportCategory category)
    {
        var world = Build(nameof(TheGateAndTheRoomListAgreeOnWhatIsFrozen) + status + category);
        world.Report(Me, Peer, status, category);

        foreach (var who in new[] { Me, Peer })
        {
            Assert.Equal(
                world.Service.GetFrozenRoomIds(who, [RoomId]).Contains(RoomId),
                world.Service.GetSendGate(who, RoomId).IsFrozen);
        }
    }

    [Fact]
    public void TheGateListsEverybodyButTheCaller()
    {
        var world = Build(nameof(TheGateListsEverybodyButTheCaller));

        Assert.Equal([Peer], world.Service.GetSendGate(Me, RoomId).PeerIds);
        Assert.Equal([Me], world.Service.GetSendGate(Peer, RoomId).PeerIds);
    }

    /// <summary>不是成員的人問不到這間房的任何事——連裡面有誰都不行。</summary>
    [Fact]
    public async Task AnOutsiderIsToldNothingAndNothingIsPushed()
    {
        var world = Build(nameof(AnOutsiderIsToldNothingAndNothingIsPushed));

        await world.Send(Stranger, "讓我進去");

        Assert.False(world.Service.GetSendGate(Stranger, RoomId).IsMember);
        Assert.Empty(world.Hub.Sent("messageReceived"));
        Assert.Empty(world.Hub.Sent("roomActivity"));
    }

    [Theory]
    [InlineData("", RoomId)]
    [InlineData(Me, "")]
    [InlineData(" ", " ")]
    public void ABlankIdIsNeverAMember(string userId, string roomId)
    {
        var world = Build(nameof(ABlankIdIsNeverAMember) + userId.Length + roomId.Length);

        Assert.False(world.Service.GetSendGate(userId, roomId).IsMember);
    }

    // ── 測試資料 ──

    private static void AssertRejected(ActionResult<ApiResponse<ChatMessage>> result, string code)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal(code, Assert.IsType<ApiResponse<ChatMessage>>(bad.Value).Code);
    }

    private static World Build(
        string databaseName, AccountStatus peerStatus = AccountStatus.ACTIVE, DateTimeOffset? suspendedUntil = null)
    {
        var db = TestWorld.Db(databaseName);
        db.Users.AddRange(
            TestWorld.User(Me), TestWorld.User(Peer, peerStatus, suspendedUntil), TestWorld.User(Stranger));
        db.ChatRooms.Add(new ChatRoomRecord { Id = RoomId });
        db.ChatRoomUsers.AddRange(
            new ChatRoomUserRecord { Id = "member_me", ChatRoomId = RoomId, UserId = Me },
            new ChatRoomUserRecord { Id = "member_peer", ChatRoomId = RoomId, UserId = Peer });
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();

        return new World(db, new ChatService(TestWorld.Storage(), new AppSettingsService(provider), provider));
    }

    private sealed class World(AppDbContext db, ChatService service)
    {
        public AppDbContext Db { get; } = db;
        public ChatService Service { get; } = service;
        public RecordingHub Hub { get; } = new();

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

        public void Expire()
        {
            Db.ChatRooms.Single(x => x.Id == RoomId).ExpiredAt = DateTimeOffset.UtcNow.AddHours(-1);
            Db.SaveChanges();
        }

        public Task<ActionResult<ApiResponse<ChatMessage>>> Send(string caller, string content, string roomId = RoomId)
        {
            var controller = new ChatsController(Service, TestWorld.MediaUrls(), Hub)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(
                            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, caller)], "test")),
                    },
                },
            };

            return controller.SendMessage(roomId, new SendMessageRequest(content));
        }
    }

    /// <summary>記下每一則推播是推給哪個群組的。</summary>
    private sealed class RecordingHub : IHubContext<ChatHub>
    {
        private readonly List<(string Method, string Group)> sent = [];

        public IHubClients Clients => new Recorder(sent);
        public IGroupManager Groups { get; } = new NoGroups();

        public List<string> Sent(string method)
            => sent.Where(x => x.Method == method).Select(x => x.Group).ToList();

        private sealed class Recorder(List<(string, string)> sent) : IHubClients
        {
            public IClientProxy All => new Proxy(sent, ["*"]);
            public IClientProxy AllExcept(IReadOnlyList<string> e) => new Proxy(sent, ["*"]);
            public IClientProxy Client(string c) => new Proxy(sent, [c]);
            public IClientProxy Clients(IReadOnlyList<string> c) => new Proxy(sent, c);
            public IClientProxy Group(string g) => new Proxy(sent, [g]);
            public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new Proxy(sent, [g]);
            public IClientProxy Groups(IReadOnlyList<string> g) => new Proxy(sent, g);
            public IClientProxy User(string u) => new Proxy(sent, [u]);
            public IClientProxy Users(IReadOnlyList<string> u) => new Proxy(sent, u);
        }

        private sealed class Proxy(List<(string, string)> sent, IReadOnlyList<string> groups) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
            {
                sent.AddRange(groups.Select(group => (method, group)));
                return Task.CompletedTask;
            }
        }

        private sealed class NoGroups : IGroupManager
        {
            public Task AddToGroupAsync(string c, string g, CancellationToken ct = default) => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string c, string g, CancellationToken ct = default) => Task.CompletedTask;
        }
    }
}
