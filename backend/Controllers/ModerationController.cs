using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Security;

namespace SameDaySocialApp.Controllers;

/// <summary>
/// 審核後台。這裡讀得到使用者的貼文與私訊內容，因此：
///  1. 只接受後台專用 token（AdminSessionFilter）——一般 App token 一律 404
///  2. 每個動作仍再過一次 AdminAccessService（預設拒絕），不靠單一道防線
///  3. 回傳欄位刻意最小化，只給審核判斷需要的內容
///  4. 查看與處置都寫入審核軌跡
/// </summary>
[ApiController]
[Route("api/moderation")]
[Authorize]
[ServiceFilter(typeof(AdminSessionFilter))]
public sealed class ModerationController(ReportService reports, AdminAccessService admin) : ControllerBase
{
    private string CallerId => User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                               ?? User.FindFirst("sub")?.Value!;

    /// <summary>統一守門。回 404 而非 403，不對外洩漏這組端點的存在。</summary>
    private bool Denied() => !admin.IsAdmin(CallerId);

    [HttpGet("reports")]
    public ActionResult<ApiResponse<List<ModerationReportDto>>> Queue(
        [FromQuery] ReportStatus? status = ReportStatus.PENDING,
        [FromQuery] int limit = 50,
        [FromQuery] string? source = null)
    {
        if (Denied()) return NotFound();

        // source：system＝只看系統標記（審核規則提醒但已發出的內容）、user＝只看使用者檢舉、其他＝全部
        bool? systemOnly = source switch { "system" => true, "user" => false, _ => null };
        var queue = reports.GetQueue(status, limit, systemOnly);

        // 這批檢舉指向的貼文現在是不是隱藏中。審核的人要看得到目前狀態，
        // 才知道該按「隱藏」還是「退回」——以前這張清單完全沒有這個資訊。
        var postIds = queue.Where(r => r.TargetType == ReportTargetType.RANT_POST).Select(r => r.TargetId).ToList();
        var replyIds = queue.Where(r => r.TargetType == ReportTargetType.RANT_REPLY).Select(r => r.TargetId).ToList();
        var hidden = reports.HiddenRantPosts(postIds);
        var hiddenReplies = reports.HiddenRantReplies(replyIds);
        var notes = reports.RantTargetNotes(postIds, replyIds);

        var dto = queue.Select(r => new ModerationReportDto(
            r.Id,
            r.TargetType.ToString(),
            r.TargetId,
            r.Category.ToString(),
            r.Severity,
            r.Status.ToString(),
            r.Detail,
            // 私人聊天不放進清單：要逐筆按「查看」才拿得到，每次查看都留紀錄（隱私權政策承諾）
            r.TargetType == ReportTargetType.CHAT_MESSAGE ? null : r.ContextSnapshot,
            r.ReportedUserId,
            reports.CountAgainstUser(r.ReportedUserId),
            r.CreatedAt,
            r.ReviewedBy,
            r.ReviewedAt,
            r.Resolution,
            r.TargetType switch
            {
                ReportTargetType.RANT_POST => hidden.GetValueOrDefault(r.TargetId),
                // 查不到（已經過了保留期、整列清掉了）就給 null：沒有東西可以藏
                ReportTargetType.RANT_REPLY => hiddenReplies.TryGetValue(r.TargetId, out var isHidden) ? isHidden : null,
                _ => null,
            },
            r.OutcomeMailSent,
            notes.GetValueOrDefault(r.TargetId),
            ReportService.IsSystem(r.ReporterId),
            r.TargetCreatedAt,
            r.IllegalTakedownAt,
            r.LegalHold)).ToList();

        reports.LogAudit(CallerId, "VIEW_QUEUE", null, $"status={status}, 筆數={dto.Count}");
        return ApiResponse<List<ModerationReportDto>>.Ok(dto);
    }

    /// <summary>
    /// 看某一筆檢舉的內容快照（聊天是被檢舉訊息與前後各最多 5 則）。
    /// 每次呼叫都寫一筆 VIEW_REPORT_CONTENT：誰、什麼時候、哪一筆檢舉。
    /// 紀錄寫不進去就不回內容（fail closed），否則「查看都有紀錄」就不成立。
    /// </summary>
    [HttpGet("reports/{reportId}/content")]
    public ActionResult<ApiResponse<string?>> Content(string reportId)
    {
        if (Denied()) return NotFound();

        var report = reports.Find(reportId);
        if (report == null) return NotFound(ApiResponse<string?>.Fail("REPORT_NOT_FOUND", "找不到這筆檢舉"));

        if (!reports.LogAudit(CallerId, "VIEW_REPORT_CONTENT", report.Id, report.TargetType.ToString()))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<string?>.Fail(
                "AUDIT_FAILED", "查看紀錄暫時寫不進去，為了保護隱私先不顯示內容，請稍後再試"));
        }
        return ApiResponse<string?>.Ok(report.ContextSnapshot);
    }

    [HttpPost("reports/{reportId}/review")]
    public async Task<ActionResult<ApiResponse<bool>>> Review(
        string reportId, [FromBody] ReviewReportRequest request, CancellationToken cancellationToken)
    {
        if (Denied()) return NotFound();

        var updated = await reports.ReviewAsync(
            reportId, CallerId, request.Status, request.Resolution, request.HideTarget, cancellationToken,
            request.IllegalTakedown);
        return updated == null
            ? NotFound(ApiResponse<bool>.Fail("REPORT_NOT_FOUND", "找不到這筆檢舉"))
            : ApiResponse<bool>.Ok(true);
    }

    /// <summary>保存中開關：警方或檢調調資料時打開，開著就不清，要人工關掉</summary>
    [HttpPost("reports/{reportId}/legal-hold")]
    public ActionResult<ApiResponse<bool>> LegalHold(string reportId, [FromBody] LegalHoldRequest request)
    {
        if (Denied()) return NotFound();

        var updated = reports.SetLegalHold(reportId, CallerId, request.On, request.Note);
        return updated == null
            ? NotFound(ApiResponse<bool>.Fail("REPORT_NOT_FOUND", "找不到這筆檢舉"))
            : ApiResponse<bool>.Ok(true);
    }
}

/// <summary>
/// 審核用的檢舉檢視。刻意不含檢舉人身分：
/// 審核不需要知道是誰檢舉的，少一個欄位就少一分外洩與報復風險。
/// </summary>
public sealed record ModerationReportDto(
    string Id,
    string TargetType,
    string TargetId,
    string Category,
    int Severity,
    string Status,
    string? Detail,
    string? ContextSnapshot,
    string ReportedUserId,
    int ReportsAgainstUser,
    DateTimeOffset CreatedAt,
    string? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    string? Resolution,
    /// <summary>
    /// 這則內容現在是不是被後台隱藏中。樹洞貼文與樹洞回應有值，其他型別為 null（不支援隱藏）。
    /// 後台靠它決定要顯示「隱藏內容」還是「退回給作者」。
    /// </summary>
    bool? TargetHidden,
    /// <summary>
    /// 處理結果有沒有寄信成功。null = 沒寄（SELF_HARM，或兩邊都查不到信箱）、
    /// true = 該寄的都寄出去了、false = 有人沒寄成功。
    /// </summary>
    bool? OutcomeMailSent,
    /// <summary>
    /// 被檢舉內容目前的特別狀態，一句給人看的話：作者已刪除、回應的人已收回（各自
    /// 保留到哪一天）、貼文作者已自己隱藏。沒有特別狀態是 null。
    /// </summary>
    string? TargetNote = null,
    /// <summary>系統標記（審核規則命中、照常發出的內容），不是使用者檢舉。後台顯示「系統標記」</summary>
    bool SystemFlag = false,
    /// <summary>被檢舉內容的發文時間（檢舉當下記下）；舊資料是 null</summary>
    DateTimeOffset? TargetCreatedAt = null,
    /// <summary>勾了違法性內容下架的時間；從這天起保存至少 180 天</summary>
    DateTimeOffset? IllegalTakedownAt = null,
    /// <summary>保存中（警方或檢調調資料），開著就不清</summary>
    bool LegalHold = false);

public sealed record ReviewReportRequest(
    ReportStatus Status,
    string? Resolution = null,
    bool? HideTarget = null,
    /// <summary>違法性內容下架（保存 180 天）。只在成立時有效；true 記下今天、false 拿掉、null 不動</summary>
    bool? IllegalTakedown = null);

public sealed record LegalHoldRequest(bool On, string? Note = null);
