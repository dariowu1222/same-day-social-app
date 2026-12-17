using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Security;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 前端錯誤回報。規則與理由都在 ClientErrorIntake，這裡只負責收下來、寫一行紀錄。
///
/// 不用登入：登入頁、註冊流程壞掉的時候最需要知道，而那時候還沒有憑證。
/// 回應永遠是成功——前端不會（也不該）依回報的結果做任何事。
/// </summary>
[ApiController]
[Route("api/client-errors")]
public sealed class ClientErrorsController(
    ClientErrorIntake intake,
    ILogger<ClientErrorsController> logger) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost]
    [EnableRateLimiting(ClientErrorIntake.RatePolicy)]
    [RejectOversizedBody(ClientErrorIntake.MaxBodyBytes)]
    [RequestSizeLimit(ClientErrorIntake.MaxBodyBytes)]
    public ActionResult<ApiResponse<bool>> Report([FromBody] ClientErrorReport? report)
    {
        var entry = ClientErrorIntake.Sanitize(report, HttpContext?.Request.Headers.UserAgent.ToString());
        if (entry == null) return ApiResponse<bool>.Ok(false);

        var admission = intake.Admit(DateTimeOffset.UtcNow);
        if (admission == ClientErrorAdmission.Dropped) return ApiResponse<bool>.Ok(false);

        logger.LogWarning(
            "前端錯誤 {Kind} {Name}: {Message} @ {Route} [{Platform} {AppVersion}+{Build} {Device}] {Stack}",
            entry.Kind, entry.Name, entry.Message, entry.Route,
            entry.Platform, entry.AppVersion, entry.Build, entry.Device, entry.Stack);

        if (admission == ClientErrorAdmission.LoggedAndCapReached)
        {
            logger.LogWarning(
                "前端錯誤回報這個小時已經記了 {Cap} 筆，到下個小時之前其餘的不記", ClientErrorIntake.HourlyCap);
        }

        return ApiResponse<bool>.Ok(true);
    }
}
