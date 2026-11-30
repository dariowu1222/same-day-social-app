using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Review;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 回顧（UI 規格 S13、4.2）：最近 7 天免費，更早的與長期起伏要 Plus；
/// 每月心情卡、年度回顧冊產生過就留著，Plus 到期後照樣看得到。日期一律是台灣的日曆日。
/// </summary>
public sealed class ReviewTests
{
    private const string Me = "user_me";
    private static readonly TimeSpan Taiwan = TimeSpan.FromHours(8);

    // 台灣時間 2026-12-15 10:00
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, Taiwan);

    // ── 每一天 ──

    [Fact]
    public void TheLastSevenDaysAreFreeAndIncludeWhatWasWritten()
    {
        var world = World.Create(nameof(TheLastSevenDaysAreFreeAndIncludeWhatWasWritten));
        world.Entry(Now.AddHours(-2), "今天開會開到好累", EventType.WORK_STRESS, EmotionTag.TIRED);

        var result = world.Review.Days(Me, null, null);

        Assert.Equal(ReviewAccess.Ok, result.Access);
        Assert.Equal(7, result.Value!.Count);
        Assert.Equal("2026-12-09", result.Value[0].Date);
        var today = result.Value[^1];
        Assert.Equal("2026-12-15", today.Date);
        Assert.True(today.HasEntry);
        Assert.Equal(EmotionTag.TIRED, today.Mood);
        Assert.Equal("今天開會開到好累", today.Entries.Single().Content);
        Assert.All(result.Value[..^1], day => Assert.False(day.HasEntry));
    }

    [Fact]
    public void AnythingOlderThanSevenDaysNeedsPlus()
    {
        var world = World.Create(nameof(AnythingOlderThanSevenDaysNeedsPlus));

        var free = world.Review.Days(Me, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 15));
        Assert.Equal(ReviewAccess.PlusRequired, free.Access);

        world.SubscribePlus();
        var plus = world.Review.Days(Me, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 15));
        Assert.Equal(ReviewAccess.Ok, plus.Access);
        Assert.Equal(45, plus.Value!.Count);
    }

    /// <summary>台灣晚上 11 點半寫的，算那一天，不是 UTC 的隔天或前一天。</summary>
    [Fact]
    public void DaysFollowTaiwanTime()
    {
        var world = World.Create(nameof(DaysFollowTaiwanTime));
        world.Entry(new DateTimeOffset(2026, 12, 14, 23, 30, 0, Taiwan), "睡前", EventType.RANDOM, EmotionTag.CALM);
        world.Entry(new DateTimeOffset(2026, 12, 15, 0, 30, 0, Taiwan), "半夜", EventType.RANDOM, EmotionTag.LONELY);

        var days = world.Review.Days(Me, null, null).Value!;

        Assert.Equal(EmotionTag.CALM, days.Single(x => x.Date == "2026-12-14").Mood);
        Assert.Equal(EmotionTag.LONELY, days.Single(x => x.Date == "2026-12-15").Mood);
    }

    /// <summary>一天寫了好幾則：出現最多的心情；一樣多時取最後寫的那則。</summary>
    [Fact]
    public void TheMoodOfADayIsTheMostFrequentWithTheLatestBreakingTies()
    {
        var world = World.Create(nameof(TheMoodOfADayIsTheMostFrequentWithTheLatestBreakingTies));
        world.Entry(Now.AddHours(-5), "a", EventType.WORK_STRESS, EmotionTag.ANGRY);
        world.Entry(Now.AddHours(-4), "b", EventType.WORK_STRESS, EmotionTag.TIRED);
        world.Entry(Now.AddHours(-3), "c", EventType.FAMILY, EmotionTag.TIRED, EmotionTag.SAD);
        world.Entry(Now.AddHours(-2), "d", EventType.FAMILY, EmotionTag.SAD);

        var today = world.Review.Days(Me, null, null).Value![^1];

        Assert.Equal(EmotionTag.SAD, today.Mood);           // TIRED 和 SAD 都兩次，SAD 比較晚
        Assert.Equal(EventType.FAMILY, today.EventType);    // 兩種各兩則，FAMILY 比較晚
        Assert.Equal(4, today.Entries.Count);
    }

    /// <summary>只看得到自己的。</summary>
    [Fact]
    public void OnlyYourOwnEntriesAppear()
    {
        var world = World.Create(nameof(OnlyYourOwnEntriesAppear));
        world.Entry(Now.AddHours(-1), "別人的", EventType.RANDOM, EmotionTag.HAPPY, userId: "user_other");

        Assert.All(world.Review.Days(Me, null, null).Value!, day => Assert.False(day.HasEntry));
    }

    [Theory]
    [InlineData("2026-12-15", "2026-12-01")] // 起點在終點之後
    [InlineData("2025-01-01", "2026-12-15")] // 超過上限
    public void ABadRangeIsRejected(string from, string to)
    {
        var world = World.Create(nameof(ABadRangeIsRejected) + from + to);
        world.SubscribePlus();

        Assert.Equal(ReviewAccess.BadRequest,
            world.Review.Days(Me, DateOnly.Parse(from), DateOnly.Parse(to)).Access);
    }

    // ── 長期起伏與常見的事 ──

    [Fact]
    public void TheSummaryNeedsPlus()
    {
        var world = World.Create(nameof(TheSummaryNeedsPlus));

        Assert.Equal(ReviewAccess.PlusRequired, world.Review.Summary(Me, "4w").Access);
    }

    [Fact]
    public void TheSummaryListsTheTopThreeRealEventsAndOneMoodPerDay()
    {
        var world = World.Create(nameof(TheSummaryListsTheTopThreeRealEventsAndOneMoodPerDay));
        world.SubscribePlus();
        for (var i = 0; i < 5; i++) world.Entry(Now.AddDays(-i), "隨便", EventType.RANDOM, EmotionTag.CALM);
        for (var i = 0; i < 4; i++) world.Entry(Now.AddDays(-i).AddHours(-1), "工作", EventType.WORK_STRESS, EmotionTag.TIRED);
        for (var i = 0; i < 3; i++) world.Entry(Now.AddDays(-i).AddHours(-2), "家裡", EventType.FAMILY, EmotionTag.SAD);
        world.Entry(Now.AddHours(-3), "錢", EventType.MONEY, EmotionTag.ANXIOUS);
        world.Entry(Now.AddHours(-4), "健康", EventType.HEALTH, EmotionTag.ANXIOUS);
        world.Entry(Now.AddHours(-5), "健康", EventType.HEALTH, EmotionTag.ANXIOUS);

        var summary = world.Review.Summary(Me, "4w").Value!;

        Assert.Equal(28, summary.MoodSeries.Count);
        Assert.Equal("2026-12-15", summary.To);
        Assert.Equal(
            [EventType.WORK_STRESS, EventType.FAMILY, EventType.HEALTH],
            summary.TopEventTypes.Select(x => x.EventType));
        Assert.DoesNotContain(summary.TopEventTypes, x => x.EventType == EventType.RANDOM);
    }

    [Fact]
    public void AnUnknownRangeIsRejected()
    {
        var world = World.Create(nameof(AnUnknownRangeIsRejected));
        world.SubscribePlus();

        Assert.Equal(ReviewAccess.BadRequest, world.Review.Summary(Me, "1y").Access);
    }

    // ── 每月心情卡 ──

    /// <summary>
    /// 已經結束、有內容的月份：Plus 第一次打開時存成成品。之後 Plus 到期了照樣看得到——
    /// 但沒產生過的月份就不能再產生。
    /// </summary>
    [Fact]
    public void AFinishedMonthIsKeptAfterPlusEndsButNoNewOnesAreMade()
    {
        var world = World.Create(nameof(AFinishedMonthIsKeptAfterPlusEndsButNoNewOnesAreMade));
        for (var day = 1; day <= 6; day++)
        {
            world.Entry(new DateTimeOffset(2026, 11, day, 20, 0, 0, Taiwan), "十一月", EventType.STUDY, EmotionTag.ANXIOUS);
            world.Entry(new DateTimeOffset(2026, 10, day, 20, 0, 0, Taiwan), "十月", EventType.STUDY, EmotionTag.CALM);
        }
        world.SubscribePlus();

        var november = world.Review.Month(Me, 2026, 11);
        Assert.True(november.Value!.Saved);
        Assert.True(november.Value.Complete);
        Assert.Equal(6, november.Value.DaysWritten);
        Assert.Equal(EmotionTag.ANXIOUS, november.Value.Mood);

        world.ExpirePlus();

        var kept = world.Review.Month(Me, 2026, 11);
        Assert.Equal(ReviewAccess.Ok, kept.Access);
        Assert.Equal(6, kept.Value!.DaysWritten);
        Assert.Equal(ReviewAccess.PlusRequired, world.Review.Month(Me, 2026, 10).Access);
    }

    /// <summary>進行中的月份即時算、不存：資料還在變。</summary>
    [Fact]
    public void TheCurrentMonthIsLiveAndNotSaved()
    {
        var world = World.Create(nameof(TheCurrentMonthIsLiveAndNotSaved));
        for (var day = 1; day <= 6; day++)
        {
            world.Entry(new DateTimeOffset(2026, 12, day, 20, 0, 0, Taiwan), "十二月", EventType.WORK, EmotionTag.HAPPY);
        }
        world.SubscribePlus();

        var december = world.Review.Month(Me, 2026, 12).Value!;

        Assert.False(december.Complete);
        Assert.False(december.Saved);
        Assert.Empty(world.Db.ReviewArtifacts);
    }

    /// <summary>寫不到 5 天：「再寫幾天，這個月的卡片就會出現」，不存成成品。</summary>
    [Fact]
    public void AThinMonthSaysHowManyMoreDaysAndIsNotSaved()
    {
        var world = World.Create(nameof(AThinMonthSaysHowManyMoreDaysAndIsNotSaved));
        for (var day = 1; day <= 3; day++)
        {
            world.Entry(new DateTimeOffset(2026, 11, day, 20, 0, 0, Taiwan), "寫了三天", EventType.RANDOM, EmotionTag.CALM);
        }
        world.SubscribePlus();

        var card = world.Review.Month(Me, 2026, 11).Value!;

        Assert.False(card.EnoughData);
        Assert.Equal(2, card.DaysNeeded);
        Assert.False(card.Saved);
    }

    [Fact]
    public void AFutureMonthIsRejected()
    {
        var world = World.Create(nameof(AFutureMonthIsRejected));
        world.SubscribePlus();

        Assert.Equal(ReviewAccess.BadRequest, world.Review.Month(Me, 2027, 1).Access);
        Assert.Equal(ReviewAccess.BadRequest, world.Review.Month(Me, 2026, 13).Access);
    }

    // ── 年度回顧冊 ──

    [Fact]
    public void AFinishedYearBookIsKeptAfterPlusEnds()
    {
        var world = World.Create(nameof(AFinishedYearBookIsKeptAfterPlusEnds));
        foreach (var month in new[] { 3, 6, 9 })
        {
            for (var day = 1; day <= 10; day++)
            {
                world.Entry(new DateTimeOffset(2025, month, day, 20, 0, 0, Taiwan), "去年", EventType.FRIENDSHIP, EmotionTag.HAPPY);
            }
        }
        world.SubscribePlus();

        var book = world.Review.Year(Me, 2025).Value!;
        Assert.True(book.Saved);
        Assert.Equal(12, book.Months.Count);
        Assert.Equal(10, book.Months.Single(x => x.Period == "2025-06").DaysWritten);
        Assert.Equal(EventType.FRIENDSHIP, book.TopEventTypes.Single().EventType);

        world.ExpirePlus();
        Assert.Equal(ReviewAccess.Ok, world.Review.Year(Me, 2025).Access);
        Assert.Equal(ReviewAccess.PlusRequired, world.Review.Year(Me, 2024).Access); // 那一年完全沒有 Plus
    }

    /// <summary>年冊至少要寫 30 天（PM 定案）。</summary>
    [Fact]
    public void AYearBookNeedsThirtyDays()
    {
        var world = World.Create(nameof(AYearBookNeedsThirtyDays));
        for (var day = 1; day <= 29; day++)
        {
            world.Entry(new DateTimeOffset(2025, 4, 1, 20, 0, 0, Taiwan).AddDays(day), "去年", EventType.WORK, EmotionTag.CALM);
        }
        world.SubscribePlus();

        var book = world.Review.Year(Me, 2025).Value!;

        Assert.False(book.EnoughData);
        Assert.False(book.Saved);
    }

    // ── 期間內任何一天是 Plus 就算（PM 定案）──

    /// <summary>
    /// 11 月中訂了幾天就取消、從沒打開過回顧——12 月 Plus 已經沒了，11 月的心情卡照樣做得出來。
    /// 10 月完全在 Plus 之外，做不出來。
    /// </summary>
    [Fact]
    public void AMonthWithAnyPlusDayCanStillBeMadeAfterPlusEnds()
    {
        var world = World.Create(nameof(AMonthWithAnyPlusDayCanStillBeMadeAfterPlusEnds));
        for (var day = 1; day <= 6; day++)
        {
            world.Entry(new DateTimeOffset(2026, 11, day, 20, 0, 0, Taiwan), "十一月", EventType.STUDY, EmotionTag.ANXIOUS);
            world.Entry(new DateTimeOffset(2026, 10, day, 20, 0, 0, Taiwan), "十月", EventType.STUDY, EmotionTag.CALM);
        }
        world.PastSubscription(new DateTimeOffset(2026, 11, 28, 9, 0, 0, Taiwan), new DateTimeOffset(2026, 12, 5, 9, 0, 0, Taiwan));

        var november = world.Review.Month(Me, 2026, 11);
        Assert.Equal(ReviewAccess.Ok, november.Access);
        Assert.True(november.Value!.Saved);
        Assert.Equal(ReviewAccess.PlusRequired, world.Review.Month(Me, 2026, 10).Access);
        Assert.Equal(ReviewAccess.Ok, world.Review.Year(Me, 2026).Access); // 一年裡有 Plus 的日子
    }

    /// <summary>退款等於沒付過，那段期間不算。</summary>
    [Fact]
    public void ARefundedSubscriptionDoesNotCount()
    {
        var world = World.Create(nameof(ARefundedSubscriptionDoesNotCount));
        for (var day = 1; day <= 6; day++)
        {
            world.Entry(new DateTimeOffset(2026, 11, day, 20, 0, 0, Taiwan), "十一月", EventType.STUDY, EmotionTag.ANXIOUS);
        }
        world.PastSubscription(new DateTimeOffset(2026, 11, 2, 9, 0, 0, Taiwan), new DateTimeOffset(2026, 11, 9, 9, 0, 0, Taiwan),
            PurchaseStatuses.Refunded);

        Assert.Equal(ReviewAccess.PlusRequired, world.Review.Month(Me, 2026, 11).Access);
    }

    // ── 測試資料 ──

    private sealed class World
    {
        public required AppDbContext Db { get; init; }
        public required BillingService Billing { get; init; }
        public required ReviewService Review { get; init; }
        private int counter;

        public static World Create(string databaseName)
        {
            var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
            db.Users.AddRange(TestWorld.User(Me), TestWorld.User("user_other"));
            db.SaveChanges();

            var collection = new ServiceCollection();
            collection.AddSingleton(db);
            var provider = collection.BuildServiceProvider();

            var clock = new FixedClock(Now);
            var storage = TestWorld.Storage();
            var billing = new BillingService(provider, storage, new FakePurchaseVerifier(), BillingCatalog.Default, clock,
                Options.Create(new PaidOptionsOptions { Enabled = true }));
            var entitlements = new EntitlementService(provider, storage, billing, BillingCatalog.Default, clock);

            return new World
            {
                Db = db,
                Billing = billing,
                Review = new ReviewService(provider, storage, entitlements, new OfflineMonthReviewer(), clock),
            };
        }

        public void Entry(DateTimeOffset at, string content, EventType eventType, params EmotionTag[] emotions)
            => Entry(at, content, eventType, Me, emotions);

        public void Entry(DateTimeOffset at, string content, EventType eventType, EmotionTag emotion, string userId)
            => Entry(at, content, eventType, userId, [emotion]);

        private void Entry(DateTimeOffset at, string content, EventType eventType, string userId, EmotionTag[] emotions)
        {
            Db.TodayEntries.Add(new TodayEntryRecord
            {
                Id = $"entry_{++counter}",
                UserId = userId,
                Content = content,
                EventType = eventType.ToString(),
                EmotionTags = emotions.Select(x => x.ToString()).ToArray(),
                CreatedAt = at.ToUniversalTime(),
            });
            Db.SaveChanges();
        }

        public void SubscribePlus()
            => Assert.True(Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, $"fake:success:{Guid.NewGuid():N}").Result.Ok);

        public void ExpirePlus() => Assert.NotNull(Billing.MockExpire(Me));

        /// <summary>一筆已經結束的訂閱（預設是取消續訂、自然到期）。</summary>
        public void PastSubscription(DateTimeOffset start, DateTimeOffset end, string status = PurchaseStatuses.Cancelled)
        {
            Db.Purchases.Add(new PurchaseRecord
            {
                Id = $"purchase_{++counter}",
                UserId = Me,
                ProductId = BillingCatalog.PlusMonthly,
                PurchaseToken = $"fake:success:past{counter}",
                Kind = PurchaseKinds.Subscription,
                Status = status,
                StartsAt = start.ToUniversalTime(),
                ExpiresAt = end.ToUniversalTime(),
                CreatedAt = start.ToUniversalTime(),
                UpdatedAt = end.ToUniversalTime(),
            });
            Db.SaveChanges();
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }
}
