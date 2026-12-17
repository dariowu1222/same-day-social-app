using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 最後活躍時間的記錄。
///
/// 這個欄位以前沒有人寫，配對現在靠它排順序（見 MatchServiceRecencyTests）。
/// 這裡要守住三件事：
///   ・同一個人不會每個請求都寫一次資料庫
///   ・寫的時候只動那一個欄位，不會把個人資料蓋掉
///   ・後台的憑證、沒登入的請求不算活躍
/// </summary>
public sealed class ActivityTrackerTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstSightingIsQueued()
    {
        var tracker = new ActivityTracker();

        Assert.True(tracker.Seen("u1", Noon));

        Assert.True(tracker.Reader.TryRead(out var touch));
        Assert.Equal(new ActivityTracker.Touch("u1", Noon), touch);
    }

    /// <summary>半小時內再來幾次都不會再排——不然每個 API 請求就是一次寫入。</summary>
    [Fact]
    public void SightingsWithinTheIntervalAreNotQueuedAgain()
    {
        var tracker = new ActivityTracker();
        tracker.Seen("u1", Noon);

        Assert.False(tracker.Seen("u1", Noon.AddSeconds(1)));
        Assert.False(tracker.Seen("u1", Noon.AddMinutes(29)));

        Assert.True(tracker.Reader.TryRead(out _));
        Assert.False(tracker.Reader.TryRead(out _));
    }

    [Fact]
    public void AfterTheIntervalTheNextSightingIsQueued()
    {
        var tracker = new ActivityTracker();
        tracker.Seen("u1", Noon);

        Assert.True(tracker.Seen("u1", Noon.Add(ActivityTracker.Interval)));
    }

    [Fact]
    public void EachPersonIsThrottledSeparately()
    {
        var tracker = new ActivityTracker();
        tracker.Seen("u1", Noon);

        Assert.True(tracker.Seen("u2", Noon.AddSeconds(1)));
    }

    /// <summary>寫入失敗後忘掉這個人，他下一個請求要能重新排進去。</summary>
    [Fact]
    public void ForgettingSomeoneLetsThemBeQueuedAgain()
    {
        var tracker = new ActivityTracker();
        tracker.Seen("u1", Noon);

        tracker.Forget("u1");

        Assert.True(tracker.Seen("u1", Noon.AddSeconds(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankIdsAreIgnored(string userId)
    {
        var tracker = new ActivityTracker();

        Assert.False(tracker.Seen(userId, Noon));
        Assert.False(tracker.Reader.TryRead(out _));
    }

    /// <summary>
    /// 只動 last_active_at。寫入用的是只有 id 的空殼，要是連其他欄位一起送出去，
    /// 暱稱會變成空字串、照片會被清掉。
    /// </summary>
    [Fact]
    public async Task WritingTouchesOnlyTheActivityColumn()
    {
        const string name = nameof(WritingTouchesOnlyTheActivityColumn);
        using (var seed = TestWorld.Db(name))
        {
            seed.Users.Add(new UserRecord
            {
                Id = "u1",
                Nickname = "小禾",
                Bio = "喜歡在便利商店前發呆",
                InterestTags = ["MUSIC"],
                PhotoDataUrls = ["https://storage.test/a.jpg"],
            });
            seed.SaveChanges();
        }

        bool written;
        using (var db = TestWorld.Db(name))
        {
            written = await ActivityTracker.WriteAsync(db, new ActivityTracker.Touch("u1", Noon), default);
        }

        using var check = TestWorld.Db(name);
        var user = check.Users.AsNoTracking().Single(x => x.Id == "u1");
        Assert.True(written);
        Assert.Equal(Noon, user.LastActiveAt);
        Assert.Equal("小禾", user.Nickname);
        Assert.Equal("喜歡在便利商店前發呆", user.Bio);
        Assert.Equal(["MUSIC"], user.InterestTags);
        Assert.Equal(["https://storage.test/a.jpg"], user.PhotoDataUrls);
    }

    /// <summary>帳號剛好被刪掉：回報沒寫到，不丟例外，也不會多生出一列。</summary>
    [Fact]
    public async Task WritingForAMissingAccountDoesNothing()
    {
        const string name = nameof(WritingForAMissingAccountDoesNothing);
        using var db = TestWorld.Db(name);

        var written = await ActivityTracker.WriteAsync(db, new ActivityTracker.Touch("ghost", Noon), default);

        Assert.False(written);
        Assert.Empty(db.Users.AsNoTracking().ToList());
    }

    [Fact]
    public async Task ASignedInRequestCountsAsActivity()
    {
        var (tracker, run) = Pipeline();

        await run(Principal(new Claim(ClaimTypes.NameIdentifier, "u1")));

        Assert.True(tracker.Reader.TryRead(out var touch));
        Assert.Equal("u1", touch!.UserId);
    }

    /// <summary>有些憑證只帶 sub，跟其他地方讀 id 的方式一致。</summary>
    [Fact]
    public async Task TheSubClaimWorksToo()
    {
        var (tracker, run) = Pipeline();

        await run(Principal(new Claim("sub", "u2")));

        Assert.True(tracker.Reader.TryRead(out var touch));
        Assert.Equal("u2", touch!.UserId);
    }

    [Fact]
    public async Task AnAnonymousRequestDoesNot()
    {
        var (tracker, run) = Pipeline();

        await run(new ClaimsPrincipal(new ClaimsIdentity()));

        Assert.False(tracker.Reader.TryRead(out _));
    }

    /// <summary>管理者開後台不代表他在用 App，不該因此被排到別人的牌堆前面。</summary>
    [Fact]
    public async Task AnAdminConsoleTokenDoesNot()
    {
        var (tracker, run) = Pipeline();

        await run(Principal(
            new Claim(ClaimTypes.NameIdentifier, "admin_user"),
            new Claim(JwtService.AdminScopeClaim, JwtService.AdminScopeValue)));

        Assert.False(tracker.Reader.TryRead(out _));
    }

    /// <summary>記錄之後請求要照常往下走。</summary>
    [Fact]
    public async Task TheRequestStillReachesTheNextStep()
    {
        var services = new ServiceCollection().AddSingleton<ActivityTracker>().BuildServiceProvider();
        var reached = false;
        var app = new ApplicationBuilder(services);
        app.UseActivityTracking();
        app.Run(_ => { reached = true; return Task.CompletedTask; });

        await app.Build()(new DefaultHttpContext
        {
            RequestServices = services,
            User = Principal(new Claim(ClaimTypes.NameIdentifier, "u1")),
        });

        Assert.True(reached);
    }

    private static ClaimsPrincipal Principal(params Claim[] claims)
        => new(new ClaimsIdentity(claims, "test"));

    private static (ActivityTracker Tracker, Func<ClaimsPrincipal, Task> Run) Pipeline()
    {
        var services = new ServiceCollection().AddSingleton<ActivityTracker>().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseActivityTracking();
        app.Run(_ => Task.CompletedTask);
        var pipeline = app.Build();

        return (
            services.GetRequiredService<ActivityTracker>(),
            user => pipeline(new DefaultHttpContext { RequestServices = services, User = user }));
    }
}
