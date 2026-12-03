using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 隱私權政策補項②：私人聊天只在一方檢舉時查看被檢舉訊息與前後必要範圍，並留存查看紀錄。
///  ・檢舉當下留存被檢舉那則與前後各最多 5 則，之後送的不補進來
///  ・只有房裡的人能檢舉這間房的訊息
///  ・後台清單不帶聊天內容，逐筆查看才拿得到，每次查看寫一筆紀錄（誰、何時、哪一筆）
/// </summary>
public sealed class ChatReportViewTests
{
    private const string Room = "room_1";
    private const string Reporter = "user_reporter";
    private const string Other = "user_other";
    private const string Outsider = "user_outsider";
    private const string Admin = "user_admin";

    [Fact]
    public void SnapshotKeepsFiveBeforeAndFiveAfterTheReportedMessage()
    {
        var (service, _) = Build(nameof(SnapshotKeepsFiveBeforeAndFiveAfterTheReportedMessage), messages: 20);

        var result = service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m10", ReportCategory.HARASSMENT, null);

        var lines = result.Report!.ContextSnapshot!.Split('\n');
        Assert.Equal(1 + 5 + 1 + 5, lines.Length);       // 說明列＋前 5＋被檢舉那則＋後 5
        Assert.Contains("訊息 5", lines[1]);
        Assert.StartsWith("▶ ", lines[6]);
        Assert.Contains("訊息 10", lines[6]);
        Assert.Contains("訊息 15", lines[11]);
        Assert.DoesNotContain(lines, l => l.Contains("訊息 4") || l.Contains("訊息 16"));
    }

    [Fact]
    public void SnapshotSaysWhoByRoleNotByNameAndHidesRecalledText()
    {
        var (service, db) = Build(nameof(SnapshotSaysWhoByRoleNotByNameAndHidesRecalledText), messages: 3);
        db.ChatMessages.Single(x => x.Id == "m1").IsRecalled = true;
        db.SaveChanges();

        var snapshot = service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m2", ReportCategory.HARASSMENT, null)
            .Report!.ContextSnapshot!;

        Assert.Contains("對方：", snapshot);
        Assert.Contains("檢舉者：", snapshot);
        Assert.DoesNotContain(Reporter, snapshot);
        Assert.DoesNotContain(Other, snapshot);
        Assert.Contains("（已收回）", snapshot);
        Assert.DoesNotContain("訊息 1", snapshot);
    }

    [Fact]
    public void SomeoneOutsideTheRoomCannotReportItsMessages()
    {
        var (service, db) = Build(nameof(SomeoneOutsideTheRoomCannotReportItsMessages), messages: 3);

        var result = service.Submit(Outsider, ReportTargetType.CHAT_MESSAGE, "m1", ReportCategory.HARASSMENT, null);

        Assert.Equal("REPORT_TARGET_NOT_FOUND", result.Error);
        Assert.Empty(db.Reports);
    }

    [Fact]
    public void QueueLeavesChatContentOutAndViewingIsLoggedPerReport()
    {
        var (service, db) = Build(nameof(QueueLeavesChatContentOutAndViewingIsLoggedPerReport), messages: 3);
        var report = service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m0", ReportCategory.HARASSMENT, "他一直罵我").Report!;
        var controller = Controller(service);

        var queue = controller.Queue().Value!.Data!;
        var item = Assert.Single(queue);
        Assert.Null(item.ContextSnapshot);
        Assert.Equal("他一直罵我", item.Detail);
        Assert.DoesNotContain(db.ModerationAudits, a => a.ReportId == report.Id);

        var content = controller.Content(report.Id).Value!.Data;
        Assert.Contains("訊息 0", content);

        var audit = Assert.Single(db.ModerationAudits, a => a.Action == "VIEW_REPORT_CONTENT");
        Assert.Equal(Admin, audit.ActorId);
        Assert.Equal(report.Id, audit.ReportId);
    }

    [Fact]
    public void NonAdminsGetNotFoundAndNothingIsLogged()
    {
        var (service, db) = Build(nameof(NonAdminsGetNotFoundAndNothingIsLogged), messages: 3);
        var report = service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m0", ReportCategory.HARASSMENT, null).Report!;

        var result = Controller(service, caller: Reporter).Content(report.Id);

        Assert.IsType<NotFoundResult>(result.Result);
        Assert.Empty(db.ModerationAudits);
    }

    [Fact]
    public void MemberDetailLeavesChatContentOut()
    {
        var (service, db) = Build(nameof(MemberDetailLeavesChatContentOut), messages: 3);
        service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m0", ReportCategory.HARASSMENT, null);
        db.Reports.Add(new ReportRecord
        {
            Id = "report_post", ReporterId = Reporter, ReportedUserId = Other,
            TargetType = ReportTargetType.RANT_POST.ToString(), TargetId = "post_1",
            Category = ReportCategory.HARASSMENT.ToString(), ContextSnapshot = "貼文內容",
        });
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        var detail = new AdminUserService(services.BuildServiceProvider()).GetDetail(Other)!;

        var chat = Assert.Single(detail.Reports, r => r.TargetType == ReportTargetType.CHAT_MESSAGE.ToString());
        Assert.Null(chat.ContextSnapshot);
        // 其他類型照舊帶
        Assert.Equal("貼文內容", Assert.Single(detail.Reports, r => r.Id == "report_post").ContextSnapshot);
    }

    [Fact]
    public void ContentIsWithheldWhenTheViewCannotBeLogged()
    {
        var (service, db) = Build(nameof(ContentIsWithheldWhenTheViewCannotBeLogged), messages: 3, failAudits: true);
        var report = service.Submit(Reporter, ReportTargetType.CHAT_MESSAGE, "m0", ReportCategory.HARASSMENT, null).Report!;

        var result = Controller(service).Content(report.Id);

        var error = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, error.StatusCode);
        var body = Assert.IsType<ApiResponse<string?>>(error.Value);
        Assert.Null(body.Data);
        Assert.Empty(db.ModerationAudits);
    }

    private static ModerationController Controller(ReportService service, string caller = Admin)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Moderation:AdminUserIds"] = Admin })
            .Build();
        return new ModerationController(service, new AdminAccessService(config))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, caller)], "test")),
                },
            },
        };
    }

    private static (ReportService Service, AppDbContext Db) Build(string databaseName, int messages, bool failAudits = false)
    {
        var db = failAudits
            ? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName)
                .AddInterceptors(new FailAuditWrites())
                .Options)
            : TestWorld.Db(databaseName);
        db.Users.Add(TestWorld.User(Reporter));
        db.Users.Add(TestWorld.User(Other));
        db.Users.Add(TestWorld.User(Outsider));
        db.ChatRooms.Add(new ChatRoomRecord { Id = Room, SourceId = "match_1" });
        db.ChatRoomUsers.Add(new ChatRoomUserRecord { Id = "cru_1", ChatRoomId = Room, UserId = Reporter });
        db.ChatRoomUsers.Add(new ChatRoomUserRecord { Id = "cru_2", ChatRoomId = Room, UserId = Other });
        var start = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < messages; i++)
        {
            db.ChatMessages.Add(new ChatMessageRecord
            {
                Id = $"m{i}",
                ChatRoomId = Room,
                // 對方送偶數則、檢舉者送奇數則；被檢舉的都挑偶數則
                SenderId = i % 2 == 0 ? Other : Reporter,
                Content = $"訊息 {i}",
                CreatedAt = start.AddMinutes(i),
            });
        }
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        return (new ReportService(services.BuildServiceProvider()), db);
    }

    /// <summary>模擬審核軌跡寫不進去：只要這次存檔裡有新的軌跡就丟例外。</summary>
    private sealed class FailAuditWrites : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (eventData.Context!.ChangeTracker.Entries<ModerationAuditRecord>().Any(e => e.State == EntityState.Added))
            {
                throw new DbUpdateException("模擬軌跡寫入失敗");
            }
            return result;
        }
    }
}
