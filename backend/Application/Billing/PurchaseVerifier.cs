namespace SameDaySocialApp.Application.Billing;

public enum VerificationOutcome
{
    /// <summary>付款成功，可以開通。</summary>
    Verified,

    /// <summary>付款失敗或憑證無效。</summary>
    Failed,

    /// <summary>使用者在付款畫面按了取消。</summary>
    Cancelled,

    /// <summary>付款還在處理中（例如選了超商付款）。先記下來，不開通。</summary>
    Pending,
}

public sealed record PurchaseVerification(VerificationOutcome Outcome, string? OrderId = null);

/// <summary>
/// 「這張購買憑證是真的嗎」。
///
/// Google Play 的流程是：App 在 Google 的付款畫面買完，拿到一張購買憑證（purchase token），
/// 送到我們後端；後端拿這張憑證去問 Google 是不是真的付了錢，是才開通。
/// 所以這個介面是「驗證」，不是「扣款」——我們從頭到尾不碰卡號，也不決定收多少錢。
///
/// 前端說「我付了」不算數。開通權益只有一條路：這裡回 Verified。
/// 現在接的是 FakePurchaseVerifier；接 Google Play 時新增一個實作，其他程式不用動。
/// </summary>
public interface IPurchaseVerifier
{
    Task<PurchaseVerification> VerifyAsync(string productId, string purchaseToken, CancellationToken cancellationToken);
}

/// <summary>
/// 假金流：不經過 Google，看憑證長什麼樣子決定結果。給開發與測試用。
///
/// 憑證格式：fake:{結果}:{任意字串}
///   fake:success:abc   → 成功
///   fake:fail:abc      → 付款失敗
///   fake:cancel:abc    → 使用者取消
///   fake:pending:abc   → 處理中
/// 其他任何字串都當成無效憑證（Failed），包括看起來像 Google 的真憑證。
///
/// 只有 PaidOptions:Provider = Fake 時才會被註冊，而那時候 PaidOptionsSafety
/// 保證資料庫是本機的——假的「已付款」不會進到正式資料庫。
/// </summary>
public sealed class FakePurchaseVerifier : IPurchaseVerifier
{
    public const string Prefix = "fake:";

    public Task<PurchaseVerification> VerifyAsync(string productId, string purchaseToken, CancellationToken cancellationToken)
    {
        var parts = (purchaseToken ?? "").Split(':', 3);
        if (parts.Length != 3 || parts[0] != "fake" || string.IsNullOrWhiteSpace(parts[2]))
        {
            return Task.FromResult(new PurchaseVerification(VerificationOutcome.Failed));
        }

        var outcome = parts[1] switch
        {
            "success" => VerificationOutcome.Verified,
            "cancel" => VerificationOutcome.Cancelled,
            "pending" => VerificationOutcome.Pending,
            _ => VerificationOutcome.Failed,
        };

        var orderId = outcome == VerificationOutcome.Verified ? $"FAKE.{parts[2]}" : null;
        return Task.FromResult(new PurchaseVerification(outcome, orderId));
    }
}

/// <summary>
/// 正式金流還沒接好之前，非假金流設定下用的驗證者：一律拒絕。
///
/// 為什麼要有它（2026-11-29 PM 定案，合併回 main 前的必修項）：以前不管設定是什麼都註冊
/// FakePurchaseVerifier。只要有人把 PaidOptions:Provider 改成 GooglePlay、而真的驗證者還沒寫，
/// 任何人送一張 "fake:success:…" 就能在正式環境開通 Plus。現在只有假金流設定才拿得到假驗證者，
/// 其他設定在真的驗證者接上之前，所有購買都驗不過——寧可賣不出去，也不能白送。
/// </summary>
public sealed class RejectingPurchaseVerifier : IPurchaseVerifier
{
    public Task<PurchaseVerification> VerifyAsync(string productId, string purchaseToken, CancellationToken cancellationToken)
        => Task.FromResult(new PurchaseVerification(VerificationOutcome.Failed));
}

public static class PurchaseVerifiers
{
    /// <summary>依設定挑驗證者。假金流才給假的；其他一律拒絕，直到真的 Google Play 驗證者接上。</summary>
    public static IPurchaseVerifier For(PaidOptionsOptions options)
        => options.UsesFakePayments ? new FakePurchaseVerifier() : new RejectingPurchaseVerifier();
}
