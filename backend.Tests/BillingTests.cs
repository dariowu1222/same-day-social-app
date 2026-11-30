using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 付費底層：兌換憑證、試用、到期、取消續訂、退款、恢復購買、後台給的權益，
/// 以及「付費功能關閉時 API 根本不存在」。
///
/// 規則的共同點：開通只有一條路（後端驗過憑證），時間只看伺服器。
/// </summary>
public sealed class BillingTests
{
    private const string Me = "user_me";
    private const string Other = "user_other";
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    // ── 假金流 ──

    [Theory]
    [InlineData("fake:success:a", VerificationOutcome.Verified)]
    [InlineData("fake:fail:a", VerificationOutcome.Failed)]
    [InlineData("fake:cancel:a", VerificationOutcome.Cancelled)]
    [InlineData("fake:pending:a", VerificationOutcome.Pending)]
    [InlineData("fake:whatever:a", VerificationOutcome.Failed)]
    [InlineData("fake:success:", VerificationOutcome.Failed)]
    [InlineData("GPA.1234-5678-real-looking", VerificationOutcome.Failed)]
    [InlineData("", VerificationOutcome.Failed)]
    public async Task TheFakeVerifierReadsTheOutcomeFromTheToken(string token, VerificationOutcome expected)
    {
        var result = await new FakePurchaseVerifier().VerifyAsync(BillingCatalog.PlusMonthly, token, default);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == VerificationOutcome.Verified, result.OrderId != null);
    }

    // ── 訂閱 ──

    /// <summary>第一次訂閱：7 天試用，Plus 立刻生效，價格記下來（早期訂閱者鎖價靠這筆）。</summary>
    [Fact]
    public async Task AFirstSubscriptionStartsWithASevenDayTrial()
    {
        var world = World.Create(nameof(AFirstSubscriptionStartsWithASevenDayTrial));

        var result = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.True(result.Ok);
        Assert.True(result.Purchase!.IsTrial);
        Assert.Equal(Start.AddDays(7), result.Purchase.ExpiresAt);
        Assert.Equal(150, result.Purchase.PriceTwd);
        var now = world.Entitlements.For(Me);
        Assert.True(now.PlusActive);
        Assert.Equal(PlusSource.Subscription, now.Source);
        Assert.True(now.IsTrial);
        Assert.All(Features.Plus, feature => Assert.True(now.Has(feature)));
    }

    /// <summary>試用只有一次。到期之後再訂，從付費週期開始算，不再送 7 天。</summary>
    [Fact]
    public async Task TheTrialIsOnlyForTheFirstSubscription()
    {
        var world = World.Create(nameof(TheTrialIsOnlyForTheFirstSubscription));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Clock.Advance(TimeSpan.FromDays(8));

        var again = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, "fake:success:2");

        Assert.True(again.Ok);
        Assert.False(again.Purchase!.IsTrial);
        Assert.Equal(world.Clock.GetUtcNow().AddYears(1), again.Purchase.ExpiresAt);
        Assert.Equal(1190, again.Purchase.PriceTwd);
    }

    /// <summary>付款處理中沒完成的那一筆不算「用過試用」。</summary>
    [Fact]
    public async Task AnUnfinishedPendingPurchaseDoesNotUseUpTheTrial()
    {
        var world = World.Create(nameof(AnUnfinishedPendingPurchaseDoesNotUseUpTheTrial));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:pending:1");

        var paid = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:2");

        Assert.True(paid.Purchase!.IsTrial);
    }

    /// <summary>到期看伺服器時間：過了就沒有，不需要任何排程去改狀態。</summary>
    [Fact]
    public async Task PlusEndsWhenTheServerClockPassesTheExpiry()
    {
        var world = World.Create(nameof(PlusEndsWhenTheServerClockPassesTheExpiry));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        world.Clock.Advance(TimeSpan.FromDays(7).Subtract(TimeSpan.FromSeconds(1)));
        Assert.True(world.Entitlements.For(Me).PlusActive);

        world.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(world.Entitlements.For(Me).PlusActive);
        Assert.Empty(world.Entitlements.For(Me).Features);
    }

    [Fact]
    public async Task YouCannotSubscribeTwiceAtTheSameTime()
    {
        var world = World.Create(nameof(YouCannotSubscribeTwiceAtTheSameTime));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        var second = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, "fake:success:2");

        Assert.Equal(RedeemError.AlreadySubscribed, second.Error);
        Assert.Single(world.Db.Purchases);
    }

    // ── 付款沒成功 ──

    [Theory]
    [InlineData("fake:fail:1", RedeemError.PaymentFailed)]
    [InlineData("fake:cancel:1", RedeemError.PaymentCancelled)]
    [InlineData("not-a-token", RedeemError.PaymentFailed)]
    public async Task AFailedOrCancelledPaymentLeavesNothingBehind(string token, RedeemError expected)
    {
        var world = World.Create(nameof(AFailedOrCancelledPaymentLeavesNothingBehind) + token);

        var result = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, token);

        Assert.Equal(expected, result.Error);
        Assert.Empty(world.Db.Purchases);
        Assert.False(world.Entitlements.For(Me).PlusActive);
    }

    /// <summary>處理中：記下來但不開通。同一張憑證再送一次，還是處理中，不會變成兩筆。</summary>
    [Fact]
    public async Task APendingPaymentIsRecordedButGrantsNothing()
    {
        var world = World.Create(nameof(APendingPaymentIsRecordedButGrantsNothing));

        var first = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:pending:1");
        var again = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:pending:1");

        Assert.True(first.Pending);
        Assert.True(again.Pending);
        Assert.True(again.Restored);
        Assert.Single(world.Db.Purchases);
        Assert.False(world.Entitlements.For(Me).PlusActive);
    }

    [Theory]
    [InlineData("no_such_product", "fake:success:1", RedeemError.ProductNotFound)]
    [InlineData(null, "fake:success:1", RedeemError.ProductNotFound)]
    [InlineData(BillingCatalog.PlusMonthly, "", RedeemError.MissingToken)]
    [InlineData(BillingCatalog.PlusMonthly, "   ", RedeemError.MissingToken)]
    [InlineData(BillingCatalog.PlusMonthly, null, RedeemError.MissingToken)]
    public async Task ABadRequestIsRejectedBeforeAnythingIsVerified(string? productId, string? token, RedeemError expected)
    {
        var world = World.Create(nameof(ABadRequestIsRejectedBeforeAnythingIsVerified) + productId + token);

        Assert.Equal(expected, (await world.Billing.RedeemAsync(Me, productId, token)).Error);
        Assert.Empty(world.Db.Purchases);
    }

    // ── 同一張憑證 ──

    /// <summary>同一張憑證是你的：當作恢復，不重複開通、不多一筆。</summary>
    [Fact]
    public async Task RedeemingYourOwnTokenAgainIsARestoreNotANewPurchase()
    {
        var world = World.Create(nameof(RedeemingYourOwnTokenAgainIsARestoreNotANewPurchase));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        var again = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.True(again.Ok);
        Assert.True(again.Restored);
        Assert.Single(world.Db.Purchases);
    }

    /// <summary>別人的憑證不會變成你的——不論是拿來兌換還是恢復。</summary>
    [Fact]
    public async Task SomebodyElsesTokenCannotBeMovedToYourAccount()
    {
        var world = World.Create(nameof(SomebodyElsesTokenCannotBeMovedToYourAccount));
        await world.Billing.RedeemAsync(Other, BillingCatalog.PlusMonthly, "fake:success:theirs");

        var redeem = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:theirs");
        var restore = await world.Billing.RestoreAsync(Me, [(BillingCatalog.PlusMonthly, "fake:success:theirs")]);

        Assert.Equal(RedeemError.TokenUsedByAnotherAccount, redeem.Error);
        Assert.Equal(RedeemError.TokenUsedByAnotherAccount, restore.Single().Error);
        Assert.False(world.Entitlements.For(Me).PlusActive);
        Assert.Equal(Other, world.Db.Purchases.Single().UserId);
    }

    /// <summary>同一張憑證拿去換另一個商品也不行。</summary>
    [Fact]
    public async Task ATokenIsTiedToTheProductItWasBoughtFor()
    {
        var world = World.Create(nameof(ATokenIsTiedToTheProductItWasBoughtFor));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        var swapped = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, "fake:success:1");

        Assert.Equal(RedeemError.TokenUsedByAnotherAccount, swapped.Error);
    }

    [Fact]
    public async Task RestoreBringsBackYourOwnPurchases()
    {
        var world = World.Create(nameof(RestoreBringsBackYourOwnPurchases));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        var results = await world.Billing.RestoreAsync(Me, [(BillingCatalog.PlusMonthly, "fake:success:1")]);

        Assert.True(results.Single().Restored);
        Assert.True(world.Entitlements.For(Me).PlusActive);
    }

    // ── 取消與退款 ──

    /// <summary>取消續訂：權益用到期滿，只是不再自動續。</summary>
    [Fact]
    public async Task CancellingKeepsPlusUntilTheEndOfThePeriod()
    {
        var world = World.Create(nameof(CancellingKeepsPlusUntilTheEndOfThePeriod));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        var cancelled = world.Billing.CancelSubscription(Me);

        Assert.NotNull(cancelled);
        var now = world.Entitlements.For(Me);
        Assert.True(now.PlusActive);
        Assert.False(now.AutoRenew);

        world.Clock.Advance(TimeSpan.FromDays(8));
        Assert.False(world.Entitlements.For(Me).PlusActive);
    }

    [Fact]
    public void CancellingWithoutASubscriptionDoesNothing()
    {
        var world = World.Create(nameof(CancellingWithoutASubscriptionDoesNothing));

        Assert.Null(world.Billing.CancelSubscription(Me));
    }

    /// <summary>接了真的金流之後，取消是在 Play 商店裡做的，不能由 App 呼叫我們取消。</summary>
    [Fact]
    public async Task OnlyTheFakeProviderCanCancelFromTheApp()
    {
        var world = World.Create(nameof(OnlyTheFakeProviderCanCancelFromTheApp), provider: "GooglePlay");
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.Null(world.Billing.CancelSubscription(Me));
        Assert.True(world.Entitlements.For(Me).AutoRenew);
    }

    [Fact]
    public async Task ARefundTakesPlusAwayImmediately()
    {
        var world = World.Create(nameof(ARefundTakesPlusAwayImmediately));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.True(world.Billing.MarkRefunded("fake:success:1"));

        Assert.False(world.Entitlements.For(Me).PlusActive);
        Assert.False(world.Billing.MarkRefunded("fake:success:unknown"));
    }

    // ── 單次購買 ──

    [Fact]
    public async Task AOneTimePurchaseIsOwnedForeverAndCannotBeBoughtTwice()
    {
        var catalog = new BillingCatalog(
        [
            .. BillingCatalog.Default.Products,
            new BillingProduct("theme_test", ProductKind.OneTime, "測試主題", 60, BillingPeriod.None, 0, ["theme:test"]),
        ]);
        var world = World.Create(nameof(AOneTimePurchaseIsOwnedForeverAndCannotBeBoughtTwice), catalog: catalog);

        var bought = await world.Billing.RedeemAsync(Me, "theme_test", "fake:success:1");
        world.Clock.Advance(TimeSpan.FromDays(3650));
        var twice = await world.Billing.RedeemAsync(Me, "theme_test", "fake:success:2");

        Assert.True(bought.Ok);
        Assert.Null(bought.Purchase!.ExpiresAt);
        Assert.Equal(RedeemError.AlreadyOwned, twice.Error);
        var now = world.Entitlements.For(Me);
        Assert.False(now.PlusActive);
        Assert.Equal(["theme_test"], now.OwnedProducts);
        Assert.True(now.Has("theme:test"));
    }

    // ── 後台給的權益（users.membership_tier）──

    [Theory]
    [InlineData("PREMIUM", null, true)]
    [InlineData("VIP", null, true)]
    [InlineData("premium", 30, true)]
    [InlineData("PREMIUM", -1, false)] // 這欄以前沒人檢查：過期的 PREMIUM 要當 FREE
    [InlineData("FREE", null, false)]
    [InlineData("something_else", null, false)]
    public void AnAdminGrantCountsOnlyUntilItExpires(string tier, int? daysLeft, bool expected)
    {
        var world = World.Create(nameof(AnAdminGrantCountsOnlyUntilItExpires) + tier + daysLeft);
        var user = world.Db.Users.Single(x => x.Id == Me);
        user.MembershipTier = tier;
        user.MembershipExpiresAt = daysLeft is { } days ? Start.AddDays(days) : null;
        world.Db.SaveChanges();

        var now = world.Entitlements.For(Me);

        Assert.Equal(expected, now.PlusActive);
        Assert.Equal(expected ? PlusSource.Admin : PlusSource.None, now.Source);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("user_nobody")]
    public void SomebodyWithNothingGetsTheFreeTier(string? userId)
    {
        var world = World.Create(nameof(SomebodyWithNothingGetsTheFreeTier) + userId);

        var now = world.Entitlements.For(userId);

        Assert.False(now.PlusActive);
        Assert.Empty(now.Features);
    }

    /// <summary>
    /// 端到端（品管建議）：設定成真金流、真的驗證者還沒接上時，送假的成功憑證走完整個兌換——
    /// 沒有購買紀錄、權益沒開通、狀態仍是免費。
    /// </summary>
    [Theory]
    [InlineData("GooglePlay")]
    [InlineData("googleplay")]
    public async Task WithARealProviderAFakeTokenUnlocksNothing(string provider)
    {
        var world = World.Create(nameof(WithARealProviderAFakeTokenUnlocksNothing) + provider, provider, verifierFromSettings: true);

        var result = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:abc");

        Assert.False(result.Ok);
        Assert.Empty(world.Db.Purchases);
        Assert.False(world.Entitlements.For(Me).PlusActive);
        Assert.Equal("none", world.Entitlements.StatusOf(Me).Status);
    }

    // ── 開關關閉時 API 不存在 ──

    [Fact]
    public void WithThePaidFeatureOffTheBillingApiDoesNotExist()
    {
        var off = ControllersWith(paidOptionsEnabled: false);
        var on = ControllersWith(paidOptionsEnabled: true);

        Type[] paidOnly = [typeof(PlusController), typeof(PlusMockController), typeof(BillingMaintenanceController), typeof(RantGratitudeController),
            typeof(ReviewController), typeof(WritingPromptsController), typeof(StoreController),
            typeof(DataExportController)];
        Assert.All(paidOnly, type => Assert.DoesNotContain(type, off));
        Assert.All(paidOnly, type => Assert.Contains(type, on));
        // 其他 controller 一個不少、一個不多
        Assert.Equal(
            on.Except(paidOnly).Select(x => x.FullName).Order(),
            off.Select(x => x.FullName).Order());
    }

    /// <summary>
    /// 真金流時模擬按鈕的路由根本不存在（品管 2026-11-29）：不是回 404，是沒有這個 controller。
    /// 其他付費 controller 照樣在。
    /// </summary>
    [Theory]
    [InlineData("GooglePlay")]
    [InlineData("googleplay")]
    public void WithARealProviderTheMockButtonsDoNotExist(string provider)
    {
        var real = ControllersWith(paidOptionsEnabled: true, provider);
        var fake = ControllersWith(paidOptionsEnabled: true);

        Assert.DoesNotContain(typeof(PlusMockController), real);
        Assert.Contains(typeof(PlusMockController), fake);
        Assert.Contains(typeof(PlusController), real);
        Assert.Equal(fake.Count - 1, real.Count);
    }

    private static List<Type> ControllersWith(bool paidOptionsEnabled, string provider = "Fake")
    {
        var manager = new ApplicationPartManager();
        manager.ApplicationParts.Add(new AssemblyPart(typeof(PlusController).Assembly));
        manager.FeatureProviders.Add(new ControllerFeatureProvider());
        PaidOptionsControllerFeatureProvider.Install(manager, new PaidOptionsOptions { Enabled = paidOptionsEnabled, Provider = provider });

        var feature = new ControllerFeature();
        manager.PopulateFeature(feature);
        return feature.Controllers.Select(x => x.AsType()).ToList();
    }

    // ── 試用到期提醒 ──

    /// <summary>
    /// 試用結束前 2 天內送一則站內通知（規格 S10），寫明哪天起扣多少；之後再跑也不會再送。
    /// 試用 12/1 09:00 UTC（台灣 17:00）開始，12/8 同一時刻結束。
    /// </summary>
    [Fact]
    public async Task TwoDaysBeforeATrialEndsTheSubscriberGetsOneReminder()
    {
        var world = World.Create(nameof(TwoDaysBeforeATrialEndsTheSubscriberGetsOneReminder));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        world.Clock.Advance(TimeSpan.FromDays(4)); // 還剩 3 天：太早
        Assert.Equal(0, world.Billing.SendTrialReminders(world.Notifications));

        world.Clock.Advance(TimeSpan.FromDays(1).Add(TimeSpan.FromMinutes(1))); // 剩不到 2 天
        Assert.Equal(1, world.Billing.SendTrialReminders(world.Notifications));
        Assert.Equal(0, world.Billing.SendTrialReminders(world.Notifications));

        var notice = Assert.Single(world.Db.Notifications);
        Assert.Equal(Me, notice.RecipientId);
        Assert.Equal(BillingService.TrialEndingNotificationType, notice.Type);
        Assert.Equal("同頻 Plus 試用剩 2 天", notice.Title);
        Assert.Equal("12月8日起每月 NT$150，不想續訂可以在 Google Play 取消", notice.Body);
    }

    [Fact]
    public async Task TheYearlyReminderSaysYearlyPrice()
    {
        var world = World.Create(nameof(TheYearlyReminderSaysYearlyPrice));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, "fake:success:1");
        world.Clock.Advance(TimeSpan.FromDays(6.5));

        world.Billing.SendTrialReminders(world.Notifications);

        Assert.Contains("每年 NT$1,190", world.Db.Notifications.Single().Body);
    }

    /// <summary>取消續訂的不會被扣款，不提醒。付費期（不是試用）也不提醒。</summary>
    [Fact]
    public async Task NoReminderForACancelledTrialOrAPaidPeriod()
    {
        var world = World.Create(nameof(NoReminderForACancelledTrialOrAPaidPeriod));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:mine");
        world.Billing.CancelSubscription(Me);

        // 另一個人：試用用過了，這次是付費期，到期前一天也不提醒
        await world.Billing.RedeemAsync(Other, BillingCatalog.PlusMonthly, "fake:success:old");
        world.Clock.Advance(TimeSpan.FromDays(8));
        await world.Billing.RedeemAsync(Other, BillingCatalog.PlusMonthly, "fake:success:paid");
        world.Clock.Advance(TimeSpan.FromDays(29.5));

        Assert.Equal(0, world.Billing.SendTrialReminders(world.Notifications));
        Assert.Empty(world.Db.Notifications);
    }

    /// <summary>排程停了幾天、試用已經過期才跑：不再補送「明天結束」。</summary>
    [Fact]
    public async Task AnAlreadyExpiredTrialGetsNoLateReminder()
    {
        var world = World.Create(nameof(AnAlreadyExpiredTrialGetsNoLateReminder));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Clock.Advance(TimeSpan.FromDays(10));

        Assert.Equal(0, world.Billing.SendTrialReminders(world.Notifications));
    }

    /// <summary>取消或到期不刪任何東西：購買紀錄都還在，重新訂閱後權益回來。</summary>
    [Fact]
    public async Task CancellingOrExpiringDeletesNothingAndResubscribingRestoresPlus()
    {
        var world = World.Create(nameof(CancellingOrExpiringDeletesNothingAndResubscribingRestoresPlus));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Billing.CancelSubscription(Me);
        world.Clock.Advance(TimeSpan.FromDays(30));
        Assert.False(world.Entitlements.For(Me).PlusActive);

        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:2");

        Assert.Equal(2, world.Db.Purchases.Count(x => x.UserId == Me));
        Assert.True(world.Entitlements.For(Me).Has(Features.LongReview));
    }

    // ── 寬限期、續訂、到期（規格 S8 的測試按鈕）──

    /// <summary>續訂扣款失敗：進寬限期，Plus 照常可用；寬限期過了才回到免費版。</summary>
    [Fact]
    public async Task ARenewalFailureKeepsPlusThroughTheGracePeriod()
    {
        var world = World.Create(nameof(ARenewalFailureKeepsPlusThroughTheGracePeriod));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.NotNull(world.Billing.MockRenewalFailure(Me));

        var status = world.Entitlements.StatusOf(Me);
        Assert.Equal("grace", status.Status);
        Assert.Equal(Start + BillingService.GracePeriod, status.GraceEndsAt);
        Assert.True(status.Entitlements.ReviewLong);

        world.Clock.Advance(BillingService.GracePeriod);
        Assert.Equal("expired", world.Entitlements.StatusOf(Me).Status);
        Assert.False(world.Entitlements.For(Me).PlusActive);
    }

    /// <summary>寬限期裡更新付款成功：不中斷，進下一期，鎖價跟著同一筆紀錄留著。</summary>
    [Fact]
    public async Task FixingPaymentDuringGraceContinuesWithoutABreak()
    {
        var world = World.Create(nameof(FixingPaymentDuringGraceContinuesWithoutABreak), launchedAt: Start);
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Billing.MockRenewalFailure(Me);
        world.Clock.Advance(TimeSpan.FromDays(3));

        var renewed = world.Billing.MockRenewal(Me);

        Assert.NotNull(renewed);
        var status = world.Entitlements.StatusOf(Me);
        Assert.Equal("active", status.Status);
        Assert.Null(status.GraceEndsAt);
        Assert.Equal(world.Clock.GetUtcNow().AddMonths(1), status.CurrentPeriodEnd);
        Assert.True(status.PriceLocked);
        Assert.Single(world.Db.Purchases);
    }

    /// <summary>試用結束扣款成功：轉成付費期，下一期從試用結束那天算，不是從按下去那刻。</summary>
    [Fact]
    public async Task ATrialThatRenewsBecomesAPaidPeriodFromTheTrialEnd()
    {
        var world = World.Create(nameof(ATrialThatRenewsBecomesAPaidPeriodFromTheTrialEnd));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Clock.Advance(TimeSpan.FromDays(2));

        world.Billing.MockRenewal(Me);

        var status = world.Entitlements.StatusOf(Me);
        Assert.Equal("active", status.Status);
        Assert.Null(status.TrialEndsAt);
        Assert.Equal(Start.AddDays(7).AddMonths(1), status.CurrentPeriodEnd);
    }

    [Fact]
    public async Task ExpiringEndsPlusNowButKeepsTheRecord()
    {
        var world = World.Create(nameof(ExpiringEndsPlusNowButKeepsTheRecord));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusYearly, "fake:success:1");

        world.Billing.MockExpire(Me);

        Assert.Equal("expired", world.Entitlements.StatusOf(Me).Status);
        Assert.Single(world.Db.Purchases);
        Assert.False(world.Entitlements.StatusOf(Me).TrialEligible);
    }

    /// <summary>已取消續訂的不會再續：模擬續訂與續訂失敗都不適用。</summary>
    [Fact]
    public async Task ACancelledSubscriptionCannotRenewOrFailToRenew()
    {
        var world = World.Create(nameof(ACancelledSubscriptionCannotRenewOrFailToRenew));
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Billing.CancelSubscription(Me);

        Assert.Null(world.Billing.MockRenewal(Me));
        Assert.Null(world.Billing.MockRenewalFailure(Me));
        Assert.Equal("canceled", world.Entitlements.StatusOf(Me).Status);
    }

    [Fact]
    public async Task TheMockButtonsDoNothingWithARealPaymentProvider()
    {
        var world = World.Create(nameof(TheMockButtonsDoNothingWithARealPaymentProvider), provider: "GooglePlay");
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");

        Assert.Null(world.Billing.MockRenewal(Me));
        Assert.Null(world.Billing.MockRenewalFailure(Me));
        Assert.Null(world.Billing.MockExpire(Me));
        Assert.False(world.Entitlements.StatusOf(Me).IsTest);
    }

    // ── 狀態（規格 4.1）──

    [Fact]
    public async Task TheStatusWalksThroughEveryState()
    {
        var world = World.Create(nameof(TheStatusWalksThroughEveryState));
        var none = world.Entitlements.StatusOf(Me);
        Assert.Equal("none", none.Status);
        Assert.True(none.TrialEligible);
        Assert.True(none.IsTest);
        Assert.False(none.Entitlements.ReviewLong);

        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        var trial = world.Entitlements.StatusOf(Me);
        Assert.Equal("trial", trial.Status);
        Assert.Equal(BillingCatalog.PlusMonthly, trial.PlanId);
        Assert.Equal(Start.AddDays(7), trial.TrialEndsAt);
        Assert.Equal(Start.AddDays(7), trial.ChargeStartsAt);
        Assert.False(trial.TrialEligible);
        Assert.Equal(new PlusFeatureFlags(true, true, true, true), trial.Entitlements);

        world.Billing.CancelSubscription(Me);
        var canceled = world.Entitlements.StatusOf(Me);
        Assert.Equal("canceled", canceled.Status);
        Assert.Null(canceled.ChargeStartsAt); // 取消了就不會再收費
        Assert.False(canceled.AutoRenew);
    }

    /// <summary>後台給的 Plus：畫面當作有效的 Plus，但沒有方案、不會續訂。</summary>
    [Fact]
    public void AnAdminGrantShowsAsActiveWithoutAPlan()
    {
        var world = World.Create(nameof(AnAdminGrantShowsAsActiveWithoutAPlan));
        world.Db.Users.Single(x => x.Id == Me).MembershipTier = "PREMIUM";
        world.Db.SaveChanges();

        var status = world.Entitlements.StatusOf(Me);

        Assert.Equal("active", status.Status);
        Assert.Null(status.PlanId);
        Assert.False(status.AutoRenew);
        Assert.True(status.TrialEligible); // 後台給的不算用過試用
    }

    // ── 鎖價 ──

    [Theory]
    [InlineData(null, false)]    // 還沒設開賣日＝還沒開賣
    [InlineData(-10, true)]      // 開賣第 10 天
    [InlineData(-89, true)]
    [InlineData(-90, false)]     // 滿 90 天就不鎖
    [InlineData(5, false)]       // 開賣日還沒到
    public async Task OnlySubscriptionsStartedWithinNinetyDaysOfLaunchAreLocked(int? launchedDaysFromNow, bool locked)
    {
        DateTimeOffset? launchedAt = launchedDaysFromNow is { } days ? Start.AddDays(days) : null;
        var world = World.Create(nameof(OnlySubscriptionsStartedWithinNinetyDaysOfLaunchAreLocked) + launchedDaysFromNow,
            launchedAt: launchedAt);

        Assert.Equal(locked, world.Entitlements.StatusOf(Me).PriceLockEligible);
        var bought = await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        Assert.Equal(locked, bought.Purchase!.PriceLocked);
        Assert.Equal(locked, world.Entitlements.StatusOf(Me).PriceLocked);
    }

    /// <summary>中斷之後重新訂閱是新的一筆，在 90 天之外就不再鎖價——這就是「只要不中斷」。</summary>
    [Fact]
    public async Task ABreakEndsThePriceLock()
    {
        var world = World.Create(nameof(ABreakEndsThePriceLock), launchedAt: Start);
        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:1");
        world.Billing.MockExpire(Me);
        world.Clock.Advance(TimeSpan.FromDays(100));

        await world.Billing.RedeemAsync(Me, BillingCatalog.PlusMonthly, "fake:success:2");

        Assert.False(world.Entitlements.StatusOf(Me).PriceLocked);
    }

    // ── 測試資料 ──

    private sealed class World
    {
        public required AppDbContext Db { get; init; }
        public required ManualClock Clock { get; init; }
        public required BillingService Billing { get; init; }
        public required EntitlementService Entitlements { get; init; }
        public required SameDaySocialApp.Application.Services.NotificationService Notifications { get; init; }

        public static World Create(
            string databaseName, string provider = "Fake", BillingCatalog? catalog = null, DateTimeOffset? launchedAt = null,
            bool verifierFromSettings = false)
        {
            // 參數化測試裡 null 和空字串會組出同一個名字，加上 Guid 讓每一次都是全新的資料庫
            var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
            db.Users.AddRange(TestWorld.User(Me), TestWorld.User(Other));
            db.SaveChanges();

            var services = new ServiceCollection();
            services.AddSingleton(db);
            var provider_ = services.BuildServiceProvider();

            var clock = new ManualClock(Start);
            var storage = TestWorld.Storage();
            catalog ??= BillingCatalog.Default;
            var options = new PaidOptionsOptions { Enabled = true, Provider = provider, LaunchedAt = launchedAt };
            // 預設給假驗證者，方便測其他規則；verifierFromSettings 時跟 Program.cs 一樣依設定挑
            IPurchaseVerifier verifier = verifierFromSettings ? PurchaseVerifiers.For(options) : new FakePurchaseVerifier();
            var billing = new BillingService(provider_, storage, verifier, catalog, clock, Options.Create(options));

            return new World
            {
                Db = db,
                Clock = clock,
                Billing = billing,
                Entitlements = new EntitlementService(provider_, storage, billing, catalog, clock),
                Notifications = new SameDaySocialApp.Application.Services.NotificationService(storage, provider_),
            };
        }
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }
}
