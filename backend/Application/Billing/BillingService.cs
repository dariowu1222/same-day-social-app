using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Billing;

public enum RedeemError
{
    None,
    ProductNotFound,
    MissingToken,
    PaymentFailed,
    PaymentCancelled,

    /// <summary>這張憑證已經開通在別人的帳號上（或拿去換另一個商品）。</summary>
    TokenUsedByAnotherAccount,

    /// <summary>已經有有效的 Plus。換方案（月 ↔ 年）要等接 Google Play 時走它的換方案流程。</summary>
    AlreadySubscribed,

    /// <summary>單次購買的東西已經擁有了。</summary>
    AlreadyOwned,
}

/// <summary>
/// 兌換結果。Pending 為 true 時有紀錄、但還沒開通；Restored 為 true 代表這張憑證本來就是你的，
/// 這次只是再確認一次（例如換手機後「恢復購買」）。
/// </summary>
public sealed record RedeemResult(RedeemError Error, PurchaseRecord? Purchase = null, bool Pending = false, bool Restored = false)
{
    public bool Ok => Error == RedeemError.None;
}

/// <summary>
/// 購買：兌換憑證、恢復購買、試用提醒，以及假金流的模擬操作。
///
/// 順序永遠是「先確認這張憑證能不能用在這個人身上，再去問驗證者」：
/// 已經在別人帳號上的憑證不再去驗，也不會被重新指派。
///
/// 時間一律用伺服器的（TimeProvider），不收前端給的任何時間。
/// 取消、到期、續訂失敗都不刪任何資料——購買紀錄與回顧成品都留著，重新訂閱就回來。
/// </summary>
public sealed class BillingService
{
    private const string Collection = "purchases";

    /// <summary>
    /// 續訂失敗後還能照常使用多久。Google Play 的寬限期由 Play Console 設定，
    /// 接真金流時以 Google 通知的日期為準；這裡只給假金流用。
    /// </summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromDays(7);

    /// <summary>
    /// 試用結束前多久提醒。PM 定案前 2 天：排程可能漏跑一天，提早一點留緩衝。
    /// </summary>
    public static readonly TimeSpan TrialReminderLead = TimeSpan.FromDays(2);

    /// <summary>開賣後幾天內開始訂閱的人鎖價。</summary>
    public const int PriceLockWindowDays = 90;

    public const string TrialEndingNotificationType = "BILLING_TRIAL_ENDING";

    private static readonly TimeSpan Taiwan = TimeSpan.FromHours(8);

    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly IPurchaseVerifier verifier;
    private readonly BillingCatalog catalog;
    private readonly TimeProvider time;
    private readonly PaidOptionsOptions options;

    public BillingService(
        IServiceProvider services,
        JsonStorageService storage,
        IPurchaseVerifier verifier,
        BillingCatalog catalog,
        TimeProvider time,
        IOptions<PaidOptionsOptions> options)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.verifier = verifier;
        this.catalog = catalog;
        this.time = time;
        this.options = options.Value;
    }

    public bool UsesFakePayments => options.UsesFakePayments;

    // ── 兌換與恢復 ──

    public async Task<RedeemResult> RedeemAsync(
        string userId, string? productId, string? purchaseToken, CancellationToken cancellationToken = default)
    {
        var product = catalog.Find(productId);
        if (product == null) return new RedeemResult(RedeemError.ProductNotFound);

        var token = purchaseToken?.Trim();
        if (string.IsNullOrEmpty(token)) return new RedeemResult(RedeemError.MissingToken);

        // 同一張憑證：是你的就當作恢復，是別人的就拒絕。不論哪種都不再去驗一次。
        var existing = FindByToken(token);
        if (existing != null)
        {
            if (existing.UserId != userId || existing.ProductId != product.Id)
            {
                return new RedeemResult(RedeemError.TokenUsedByAnotherAccount);
            }
            return new RedeemResult(RedeemError.None, existing,
                Pending: existing.Status == PurchaseStatuses.Pending, Restored: true);
        }

        var now = time.GetUtcNow();
        var mine = PurchasesOf(userId);

        if (product.Kind == ProductKind.Subscription && mine.Any(x => IsLiveSubscription(x, now)))
        {
            return new RedeemResult(RedeemError.AlreadySubscribed);
        }
        if (product.Kind == ProductKind.OneTime && mine.Any(x =>
                x.ProductId == product.Id && x.Status == PurchaseStatuses.Active))
        {
            return new RedeemResult(RedeemError.AlreadyOwned);
        }

        var verification = await verifier.VerifyAsync(product.Id, token, cancellationToken);
        switch (verification.Outcome)
        {
            case VerificationOutcome.Failed:
                return new RedeemResult(RedeemError.PaymentFailed);
            case VerificationOutcome.Cancelled:
                return new RedeemResult(RedeemError.PaymentCancelled);
        }

        var pending = verification.Outcome == VerificationOutcome.Pending;
        var subscription = product.Kind == ProductKind.Subscription;
        var trial = subscription && product.TrialDays > 0 && IsTrialEligible(mine);

        var record = new PurchaseRecord
        {
            Id = $"purchase_{Guid.NewGuid():N}",
            UserId = userId,
            ProductId = product.Id,
            PurchaseToken = token,
            OrderId = verification.OrderId,
            Kind = subscription ? PurchaseKinds.Subscription : PurchaseKinds.OneTime,
            Status = pending ? PurchaseStatuses.Pending : PurchaseStatuses.Active,
            PriceTwd = product.PriceTwd,
            IsTrial = trial,
            AutoRenew = subscription,
            PriceLocked = subscription && IsInPriceLockWindow(now),
            StartsAt = now,
            ExpiresAt = subscription ? BillingCatalog.EndOf(product, now, trial) : null,
            CreatedAt = now,
            UpdatedAt = now,
        };

        if (!TryInsert(record))
        {
            // 兩個請求同時拿同一張憑證進來：資料庫的唯一索引擋下了後到的那一個
            return new RedeemResult(RedeemError.TokenUsedByAnotherAccount);
        }

        return new RedeemResult(RedeemError.None, record, Pending: pending);
    }

    /// <summary>
    /// 恢復購買：換手機或重裝之後，App 會從 Google 拿回這個帳號買過的憑證，一張一張送來。
    /// 每一張都走 RedeemAsync，所以本來就是你的會被認回來，別人的不會變成你的。
    /// </summary>
    public async Task<List<RedeemResult>> RestoreAsync(
        string userId, IEnumerable<(string ProductId, string Token)> purchases, CancellationToken cancellationToken = default)
    {
        var results = new List<RedeemResult>();
        foreach (var (productId, token) in purchases.Take(50))
        {
            results.Add(await RedeemAsync(userId, productId, token, cancellationToken));
        }
        return results;
    }

    /// <summary>Google 退款時呼叫（之後由 Google 的即時通知觸發）。權益立刻收回。找不到這張憑證回 false。</summary>
    public bool MarkRefunded(string purchaseToken)
    {
        var record = FindByToken(purchaseToken);
        if (record == null) return false;

        var now = time.GetUtcNow();
        Update(record.Id, x =>
        {
            x.Status = PurchaseStatuses.Refunded;
            x.AutoRenew = false;
            x.UpdatedAt = now;
        });
        return true;
    }

    // ── 假金流的模擬操作（規格 S8 的測試按鈕）──
    //
    // 接 Google Play 之後，取消、續訂、續訂失敗、到期都是 Google 那邊發生、用即時通知告訴我們，
    // 不是 App 呼叫我們。所以這幾支只有假金流有，真金流一律回 null（端點回 404）。

    /// <summary>取消續訂：權益照樣用到本期結束，只是不再自動續。</summary>
    public PurchaseRecord? CancelSubscription(string userId)
        => MockChange(userId, x => x.AutoRenew, (x, now) =>
        {
            x.AutoRenew = false;
            x.Status = PurchaseStatuses.Cancelled;
        });

    /// <summary>
    /// 模擬「本期結束、扣款成功」，也當作寬限期裡的「更新付款方式成功」。
    /// 試用結束後轉成付費期也是這一支。下一期從本期結束（或現在，取較晚的）開始算。
    /// </summary>
    public PurchaseRecord? MockRenewal(string userId)
        => MockChange(userId, x => x.AutoRenew, (x, now) =>
        {
            var product = catalog.Find(x.ProductId)
                          ?? throw new InvalidOperationException($"目錄裡沒有 {x.ProductId}");
            var from = x.Status == PurchaseStatuses.Grace || x.ExpiresAt is not { } end || end < now ? now : end;
            x.IsTrial = false;
            x.Status = PurchaseStatuses.Active;
            x.GraceUntil = null;
            x.ExpiresAt = BillingCatalog.EndOf(product, from, trial: false);
        });

    /// <summary>
    /// 模擬「續訂扣款失敗」：本期在現在結束，進入寬限期。寬限期間 Plus 照常可用，
    /// 期間內更新付款（MockRenewal）就不中斷，過了就回到免費版。
    /// </summary>
    public PurchaseRecord? MockRenewalFailure(string userId)
        => MockChange(userId, x => x.AutoRenew && x.Status != PurchaseStatuses.Grace, (x, now) =>
        {
            x.Status = PurchaseStatuses.Grace;
            x.ExpiresAt = now;
            x.GraceUntil = now + GracePeriod;
        });

    /// <summary>模擬「到期」：現在就結束，不再續訂。購買紀錄留著。</summary>
    public PurchaseRecord? MockExpire(string userId)
        => MockChange(userId, _ => true, (x, now) =>
        {
            x.AutoRenew = false;
            x.ExpiresAt = now;
            x.GraceUntil = null;
            if (x.Status == PurchaseStatuses.Grace) x.Status = PurchaseStatuses.Cancelled;
        });

    private PurchaseRecord? MockChange(
        string userId, Func<PurchaseRecord, bool> applies, Action<PurchaseRecord, DateTimeOffset> change)
    {
        if (!options.UsesFakePayments) return null;

        var now = time.GetUtcNow();
        var live = CurrentSubscription(PurchasesOf(userId), now);
        if (live == null || !applies(live)) return null;

        return Update(live.Id, record =>
        {
            change(record, now);
            record.UpdatedAt = now;
        });
    }

    // ── 試用到期提醒 ──

    /// <summary>
    /// 試用結束前 2 天內、還會自動續訂的試用，送一則站內通知（規格 S10）。
    ///
    /// 走站內通知、不靠推播：推播在正式環境還沒接通，而且 PM 定案不發推播。
    /// 由排程呼叫，可以重複呼叫——每一筆只送一次（TrialReminderSentAt）。
    /// 已經取消續訂的不提醒：不會被扣款，就沒有「別被突然扣錢」要提醒的事。
    ///
    /// 回傳這次送了幾則。
    /// </summary>
    public int SendTrialReminders(NotificationService notifications)
    {
        var now = time.GetUtcNow();
        var until = now + TrialReminderLead;

        var due = AllPurchases()
            .Where(x => x.Kind == PurchaseKinds.Subscription
                        && x.IsTrial
                        && x.AutoRenew
                        && x.Status == PurchaseStatuses.Active
                        && x.TrialReminderSentAt == null
                        && x.ExpiresAt > now
                        && x.ExpiresAt <= until)
            .ToList();

        var sent = 0;
        foreach (var purchase in due)
        {
            // 先標記再通知：萬一通知寫入失敗，寧可少一則提醒，也不要排程每跑一次就再送一次
            Update(purchase.Id, x =>
            {
                x.TrialReminderSentAt = now;
                x.UpdatedAt = now;
            });

            var period = catalog.Find(purchase.ProductId)?.Period == BillingPeriod.Year ? "年" : "月";
            notifications.Add(
                purchase.UserId,
                TrialEndingNotificationType,
                "同頻 Plus 試用剩 2 天",
                $"{DateInTaiwan(purchase.ExpiresAt!.Value)}起每{period} NT${purchase.PriceTwd:N0}，不想續訂可以在 Google Play 取消",
                linkType: "billing");
            sent++;
        }
        return sent;
    }

    /// <summary>畫面與通知上的日期：台灣時間的「12月8日」。</summary>
    public static string DateInTaiwan(DateTimeOffset at)
    {
        var local = at.ToOffset(Taiwan);
        return $"{local.Month}月{local.Day}日";
    }

    // ── 查詢 ──

    public List<PurchaseRecord> PurchasesOf(string userId)
    {
        if (db != null)
        {
            return db.Purchases.AsNoTracking().Where(x => x.UserId == userId).ToList();
        }
        return storage.ReadCollection<PurchaseRecord>(Collection).Where(x => x.UserId == userId).ToList();
    }

    /// <summary>
    /// 還有效的訂閱：
    ///  ・已開通或已取消續訂，而且本期還沒結束
    ///  ・或是在寬限期裡（續訂扣款失敗，但還沒過寬限期）
    /// </summary>
    internal static bool IsLiveSubscription(PurchaseRecord record, DateTimeOffset now)
        => record.Kind == PurchaseKinds.Subscription
           && (((record.Status == PurchaseStatuses.Active || record.Status == PurchaseStatuses.Cancelled)
                && record.ExpiresAt > now)
               || (record.Status == PurchaseStatuses.Grace && record.GraceUntil > now));

    internal static PurchaseRecord? CurrentSubscription(IEnumerable<PurchaseRecord> purchases, DateTimeOffset now)
        => purchases
            .Where(x => IsLiveSubscription(x, now))
            .OrderByDescending(x => x.GraceUntil ?? x.ExpiresAt)
            .FirstOrDefault();

    /// <summary>每個帳號只能試用一次。處理中、沒完成的那幾筆不算「用過」。</summary>
    internal static bool IsTrialEligible(IEnumerable<PurchaseRecord> purchases)
        => !purchases.Any(x => x.Kind == PurchaseKinds.Subscription && x.Status != PurchaseStatuses.Pending);

    /// <summary>
    /// 現在開始訂閱的人能不能鎖價：Plus 正式開賣後 90 天內。開賣日還沒設定＝還沒開賣，不鎖價。
    /// 鎖價跟著那一筆訂閱走：續訂沿用同一筆，所以「不中斷」就一直維持；到期後重新訂閱是新的一筆，重新判斷。
    /// </summary>
    public bool IsInPriceLockWindow(DateTimeOffset now)
        => options.LaunchedAt is { } launched
           && now >= launched
           && now < launched.AddDays(PriceLockWindowDays);

    private List<PurchaseRecord> AllPurchases()
        => db != null
            ? db.Purchases.AsNoTracking().ToList()
            : storage.ReadCollection<PurchaseRecord>(Collection);

    private PurchaseRecord? FindByToken(string token)
    {
        if (db != null)
        {
            return db.Purchases.AsNoTracking().FirstOrDefault(x => x.PurchaseToken == token);
        }
        return storage.ReadCollection<PurchaseRecord>(Collection).FirstOrDefault(x => x.PurchaseToken == token);
    }

    private bool TryInsert(PurchaseRecord record)
    {
        if (db == null)
        {
            storage.InsertOne(Collection, record);
            return true;
        }

        db.Purchases.Add(record);
        try
        {
            db.SaveChanges();
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    private PurchaseRecord? Update(string id, Action<PurchaseRecord> change)
    {
        if (db == null)
        {
            return storage.UpdateOne(Collection, id, change);
        }

        var record = db.Purchases.FirstOrDefault(x => x.Id == id);
        if (record == null) return null;
        change(record);
        db.SaveChanges();
        return record;
    }
}
