using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Review;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 回顧（UI 規格 4.2，不含 AI 月回顧）。沒有權限回 403，前端不負責藏資料。
/// 付費功能關閉時不註冊。
/// </summary>
[ApiController]
[Route("api/review")]
[Authorize]
[PaidOptionsOnly]
public sealed class ReviewController(ReviewService review) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    /// <summary>每一天。不帶參數＝最近 7 天（免費）；更早的日子要 Plus。日期格式 yyyy-MM-dd（台灣時間）。</summary>
    [HttpGet("days")]
    public ActionResult<ApiResponse<List<ReviewDay>>> Days([FromQuery] string? from, [FromQuery] string? to)
    {
        if (!TryDate(from, out var start) || !TryDate(to, out var end)) return Bad<List<ReviewDay>>();
        return Respond(review.Days(CallerId, start, end));
    }

    /// <summary>長期起伏與常見的事。range = 4w／3m／6m。</summary>
    [HttpGet("summary")]
    public ActionResult<ApiResponse<ReviewSummary>> Summary([FromQuery] string? range)
        => Respond(review.Summary(CallerId, range));

    /// <summary>每月心情卡。yyyy-MM。</summary>
    [HttpGet("month/{period}")]
    public ActionResult<ApiResponse<MonthCard>> Month(string period)
        => DateTime.TryParseExact(period, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? Respond(review.Month(CallerId, month.Year, month.Month))
            : Bad<MonthCard>();

    /// <summary>年度回顧冊。yyyy。</summary>
    [HttpGet("year/{year:int}")]
    public ActionResult<ApiResponse<YearBook>> Year(int year) => Respond(review.Year(CallerId, year));

    /// <summary>AI 月回顧的開關。開啟要 Plus；關閉隨時可以，deleteExisting 決定已產生的要不要一起刪。</summary>
    [HttpPut("ai-consent")]
    public ActionResult<ApiResponse<object>> AiConsent([FromBody] AiConsentRequest request)
        => review.SetAiConsent(CallerId, request.Enabled, request.DeleteExisting ?? false) == ReviewAccess.Ok
            ? ApiResponse<object>.Ok(new { enabled = review.AiConsented(CallerId) })
            : StatusCode(StatusCodes.Status403Forbidden, ApiResponse<object>.Fail("PLUS_REQUIRED", "這是 Plus 功能"));

    [HttpGet("ai-consent")]
    public ActionResult<ApiResponse<object>> AiConsentState()
        => ApiResponse<object>.Ok(new { enabled = review.AiConsented(CallerId) });

    /// <summary>某個已結束月份的 AI 月回顧。yyyy-MM。</summary>
    [HttpGet("ai-month/{period}")]
    public ActionResult<ApiResponse<AiMonthReview>> AiMonth(string period)
        => DateTime.TryParseExact(period, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? Respond(review.AiMonth(CallerId, month.Year, month.Month))
            : Bad<AiMonthReview>();

    private ActionResult<ApiResponse<T>> Respond<T>(ReviewResult<T> result) where T : class
        => result.Access switch
        {
            ReviewAccess.Ok => ApiResponse<T>.Ok(result.Value!),
            ReviewAccess.PlusRequired => StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse<T>.Fail("PLUS_REQUIRED", "這是 Plus 功能")),
            ReviewAccess.ConsentRequired => StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse<T>.Fail("AI_CONSENT_REQUIRED", "還沒開啟 AI 月回顧")),
            _ => Bad<T>(),
        };

    private ActionResult<ApiResponse<T>> Bad<T>()
        => BadRequest(ApiResponse<T>.Fail("INVALID_RANGE", "日期範圍不正確"));

    public sealed record AiConsentRequest(bool Enabled, bool? DeleteExisting);

    private static bool TryDate(string? value, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }
        date = parsed;
        return true;
    }
}
