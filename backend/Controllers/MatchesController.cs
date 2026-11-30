using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Entities;

namespace SameDaySocialApp.Controllers;

[ApiController]
[Route("api/matches")]
[Authorize]
public sealed class MatchesController(MatchService matchService) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    [HttpGet("today/{userId}")]
    public ActionResult<ApiResponse<List<MatchResponse>>> Today(string userId)
    {
        if (CallerId != userId) return Forbid();
        var matches = matchService.GetTodayMatches(userId);

        // 你們今天的共同點：付費功能開著、而且這個人有 Plus 才補。其他情況什麼都不加，
        // 回應跟 main 一模一樣。從 RequestServices 取，不改這支 controller 的建構子。
        var services = HttpContext?.RequestServices;
        if (services?.GetService<IOptions<SameDaySocialApp.Application.Billing.PaidOptionsOptions>>()?.Value.Enabled == true
            && services.GetRequiredService<SameDaySocialApp.Application.Billing.EntitlementService>()
                .Has(userId, SameDaySocialApp.Application.Billing.Features.TodayCommon)
            && services.GetRequiredService<ProfileLookup>().Find(userId) is { } me)
        {
            matches = matches.Select(card => card with { SharedPoints = SharedPointsService.For(card, me) }).ToList();
        }

        return ApiResponse<List<MatchResponse>>.Ok(matches);
    }

    [EnableRateLimiting("write")]
    [HttpPost("{matchId}/like")]
    public ActionResult<ApiResponse<LikeResult>> Like(string matchId)
    {
        var outcome = matchService.Like(matchId, CallerId);
        return outcome.Status switch
        {
            LikeStatus.Ok => ApiResponse<LikeResult>.Ok(outcome.Result!),

            // 410 而不是 404：這筆配對存在、也確實是你的，只是另一邊的人已經不在了。
            // 前端靠 MATCH_UNAVAILABLE 區分「暫時送不出去、等下補送」與「送幾次都一樣」。
            LikeStatus.CandidateUnavailable => StatusCode(
                StatusCodes.Status410Gone,
                ApiResponse<LikeResult>.Fail("MATCH_UNAVAILABLE", "這個人已經不在了")),

            _ => NotFound(ApiResponse<LikeResult>.Fail("MATCH_NOT_FOUND", "找不到這筆配對")),
        };
    }

    /// <summary>
    /// 左滑（略過）。與 like 分開，因為 like 還要判互相、開聊天室、發通知、
    /// 回 LikeResult，塞進同一支會讓回傳型別變成可空的大雜燴。
    /// </summary>
    [EnableRateLimiting("write")]
    [HttpPost("{matchId}/pass")]
    public ActionResult<ApiResponse<bool>> Pass(string matchId)
    {
        return matchService.Pass(matchId, CallerId)
            ? ApiResponse<bool>.Ok(true)
            : NotFound(ApiResponse<bool>.Fail("MATCH_NOT_FOUND", "找不到這筆配對"));
    }
}
