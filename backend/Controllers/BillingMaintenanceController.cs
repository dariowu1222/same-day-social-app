using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;

namespace SameDaySocialApp.Controllers;

public sealed record TrialRemindersResult(int Sent);

/// <summary>
/// 付費功能的排程端點。跟 MaintenanceController 同一把密鑰、同一個驗證方式，
/// 但獨立一支 controller：標了 [PaidOptionsOnly]，付費功能關閉時路由不存在，
/// 不會讓 main 的維護 API 多出任何東西。
///
/// 排程（GitHub Actions）還沒加：等付費功能確定上線時再接，現在在本機手動打。
/// </summary>
[ApiController]
[Route("api/maintenance/billing")]
[PaidOptionsOnly]
public sealed class BillingMaintenanceController(
    BillingService billing,
    NotificationService notifications,
    IOptions<MaintenanceOptions> options,
    ILogger<BillingMaintenanceController> logger) : ControllerBase
{
    /// <summary>試用明天結束的人送一則站內通知。可以重複打，每筆只送一次。</summary>
    [AllowAnonymous]
    [HttpPost("trial-reminders")]
    public ActionResult<ApiResponse<TrialRemindersResult>> TrialReminders(
        [FromHeader(Name = "X-Maintenance-Trigger")] string? secret)
    {
        var expected = options.Value.TriggerSecret;
        if (string.IsNullOrWhiteSpace(expected))
        {
            return NotFound(ApiResponse<TrialRemindersResult>.Fail("MAINTENANCE_DISABLED", "維護端點未啟用"));
        }
        if (!FixedTimeEquals(secret, expected))
        {
            logger.LogWarning("試用到期提醒端點收到錯誤的密鑰");
            return Unauthorized(ApiResponse<TrialRemindersResult>.Fail("UNAUTHORIZED", "密鑰不符"));
        }

        var sent = billing.SendTrialReminders(notifications);
        if (sent > 0) logger.LogInformation("試用即將結束：送出 {Sent} 則站內通知", sent);
        return ApiResponse<TrialRemindersResult>.Ok(new TrialRemindersResult(sent));
    }

    private static bool FixedTimeEquals(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(expected));
    }
}
