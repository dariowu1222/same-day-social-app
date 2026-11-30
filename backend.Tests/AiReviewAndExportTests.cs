using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Review;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// AI 月回顧（S14）與匯出我的原始資料（S24）。
///
/// AI 月回顧：預設關閉、要 Plus 才能打開、隨時可以關；每次開關都記一筆；只用本人自己的今日紀錄；
/// 已產生的照樣能看，關掉時可以選一起刪掉。
/// 匯出：免費、只有本人的資料（別人的只有你收藏的回應）、每天一次、7 天內可下載。
/// </summary>
public sealed class AiReviewAndExportTests
{
    private const string Me = "user_me";
    private const string Other = "user_other";
    private static readonly TimeSpan Taiwan = TimeSpan.FromHours(8);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, Taiwan);

    // ── AI 月回顧：同意 ──

    [Fact]
    public void TheAiReviewIsOffByDefaultAndNeedsPlusToTurnOn()
    {
        var world = World.Create(nameof(TheAiReviewIsOffByDefaultAndNeedsPlusToTurnOn));

        Assert.False(world.Review.AiConsented(Me));
        Assert.Equal(ReviewAccess.PlusRequired, world.Review.SetAiConsent(Me, enabled: true, deleteExisting: false));
        Assert.False(world.Review.AiConsented(Me));

        world.SubscribePlus();
        Assert.Equal(ReviewAccess.Ok, world.Review.SetAiConsent(Me, enabled: true, deleteExisting: false));
        Assert.True(world.Review.AiConsented(Me));
    }

    /// <summary>每次開關都記一筆，不改舊的；重複按同一個狀態不會多記。</summary>
    [Fact]
    public void EveryChangeOfConsentIsRecordedOnce()
    {
        var world = World.Create(nameof(EveryChangeOfConsentIsRecordedOnce));
        world.SubscribePlus();

        world.Review.SetAiConsent(Me, true, false);
        world.Review.SetAiConsent(Me, true, false);
        world.Review.SetAiConsent(Me, false, false);

        Assert.Equal([AiConsentActions.Granted, AiConsentActions.Revoked], world.Review.ConsentsOf(Me).Select(x => x.Action));
    }

    /// <summary>關掉永遠可以，不需要 Plus。</summary>
    [Fact]
    public void TurningItOffNeverNeedsPlus()
    {
        var world = World.Create(nameof(TurningItOffNeverNeedsPlus));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.ExpirePlus();

        Assert.Equal(ReviewAccess.Ok, world.Review.SetAiConsent(Me, false, false));
        Assert.False(world.Review.AiConsented(Me));
    }

    // ── AI 月回顧：產生 ──

    [Fact]
    public void WithoutConsentNothingIsGenerated()
    {
        var world = World.Create(nameof(WithoutConsentNothingIsGenerated));
        world.SubscribePlus();
        world.WriteNovember(Me, days: 6);

        Assert.Equal(ReviewAccess.ConsentRequired, world.Review.AiMonth(Me, 2026, 11).Access);
        Assert.Equal(0, world.Reviewer.Calls);
    }

    /// <summary>只用本人自己寫的：別人同一個月寫的不會被送進去。</summary>
    [Fact]
    public void OnlyYourOwnEntriesAreSentToTheReviewer()
    {
        var world = World.Create(nameof(OnlyYourOwnEntriesAreSentToTheReviewer));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.WriteNovember(Me, days: 6);
        world.WriteNovember(Other, days: 10, content: "別人的心事");

        var review = world.Review.AiMonth(Me, 2026, 11).Value!;

        Assert.True(review.Saved);
        Assert.Equal(6, review.DaysWritten);
        Assert.All(world.Reviewer.LastEntries, x => Assert.Equal(Me, x.UserId));
        Assert.DoesNotContain(world.Reviewer.LastEntries, x => x.Content == "別人的心事");
        Assert.False(review.Text.EndsWith('。'));
    }

    /// <summary>關掉選「留著」：已經產生的照樣看得到，但不會再產生新的月份。</summary>
    [Fact]
    public void KeepingAfterTurningOffStillShowsWhatWasMadeButMakesNoMore()
    {
        var world = World.Create(nameof(KeepingAfterTurningOffStillShowsWhatWasMadeButMakesNoMore));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.WriteNovember(Me, days: 6);
        world.WriteOctober(Me, days: 6);
        world.Review.AiMonth(Me, 2026, 11);

        world.Review.SetAiConsent(Me, false, deleteExisting: false);

        Assert.Equal(ReviewAccess.Ok, world.Review.AiMonth(Me, 2026, 11).Access);
        Assert.Equal(ReviewAccess.ConsentRequired, world.Review.AiMonth(Me, 2026, 10).Access);
    }

    [Fact]
    public void DeletingAfterTurningOffRemovesWhatWasMade()
    {
        var world = World.Create(nameof(DeletingAfterTurningOffRemovesWhatWasMade));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.WriteNovember(Me, days: 6);
        world.Review.AiMonth(Me, 2026, 11);

        world.Review.SetAiConsent(Me, false, deleteExisting: true);

        Assert.DoesNotContain(world.Db.ReviewArtifacts, x => x.Kind == ReviewArtifactKinds.AiMonth);
        Assert.Equal(ReviewAccess.ConsentRequired, world.Review.AiMonth(Me, 2026, 11).Access);
    }

    /// <summary>Plus 到期：已產生的照樣看得到；新的要 Plus。</summary>
    [Fact]
    public void AfterPlusEndsMadeReviewsStayButNewOnesNeedPlus()
    {
        var world = World.Create(nameof(AfterPlusEndsMadeReviewsStayButNewOnesNeedPlus));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.WriteNovember(Me, days: 6);
        world.WriteOctober(Me, days: 6);
        world.Review.AiMonth(Me, 2026, 11);

        world.ExpirePlus();

        Assert.Equal(ReviewAccess.Ok, world.Review.AiMonth(Me, 2026, 11).Access);
        Assert.Equal(ReviewAccess.PlusRequired, world.Review.AiMonth(Me, 2026, 10).Access);
    }

    [Fact]
    public void TheCurrentMonthIsNotReviewedAndAThinMonthIsNotSent()
    {
        var world = World.Create(nameof(TheCurrentMonthIsNotReviewedAndAThinMonthIsNotSent));
        world.SubscribePlus();
        world.Review.SetAiConsent(Me, true, false);
        world.WriteNovember(Me, days: 3);

        Assert.Equal(ReviewAccess.BadRequest, world.Review.AiMonth(Me, 2026, 12).Access);
        var thin = world.Review.AiMonth(Me, 2026, 11).Value!;
        Assert.False(thin.EnoughData);
        Assert.Equal(2, thin.DaysNeeded);
        Assert.Equal(0, world.Reviewer.Calls); // 資料不夠就不送
    }

    // ── 匯出 ──

    [Fact]
    public void TheExportHasYourOwnDataAndOnlyTheRepliesYouKeptFromOthers()
    {
        var world = World.Create(nameof(TheExportHasYourOwnDataAndOnlyTheRepliesYouKeptFromOthers));
        world.WriteNovember(Me, days: 1, content: "我的今日");
        world.WriteNovember(Other, days: 1, content: "別人的今日");
        world.Db.RantPosts.AddRange(
            new RantPostRecord { Id = "rant_mine", UserId = Me, Content = "我的樹洞", CreatedAt = Now.AddDays(-2) },
            new RantPostRecord { Id = "rant_theirs", UserId = Other, Content = "別人的樹洞", CreatedAt = Now.AddDays(-2) });
        world.Db.RantReplies.AddRange(
            new RantReplyRecord { Id = "reply_kept", RantPostId = "rant_mine", UserId = Other, Content = "收藏的那句", CreatedAt = Now.AddDays(-1) },
            new RantReplyRecord { Id = "reply_mine", RantPostId = "rant_theirs", UserId = Me, Content = "我回別人的", CreatedAt = Now.AddDays(-1) });
        world.Db.SaveChanges();
        world.Gratitude.Bookmark("rant_mine", "reply_kept", Me);
        world.SubscribePlus();

        var (error, status) = world.Export.Request(Me);
        var json = world.Export.Download(Me, status!.ExportId)!;

        Assert.Equal(ExportRequestError.None, error);
        Assert.Equal("ready", status.Status);
        Assert.Contains("我的今日", json);
        Assert.Contains("我的樹洞", json);
        Assert.Contains("我回別人的", json);
        Assert.Contains("收藏的那句", json);
        Assert.DoesNotContain("別人的今日", json);
        Assert.DoesNotContain("別人的樹洞", json); // 自己的回應只附貼文代號，不附別人的貼文
        Assert.DoesNotContain("fake:success", json); // 購買憑證不匯出
        Assert.Contains("plus_yearly", json);
        JsonDocument.Parse(json); // 合法的 JSON
        Assert.Single(world.Db.Notifications, x => x.Body == "你的資料已經整理好了");
    }

    [Fact]
    public void OneExportPerDay()
    {
        var world = World.Create(nameof(OneExportPerDay));

        Assert.Equal(ExportRequestError.None, world.Export.Request(Me).Error);
        Assert.Equal(ExportRequestError.AlreadyToday, world.Export.Request(Me).Error);

        world.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(ExportRequestError.None, world.Export.Request(Me).Error);
    }

    [Fact]
    public void OnlyYouCanReadYourExportAndOnlyForSevenDays()
    {
        var world = World.Create(nameof(OnlyYouCanReadYourExportAndOnlyForSevenDays));
        var id = world.Export.Request(Me).Status!.ExportId;

        Assert.Null(world.Export.Status(Other, id));
        Assert.Null(world.Export.Download(Other, id));

        world.Clock.Advance(DataExportService.DownloadWindow);
        Assert.Equal("expired", world.Export.Status(Me, id)!.Status);
        Assert.Null(world.Export.Download(Me, id));
    }

    /// <summary>隱私頁那一列看最近一份：沒有就是 null；有就是最新的那份，過期顯示 expired；看不到別人的。</summary>
    [Fact]
    public void TheLatestExportIsYourNewestOne()
    {
        var world = World.Create(nameof(TheLatestExportIsYourNewestOne));
        Assert.Null(world.Export.Latest(Me));

        world.Export.Request(Me);
        world.Clock.Advance(TimeSpan.FromDays(1));
        var second = world.Export.Request(Me).Status!.ExportId;

        Assert.Equal(second, world.Export.Latest(Me)!.ExportId);
        Assert.Equal("ready", world.Export.Latest(Me)!.Status);
        Assert.Null(world.Export.Latest(Other));

        world.Clock.Advance(DataExportService.DownloadWindow);
        Assert.Equal("expired", world.Export.Latest(Me)!.Status);
    }

    // ── 測試資料 ──

    private sealed class World
    {
        public required AppDbContext Db { get; init; }
        public required ManualClock Clock { get; init; }
        public required BillingService Billing { get; init; }
        public required ReviewService Review { get; init; }
        public required CountingReviewer Reviewer { get; init; }
        public required RantGratitudeService Gratitude { get; init; }
        public required DataExportService Export { get; init; }
        private int counter;

        public static World Create(string databaseName)
        {
            var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
            db.Users.AddRange(TestWorld.User(Me), TestWorld.User(Other));
            db.SaveChanges();

            var collection = new ServiceCollection();
            collection.AddSingleton(db);
            var provider = collection.BuildServiceProvider();

            var clock = new ManualClock(Now);
            var storage = TestWorld.Storage();
            var billing = new BillingService(provider, storage, new FakePurchaseVerifier(), BillingCatalog.Default, clock,
                Options.Create(new PaidOptionsOptions { Enabled = true }));
            var entitlements = new EntitlementService(provider, storage, billing, BillingCatalog.Default, clock);
            var reviewer = new CountingReviewer();
            var review = new ReviewService(provider, storage, entitlements, reviewer, clock);
            var notifications = new NotificationService(storage, provider);
            var rants = new RantService(storage, new TodayAnalyzerService(), new ModerationService(), provider);
            var gratitude = new RantGratitudeService(provider, storage, rants, notifications, clock);

            return new World
            {
                Db = db,
                Clock = clock,
                Billing = billing,
                Review = review,
                Reviewer = reviewer,
                Gratitude = gratitude,
                Export = new DataExportService(provider, storage, new ProfileLookup(provider, storage), gratitude, review,
                    billing, notifications, clock),
            };
        }

        public void WriteNovember(string userId, int days, string content = "十一月") => Write(userId, 11, days, content);
        public void WriteOctober(string userId, int days) => Write(userId, 10, days, "十月");

        private void Write(string userId, int month, int days, string content)
        {
            for (var day = 1; day <= days; day++)
            {
                Db.TodayEntries.Add(new TodayEntryRecord
                {
                    Id = $"entry_{++counter}",
                    UserId = userId,
                    Content = content,
                    EventType = EventType.WORK_STRESS.ToString(),
                    EmotionTags = [EmotionTag.TIRED.ToString()],
                    CreatedAt = new DateTimeOffset(2026, month, day, 20, 0, 0, Taiwan).ToUniversalTime(),
                });
            }
            Db.SaveChanges();
        }

        public void SubscribePlus()
            => Assert.True(Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, $"fake:success:{Guid.NewGuid():N}").Result.Ok);

        public void ExpirePlus() => Assert.NotNull(Billing.MockExpire(Me));
    }

    /// <summary>記下被送進去的內容，用來證明只有本人的今日紀錄。</summary>
    private sealed class CountingReviewer : IAiMonthReviewer
    {
        private readonly OfflineMonthReviewer inner = new();
        public int Calls { get; private set; }
        public IReadOnlyList<TodayEntry> LastEntries { get; private set; } = [];
        public string Name => "counting";

        public string Review(string period, IReadOnlyList<TodayEntry> ownEntries)
        {
            Calls++;
            LastEntries = ownEntries;
            return inner.Review(period, ownEntries);
        }
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }
}
