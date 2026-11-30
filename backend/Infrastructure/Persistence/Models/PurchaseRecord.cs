namespace SameDaySocialApp.Infrastructure.Persistence.Models;

/// <summary>
/// 一筆購買。訂閱與單次購買都記在這裡。
///
/// 為什麼不能只靠 users.membership_tier：同一張憑證不能開通兩次、Google 退款時要能找到
/// 是哪一筆、早期訂閱者鎖價要知道當時的價格、對帳要有訂單編號——這些都需要一筆一筆的紀錄。
/// </summary>
public sealed class PurchaseRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string ProductId { get; set; } = "";

    /// <summary>購買憑證。全表唯一：同一張憑證只能開通一次。</summary>
    public string PurchaseToken { get; set; } = "";

    /// <summary>Google 的訂單編號，對帳用。處理中的購買還沒有。</summary>
    public string? OrderId { get; set; }

    /// <summary>SUBSCRIPTION 或 ONE_TIME，見 PurchaseKinds。</summary>
    public string Kind { get; set; } = "";

    /// <summary>PENDING／ACTIVE／CANCELLED／GRACE／REFUNDED，見 PurchaseStatuses。到期不是一個狀態，是 ExpiresAt 跟現在比。</summary>
    public string Status { get; set; } = "";

    /// <summary>買的時候的價格（新台幣）。之後調價，早期訂閱者照這個數字。</summary>
    public int PriceTwd { get; set; }

    public bool IsTrial { get; set; }

    /// <summary>訂閱會不會自動續。使用者取消後是 false，但權益照樣到 ExpiresAt。</summary>
    public bool AutoRenew { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    /// <summary>訂閱的到期時間。單次購買是 null（永久擁有）。</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>
    /// 鎖價：開賣後 90 天內開始的這筆訂閱，只要不中斷，續訂維持 PriceTwd。
    /// 續訂沿用同一筆紀錄，所以中斷（到期）之後重新訂閱是新的一筆、重新判斷。
    /// </summary>
    public bool PriceLocked { get; set; }

    /// <summary>續訂扣款失敗後的寬限期結束時間。寬限期內 Plus 照常可用。</summary>
    public DateTimeOffset? GraceUntil { get; set; }

    /// <summary>試用即將結束的站內通知送出的時間。送過就不再送。</summary>
    public DateTimeOffset? TrialReminderSentAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class PurchaseKinds
{
    public const string Subscription = "SUBSCRIPTION";
    public const string OneTime = "ONE_TIME";
}

public static class PurchaseStatuses
{
    /// <summary>付款處理中，還沒開通。</summary>
    public const string Pending = "PENDING";

    /// <summary>有效。訂閱會自動續。</summary>
    public const string Active = "ACTIVE";

    /// <summary>訂閱已取消續訂，權益照樣到 ExpiresAt。</summary>
    public const string Cancelled = "CANCELLED";

    /// <summary>續訂扣款失敗，在寬限期裡（GraceUntil 之前照常可用）。</summary>
    public const string Grace = "GRACE";

    /// <summary>Google 退款了，權益立刻收回。</summary>
    public const string Refunded = "REFUNDED";
}
