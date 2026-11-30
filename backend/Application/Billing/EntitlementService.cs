using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Billing;

public enum PlusSource
{
    None,

    /// <summary>自己訂閱的</summary>
    Subscription,

    /// <summary>後台手動給的（users.membership_tier）</summary>
    Admin,
}

/// <summary>一個人現在能用什麼。各檢查點問 Has()；前端只拿來決定畫面。</summary>
public sealed record Entitlements(
    bool PlusActive,
    PlusSource Source,
    DateTimeOffset? PlusUntil,
    bool IsTrial,
    bool AutoRenew,
    IReadOnlyList<string> OwnedProducts,
    IReadOnlyList<string> Features)
{
    public static Entitlements Free { get; } = new(false, PlusSource.None, null, false, false, [], []);

    public bool Has(string feature) => Features.Contains(feature, StringComparer.Ordinal);
}

/// <summary>規格 4.1 的四項 Plus 權限，前端照這個決定要不要顯示霧面。</summary>
public sealed record PlusFeatureFlags(bool ReviewLong, bool AiMonthReview, bool WritingPrompts, bool SharedPoints);

/// <summary>
/// 規格 4.1 的 GET /api/plus/status。
/// Status：none（從沒訂過）／trial／active／canceled（取消續訂、還沒到期）／grace（續訂失敗、寬限期裡）／expired（訂過、現在沒有）
/// PriceLocked：目前這筆訂閱有沒有鎖價（管理頁 S8 用）
/// PriceLockEligible：現在開始訂閱會不會鎖價（方案頁 S1 用）——兩者是不同的問題，所以分兩欄
/// </summary>
public sealed record PlusStatus(
    string Status,
    string? PlanId,
    bool TrialEligible,
    DateTimeOffset? TrialEndsAt,
    DateTimeOffset? ChargeStartsAt,
    DateTimeOffset? CurrentPeriodEnd,
    DateTimeOffset? GraceEndsAt,
    bool AutoRenew,
    bool PriceLocked,
    bool PriceLockEligible,
    bool IsTest,
    PlusFeatureFlags Entitlements);

/// <summary>
/// 權益判斷。所有付費功能的檢查點都問這裡，不各自去看購買紀錄或會員欄位。
///
/// Plus 從兩個地方來：
///  1. 自己的訂閱：已開通、取消續訂但本期未結束、或在續訂失敗的寬限期裡
///  2. 後台手動給的：users.membership_tier 是 PREMIUM 或 VIP。
///     membership_expires_at 已經過了就當 FREE——這欄以前沒有任何地方檢查。
///     沒寫期限（null）視為後台明確給的長期權益。
///
/// 「現在」一律是伺服器時間。前端的時鐘可以被改，到期判斷不能信它。
/// </summary>
public sealed class EntitlementService
{
    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly BillingService billing;
    private readonly BillingCatalog catalog;
    private readonly TimeProvider time;

    public EntitlementService(
        IServiceProvider services, JsonStorageService storage, BillingService billing, BillingCatalog catalog, TimeProvider time)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.billing = billing;
        this.catalog = catalog;
        this.time = time;
    }

    public Entitlements For(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return Entitlements.Free;

        var now = time.GetUtcNow();
        var purchases = billing.PurchasesOf(userId);
        var subscription = BillingService.CurrentSubscription(purchases, now);

        var (adminTier, adminUntil) = AdminGrantOf(userId);
        var adminActive = adminTier is MembershipTier.PREMIUM or MembershipTier.VIP
                          && (adminUntil == null || adminUntil > now);

        var owned = purchases
            .Where(x => x.Kind == PurchaseKinds.OneTime && x.Status == PurchaseStatuses.Active)
            .Select(x => x.ProductId)
            .Distinct()
            .ToList();

        var features = new HashSet<string>(StringComparer.Ordinal);
        if (subscription != null || adminActive)
        {
            features.UnionWith(Features.Plus);
        }
        foreach (var productId in owned)
        {
            if (catalog.Find(productId) is { } product) features.UnionWith(product.Grants);
        }
        var list = features.Order().ToList();

        if (subscription != null)
        {
            return new Entitlements(true, PlusSource.Subscription, subscription.GraceUntil ?? subscription.ExpiresAt,
                subscription.IsTrial, subscription.AutoRenew, owned, list);
        }
        if (adminActive)
        {
            return new Entitlements(true, PlusSource.Admin, adminUntil, false, false, owned, list);
        }
        return new Entitlements(false, PlusSource.None, null, false, false, owned, list);
    }

    public bool Has(string? userId, string feature) => For(userId).Has(feature);

    /// <summary>
    /// 這段期間內有沒有任何一天是 Plus（含試用、取消續訂後還沒到期、續訂失敗的寬限期）。
    /// 回顧冊用：PM 定案「期間內任何一天是 Plus 就算，不依賴當時有沒有打開過」。
    /// 退款的不算（等於沒付過）；付款處理中、從沒開通的也不算。
    /// </summary>
    public bool HadPlusDuring(string userId, DateTimeOffset from, DateTimeOffset toExclusive)
        => billing.PurchasesOf(userId).Any(x =>
            x.Kind == PurchaseKinds.Subscription
            && x.Status != PurchaseStatuses.Pending
            && x.Status != PurchaseStatuses.Refunded
            && x.StartsAt < toExclusive
            && (x.GraceUntil ?? x.ExpiresAt) > from);

    public PlusStatus StatusOf(string userId)
    {
        var now = time.GetUtcNow();
        var purchases = billing.PurchasesOf(userId);
        var subscription = BillingService.CurrentSubscription(purchases, now);
        var entitlements = For(userId);
        var flags = new PlusFeatureFlags(
            entitlements.Has(Features.LongReview),
            entitlements.Has(Features.AiMonthlyReview),
            entitlements.Has(Features.WritingGuide),
            entitlements.Has(Features.TodayCommon));
        var trialEligible = BillingService.IsTrialEligible(purchases);
        var lockEligible = billing.IsInPriceLockWindow(now);
        var isTest = billing.UsesFakePayments;

        if (subscription != null)
        {
            var status = subscription.Status switch
            {
                PurchaseStatuses.Grace => "grace",
                PurchaseStatuses.Cancelled => "canceled",
                _ when subscription.IsTrial => "trial",
                _ => "active",
            };
            return new PlusStatus(
                status,
                subscription.ProductId,
                trialEligible,
                TrialEndsAt: subscription.IsTrial ? subscription.ExpiresAt : null,
                // 試用中而且會續訂：試用結束那天開始收費。已取消的不會再收費。
                ChargeStartsAt: subscription.IsTrial && subscription.AutoRenew ? subscription.ExpiresAt : null,
                CurrentPeriodEnd: subscription.ExpiresAt,
                GraceEndsAt: subscription.Status == PurchaseStatuses.Grace ? subscription.GraceUntil : null,
                subscription.AutoRenew,
                subscription.PriceLocked,
                lockEligible,
                isTest,
                flags);
        }

        // 後台給的 Plus：沒有方案、沒有續訂，畫面當作有效的 Plus 顯示到期日
        if (entitlements.Source == PlusSource.Admin)
        {
            return new PlusStatus("active", null, trialEligible, null, null, entitlements.PlusUntil, null,
                false, false, lockEligible, isTest, flags);
        }

        var everSubscribed = purchases.Any(x =>
            x.Kind == PurchaseKinds.Subscription && x.Status != PurchaseStatuses.Pending);
        return new PlusStatus(everSubscribed ? "expired" : "none", null, trialEligible, null, null, null, null,
            false, false, lockEligible, isTest, flags);
    }

    private (MembershipTier Tier, DateTimeOffset? Until) AdminGrantOf(string userId)
    {
        if (db != null)
        {
            var row = db.Users.AsNoTracking()
                .Where(x => x.Id == userId)
                .Select(x => new { x.MembershipTier, x.MembershipExpiresAt })
                .FirstOrDefault();
            if (row == null) return (MembershipTier.FREE, null);
            return (Enum.TryParse<MembershipTier>(row.MembershipTier, ignoreCase: true, out var tier)
                ? tier : MembershipTier.FREE, row.MembershipExpiresAt);
        }

        var user = storage.ReadCollection<User>("users").FirstOrDefault(x => x.Id == userId);
        return user == null ? (MembershipTier.FREE, null) : (user.MembershipTier, user.MembershipExpiresAt);
    }
}
