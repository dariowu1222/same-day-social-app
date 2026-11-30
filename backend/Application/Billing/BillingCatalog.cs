namespace SameDaySocialApp.Application.Billing;

public enum ProductKind
{
    /// <summary>訂閱（同頻 Plus）。有期限，到期前可以續。</summary>
    Subscription,

    /// <summary>單次購買、永久擁有（外觀主題、匿名分身造型）。不是消耗品。</summary>
    OneTime,
}

public enum BillingPeriod
{
    None,
    Month,
    Year,
}

/// <summary>
/// 一個可以買的東西。Id 之後會跟 Google Play Console 上建的商品 id 一致。
///
/// 價格只用來顯示與記錄「當時用多少錢買的」（早期訂閱者鎖價要靠這筆紀錄）。
/// 真正收多少錢由 Google Play 決定，這裡寫的數字跟 Play 上的不一致時以 Play 為準。
/// </summary>
public sealed record BillingProduct(
    string Id,
    ProductKind Kind,
    string Name,
    int PriceTwd,
    BillingPeriod Period,
    int TrialDays,
    IReadOnlyList<string> Grants);

/// <summary>
/// 付費功能的代號。每個檢查點只問「有沒有這個代號」，不問「是不是 Plus」——
/// 之後要把某個功能移進或移出 Plus，只改目錄，不改各處的判斷。
/// </summary>
public static class Features
{
    /// <summary>長期回顧與回顧冊</summary>
    public const string LongReview = "plus.review";

    /// <summary>AI 月回顧（本人自選開啟、只給本人看）。「AI 理解今天這段話」本身是免費的，不在這裡。</summary>
    public const string AiMonthlyReview = "plus.ai_monthly_review";

    /// <summary>樹洞進階寫作引導</summary>
    public const string WritingGuide = "plus.writing_guide";

    /// <summary>你們今天的共同點</summary>
    public const string TodayCommon = "plus.today_common";

    public static readonly IReadOnlyList<string> Plus = [LongReview, AiMonthlyReview, WritingGuide, TodayCommon];
}

/// <summary>
/// 商品目錄。寫在程式裡而不是設定或資料庫：商品與它開通什麼是產品決定，
/// 改了要經過審查與測試，不該是後台隨手改的一個值。
///
/// 2026-11-29 PM 定案：同頻 Plus 月 NT$150、年 NT$1,190、第一次訂閱 7 天試用、不做週訂閱。
/// 單次購買（外觀主題、樹洞分身造型）的商品由 AppearanceCatalog 產生併進來。
/// </summary>
public sealed class BillingCatalog
{
    public const string PlusMonthly = "plus_monthly";
    public const string PlusYearly = "plus_yearly";

    public static BillingCatalog Default { get; } = new(
    [
        new(PlusMonthly, ProductKind.Subscription, "同頻 Plus 月方案", 150, BillingPeriod.Month, 7, Features.Plus),
        new(PlusYearly, ProductKind.Subscription, "同頻 Plus 年方案", 1190, BillingPeriod.Year, 7, Features.Plus),
        // 外觀主題（每款 NT$60）與樹洞分身造型（每批 NT$90），見 AppearanceCatalog
        .. AppearanceCatalog.Products(),
    ]);

    private readonly Dictionary<string, BillingProduct> byId;

    public BillingCatalog(IEnumerable<BillingProduct> products)
    {
        Products = products.ToList();
        byId = Products.ToDictionary(x => x.Id, StringComparer.Ordinal);
    }

    public IReadOnlyList<BillingProduct> Products { get; }

    public BillingProduct? Find(string? productId)
        => productId != null && byId.TryGetValue(productId, out var product) ? product : null;

    /// <summary>期限從哪一刻算起、多長。用日曆月／年，跟 Google Play 的計費週期一致。</summary>
    public static DateTimeOffset EndOf(BillingProduct product, DateTimeOffset start, bool trial)
    {
        if (trial) return start.AddDays(product.TrialDays);
        return product.Period switch
        {
            BillingPeriod.Month => start.AddMonths(1),
            BillingPeriod.Year => start.AddYears(1),
            _ => throw new InvalidOperationException($"{product.Id} 沒有計費週期"),
        };
    }
}
