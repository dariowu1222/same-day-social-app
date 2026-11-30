using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 外觀商店（UI 規格 4.5）。單次購買走跟訂閱同一套兌換：前端送 { itemId, purchaseToken }，
/// itemId 是商品代號（分身造型是整批的代號，例如 avatar_batch_1）。付費功能關閉時不註冊。
/// </summary>
[ApiController]
[Route("api/store")]
[Authorize]
[PaidOptionsOnly]
public sealed class StoreController(AppearanceService appearance, BillingService billing) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    /// <summary>type = theme／firefly／chat_bg／avatar_style；不帶就是全部。</summary>
    [HttpGet("items")]
    public ActionResult<ApiResponse<List<StoreItem>>> Items([FromQuery] string? type)
        => appearance.Items(CallerId, type) is { } items
            ? ApiResponse<List<StoreItem>>.Ok(items)
            : BadRequest(ApiResponse<List<StoreItem>>.Fail("UNKNOWN_TYPE", "沒有這個類別"));

    [EnableRateLimiting("write")]
    [HttpPost("purchase")]
    public async Task<ActionResult<ApiResponse<List<StoreItem>>>> Purchase(
        [FromBody] StorePurchaseRequest request, CancellationToken cancellationToken)
    {
        // 只收外觀類的商品：訂閱要走 /api/plus/purchase
        var product = BillingCatalog.Default.Find(request.ItemId);
        if (product is not { Kind: ProductKind.OneTime })
        {
            return NotFound(ApiResponse<List<StoreItem>>.Fail("PRODUCT_NOT_FOUND", "找不到這個項目"));
        }

        // 分身造型批次：轉免費前 14 天停售、轉免費後不能再買（PM 定案）
        if (!appearance.IsOnSale(request.ItemId))
        {
            return Conflict(ApiResponse<List<StoreItem>>.Fail("NOT_ON_SALE", "這一組已經停售，之後會轉成免費款"));
        }

        var result = await billing.RedeemAsync(CallerId, request.ItemId, request.PurchaseToken, cancellationToken);
        if (!result.Ok)
        {
            var body = ApiResponse<List<StoreItem>>.Fail(PlusErrors.CodeOf(result.Error), PlusErrors.MessageOf(result.Error));
            return result.Error switch
            {
                RedeemError.TokenUsedByAnotherAccount or RedeemError.AlreadyOwned => Conflict(body),
                _ => BadRequest(body),
            };
        }

        var items = appearance.Items(CallerId, null)!;
        return result.Pending ? Accepted(ApiResponse<List<StoreItem>>.Ok(items)) : ApiResponse<List<StoreItem>>.Ok(items);
    }

    [EnableRateLimiting("write")]
    [HttpPut("equip")]
    public ActionResult<ApiResponse<List<StoreItem>>> Equip([FromBody] EquipRequest request)
        => appearance.Equip(CallerId, request.Type, request.ItemId) switch
        {
            EquipError.None => ApiResponse<List<StoreItem>>.Ok(appearance.Items(CallerId, request.Type)!),
            EquipError.NotOwned => Conflict(ApiResponse<List<StoreItem>>.Fail("NOT_OWNED", "還沒有這一款")),
            _ => BadRequest(ApiResponse<List<StoreItem>>.Fail("UNKNOWN_ITEM", "沒有這一款")),
        };
}

public sealed record StorePurchaseRequest(string? ItemId, string? PurchaseToken);

public sealed record EquipRequest(string? Type, string? ItemId);
