using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 樹洞寫作引導（UI 規格 4.3）。Plus 拿到題組，免費使用者拿到空陣列（不是 403）：
/// 免費使用者的發文頁完全不變，不該因為這支 API 看到任何上鎖的東西。
///
/// 路由是 api/rant/prompts（單數），照規格；而且不能放在 api/rants 底下——
/// api/rants/{rantId} 會把 "prompts" 當成一篇貼文的 id。
/// </summary>
[ApiController]
[Authorize]
[PaidOptionsOnly]
public sealed class WritingPromptsController(EntitlementService entitlements) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    [HttpGet("api/rant/prompts")]
    public ActionResult<ApiResponse<IReadOnlyList<WritingPrompts.Prompt>>> Get()
        => ApiResponse<IReadOnlyList<WritingPrompts.Prompt>>.Ok(
            entitlements.Has(CallerId, Features.WritingGuide) ? WritingPrompts.All : []);
}
