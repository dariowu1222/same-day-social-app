using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 匯出我的原始資料（UI 規格 S24、4.2）。免費，但屬於這次付費分支的同一組功能，開關關閉時不註冊。
/// </summary>
[ApiController]
[Route("api/account/export")]
[Authorize]
[PaidOptionsOnly]
public sealed class DataExportController(DataExportService exports) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    [EnableRateLimiting("write")]
    [HttpPost]
    public ActionResult<ApiResponse<DataExportStatus>> Create()
    {
        var (error, status) = exports.Request(CallerId);
        return error == ExportRequestError.AlreadyToday
            ? StatusCode(StatusCodes.Status429TooManyRequests,
                ApiResponse<DataExportStatus>.Fail("EXPORT_ALREADY_TODAY", "今天已經匯出過了，明天可以再試"))
            : ApiResponse<DataExportStatus>.Ok(status!);
    }

    /// <summary>最近一份；沒有就是 data: null（不是錯誤）。</summary>
    [HttpGet("latest")]
    public ActionResult<ApiResponse<DataExportStatus?>> Latest()
        => ApiResponse<DataExportStatus?>.Ok(exports.Latest(CallerId));

    [HttpGet("{exportId}")]
    public ActionResult<ApiResponse<DataExportStatus>> Status(string exportId)
        => exports.Status(CallerId, exportId) is { } status
            ? ApiResponse<DataExportStatus>.Ok(status)
            : NotFound(ApiResponse<DataExportStatus>.Fail("EXPORT_NOT_FOUND", "找不到這份匯出"));

    /// <summary>下載 JSON。只有本人、7 天內。</summary>
    [HttpGet("{exportId}/download")]
    public IActionResult Download(string exportId)
        => exports.Download(CallerId, exportId) is { } payload
            ? File(Encoding.UTF8.GetBytes(payload), "application/json", $"tongpin-export-{DateTime.UtcNow:yyyyMMdd}.json")
            : NotFound(ApiResponse<object>.Fail("EXPORT_NOT_FOUND", "這份匯出已經過期，請重新匯出"));
}
