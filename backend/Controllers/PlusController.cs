using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 同頻 Plus 的訂閱 API（UI 規格 4.1）。PaidOptions:Enabled 關閉時這個 controller
/// 根本不會被註冊（見 PaidOptionsControllerFeatureProvider），路由不存在，跟 main 一模一樣。
///
/// 跟規格不同的一處：購買送的是「購買憑證」不是 mockOutcome。
/// 測試版前端用假憑證（fake:success:… / fake:fail:… / fake:cancel:…），
/// 走的路徑跟之後接 Google Play 完全一樣——換真金流時後端與這支 API 都不用改。
/// 「連線逾時」是前端的 15 秒計時，不經過後端。
/// </summary>
[ApiController]
[Route("api/plus")]
[Authorize]
[PaidOptionsOnly]
public sealed class PlusController(
    BillingCatalog catalog, BillingService billing, EntitlementService entitlements) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    /// <summary>訂閱方案（只列訂閱；單次購買在外觀商店）。</summary>
    [HttpGet("plans")]
    public ActionResult<ApiResponse<List<PlanDto>>> Plans()
        => ApiResponse<List<PlanDto>>.Ok(catalog.Products
            .Where(x => x.Kind == ProductKind.Subscription)
            .Select(PlanDto.From)
            .ToList());

    [HttpGet("status")]
    public ActionResult<ApiResponse<PlusStatus>> Status()
        => ApiResponse<PlusStatus>.Ok(entitlements.StatusOf(CallerId));

    /// <summary>
    /// 兌換購買憑證。成功回最新狀態；付款處理中回 202（還沒開通）。
    /// </summary>
    [EnableRateLimiting("write")]
    [HttpPost("purchase")]
    public async Task<ActionResult<ApiResponse<PlusStatus>>> Purchase(
        [FromBody] PlusPurchaseRequest request, CancellationToken cancellationToken)
    {
        // 只收訂閱方案：外觀類的單次購買要走 /api/store/purchase
        if (catalog.Find(request.PlanId) is not { Kind: ProductKind.Subscription })
        {
            return Failure(RedeemError.ProductNotFound);
        }

        var result = await billing.RedeemAsync(CallerId, request.PlanId, request.PurchaseToken, cancellationToken);
        if (!result.Ok) return Failure(result.Error);

        var status = entitlements.StatusOf(CallerId);
        return result.Pending ? Accepted(ApiResponse<PlusStatus>.Ok(status)) : ApiResponse<PlusStatus>.Ok(status);
    }

    /// <summary>
    /// 恢復購買（規格 S12）。App 從 Google 拿回這個帳號的購買憑證送來；
    /// Found 為 true 代表至少恢復了一筆，前端據此顯示「已恢復同頻 Plus」或「沒有找到可恢復的購買」。
    /// </summary>
    [EnableRateLimiting("write")]
    [HttpPost("restore")]
    public async Task<ActionResult<ApiResponse<PlusRestoreResult>>> Restore(
        [FromBody] PlusRestoreRequest? request, CancellationToken cancellationToken)
    {
        var results = await billing.RestoreAsync(
            CallerId,
            (request?.Purchases ?? []).Select(x => (x.PlanId ?? "", x.PurchaseToken ?? "")),
            cancellationToken);
        return ApiResponse<PlusRestoreResult>.Ok(new PlusRestoreResult(
            results.Any(x => x.Ok && !x.Pending), entitlements.StatusOf(CallerId)));
    }

    private ActionResult Failure(RedeemError error)
    {
        var body = ApiResponse<PlusStatus>.Fail(PlusErrors.CodeOf(error), PlusErrors.MessageOf(error));
        return error switch
        {
            RedeemError.ProductNotFound => NotFound(body),
            RedeemError.TokenUsedByAnotherAccount or RedeemError.AlreadySubscribed or RedeemError.AlreadyOwned => Conflict(body),
            _ => BadRequest(body),
        };
    }
}

/// <summary>錯誤代碼與畫面上的字。外觀商店的單次購買共用這一份。</summary>
public static class PlusErrors
{
    public static string CodeOf(RedeemError error) => error switch
    {
        RedeemError.ProductNotFound => "PRODUCT_NOT_FOUND",
        RedeemError.MissingToken => "PURCHASE_TOKEN_REQUIRED",
        RedeemError.PaymentFailed => "PAYMENT_FAILED",
        RedeemError.PaymentCancelled => "PAYMENT_CANCELLED",
        RedeemError.TokenUsedByAnotherAccount => "PURCHASE_TOKEN_USED",
        RedeemError.AlreadySubscribed => "ALREADY_SUBSCRIBED",
        RedeemError.AlreadyOwned => "ALREADY_OWNED",
        _ => "UNKNOWN",
    };

    // 畫面上的字照規矩不放句號
    public static string MessageOf(RedeemError error) => error switch
    {
        RedeemError.ProductNotFound => "找不到這個方案",
        RedeemError.MissingToken => "缺少購買憑證",
        RedeemError.PaymentFailed => "付款被拒",
        RedeemError.PaymentCancelled => "你取消了付款",
        RedeemError.TokenUsedByAnotherAccount => "這筆購買已經用在另一個帳號上",
        RedeemError.AlreadySubscribed => "你已經是同頻 Plus",
        RedeemError.AlreadyOwned => "你已經擁有這個項目",
        _ => "沒有成功，請稍後再試",
    };
}

public sealed record PlusPurchaseRequest(string? PlanId, string? PurchaseToken);

public sealed record PlusRestoreRequest(List<PlusPurchaseRequest>? Purchases);

public sealed record PlusRestoreResult(bool Found, PlusStatus Status);

/// <summary>規格 4.1 的方案格式：period 是 month／year，price 是新台幣整數。</summary>
public sealed record PlanDto(string Id, string Period, int Price, string Currency, int TrialDays)
{
    public static PlanDto From(BillingProduct product) => new(
        product.Id,
        product.Period == BillingPeriod.Year ? "year" : "month",
        product.PriceTwd,
        "TWD",
        product.TrialDays);
}

/// <summary>
/// 測試按鈕（規格 S8）：模擬取消、續訂失敗、扣款成功、到期。
/// 只有假金流才註冊（[FakePaymentsOnly]）；真金流時這幾條路由不存在。
/// 服務層的 MockChange 在非假金流下也什麼都不做，是第二道防線。
/// </summary>
[ApiController]
[Route("api/plus/mock")]
[Authorize]
[PaidOptionsOnly]
[FakePaymentsOnly]
public sealed class PlusMockController(BillingService billing, EntitlementService entitlements) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    [EnableRateLimiting("write")]
    [HttpPost("cancel")]
    public ActionResult<ApiResponse<PlusStatus>> Cancel() => Mocked(() => billing.CancelSubscription(CallerId));

    /// <summary>模擬續訂扣款失敗：進入寬限期。</summary>
    [EnableRateLimiting("write")]
    [HttpPost("renew-fail")]
    public ActionResult<ApiResponse<PlusStatus>> RenewFail() => Mocked(() => billing.MockRenewalFailure(CallerId));

    /// <summary>模擬扣款成功：試用轉付費、進下一期，或寬限期裡「更新付款成功」。</summary>
    [EnableRateLimiting("write")]
    [HttpPost("renew")]
    public ActionResult<ApiResponse<PlusStatus>> Renew() => Mocked(() => billing.MockRenewal(CallerId));

    [EnableRateLimiting("write")]
    [HttpPost("expire")]
    public ActionResult<ApiResponse<PlusStatus>> Expire() => Mocked(() => billing.MockExpire(CallerId));

    /// <summary>先確認是假金流才動手（傳的是要做的事，不是做完的結果）。</summary>
    private ActionResult<ApiResponse<PlusStatus>> Mocked(Func<object?> change)
    {
        if (!billing.UsesFakePayments)
        {
            return NotFound(ApiResponse<PlusStatus>.Fail("NOT_FOUND", "找不到"));
        }
        if (change() == null)
        {
            return Conflict(ApiResponse<PlusStatus>.Fail("NO_MATCHING_SUBSCRIPTION", "目前的訂閱狀態沒辦法做這個操作"));
        }
        return ApiResponse<PlusStatus>.Ok(entitlements.StatusOf(CallerId));
    }
}
