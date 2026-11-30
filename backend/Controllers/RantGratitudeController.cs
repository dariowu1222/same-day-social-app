using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 樹洞的感謝、收藏、接住數（UI 規格 4.6，全部免費）。
///
/// 雖然免費，但屬於這次付費分支的同一組功能：PaidOptions:Enabled 關閉時一樣不註冊，
/// 讓開關關閉時的 API 跟 main 完全相同。
/// </summary>
[ApiController]
[Authorize]
[PaidOptionsOnly]
public sealed class RantGratitudeController(RantGratitudeService gratitude, RantService rants) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    /// <summary>十句預設文案。帶 rantId 的話依那篇貼文想要的回應方式排序（只有發文者本人才會排）。</summary>
    [HttpGet("api/thanks/presets")]
    public ActionResult<ApiResponse<IReadOnlyList<ThanksPreset>>> Presets([FromQuery] string? rantId)
    {
        RantMode? mode = null;
        if (!string.IsNullOrWhiteSpace(rantId) && rants.GetPost(rantId, CallerId) is { } post && post.UserId == CallerId)
        {
            mode = post.Mode;
        }
        return ApiResponse<IReadOnlyList<ThanksPreset>>.Ok(gratitude.PresetsFor(mode));
    }

    [EnableRateLimiting("write")]
    [HttpPost("api/rants/{rantId}/replies/{replyId}/thanks")]
    public ActionResult<ApiResponse<object>> Thank(string rantId, string replyId, [FromBody] ThankRequest request)
        => gratitude.Thank(rantId, replyId, CallerId, request.PresetId) switch
        {
            GratitudeError.None => ApiResponse<object>.Ok(new { thanked = true }),
            GratitudeError.AlreadyThanked => Conflict(ApiResponse<object>.Fail("ALREADY_THANKED", "已經謝過這則了")),
            GratitudeError.UnknownPreset => BadRequest(ApiResponse<object>.Fail("UNKNOWN_PRESET", "請從預設的句子選一句")),
            _ => NotFound(ApiResponse<object>.Fail("REPLY_NOT_FOUND", "找不到這則回應")),
        };

    [EnableRateLimiting("write")]
    [HttpPost("api/rants/{rantId}/replies/{replyId}/bookmark")]
    public ActionResult<ApiResponse<object>> Bookmark(string rantId, string replyId)
        => gratitude.Bookmark(rantId, replyId, CallerId) == GratitudeError.None
            ? ApiResponse<object>.Ok(new { bookmarked = true })
            : NotFound(ApiResponse<object>.Fail("REPLY_NOT_FOUND", "找不到這則回應"));

    [EnableRateLimiting("write")]
    [HttpDelete("api/rants/{rantId}/replies/{replyId}/bookmark")]
    public ActionResult<ApiResponse<object>> Unbookmark(string rantId, string replyId)
    {
        gratitude.Unbookmark(replyId, CallerId);
        return ApiResponse<object>.Ok(new { bookmarked = false });
    }

    /// <summary>「這篇有 N 個人回應了你」的「收起」。</summary>
    [EnableRateLimiting("write")]
    [HttpPost("api/rants/{rantId}/caught-card/dismiss")]
    public ActionResult<ApiResponse<object>> DismissCaughtCard(string rantId)
        => gratitude.DismissCaughtCard(rantId, CallerId)
            ? ApiResponse<object>.Ok(new { dismissed = true })
            : NotFound(ApiResponse<object>.Fail("RANT_NOT_FOUND", "找不到這篇樹洞文章"));

    [HttpGet("api/me/thanks-received")]
    public ActionResult<ApiResponse<List<ThanksReceivedItem>>> ThanksReceived()
        => ApiResponse<List<ThanksReceivedItem>>.Ok(gratitude.ThanksReceivedBy(CallerId));

    [HttpGet("api/me/caught-count")]
    public ActionResult<ApiResponse<object>> CaughtCount()
        => ApiResponse<object>.Ok(new { count = gratitude.CaughtCountOf(CallerId) });

    [HttpGet("api/me/bookmarks")]
    public ActionResult<ApiResponse<List<BookmarkItem>>> Bookmarks()
        => ApiResponse<List<BookmarkItem>>.Ok(gratitude.BookmarksOf(CallerId));
}

public sealed record ThankRequest(string? PresetId);
