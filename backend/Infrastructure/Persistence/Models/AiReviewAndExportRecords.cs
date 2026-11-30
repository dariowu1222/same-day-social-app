namespace SameDaySocialApp.Infrastructure.Persistence.Models;

/// <summary>
/// AI 月回顧的同意紀錄。每次開啟或關閉都寫一列、不改舊列：
/// 要能回答「這個人什麼時候同意把內容交給第三方 AI、什麼時候撤回」。目前狀態＝最新的一列。
/// </summary>
public sealed class AiReviewConsentRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";

    /// <summary>GRANTED 或 REVOKED。</summary>
    public string Action { get; set; } = "";

    public DateTimeOffset At { get; set; }
}

public static class AiConsentActions
{
    public const string Granted = "GRANTED";
    public const string Revoked = "REVOKED";
}

/// <summary>
/// 原始資料匯出（UI 規格 S24，免費）。整理好的 JSON 存在 Payload，到 ExpiresAt 之前可以下載。
/// </summary>
public sealed class DataExportRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";

    /// <summary>preparing／ready／failed。</summary>
    public string Status { get; set; } = "";

    public string? Payload { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
