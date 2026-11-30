namespace SameDaySocialApp.Infrastructure.Persistence.Models;

/// <summary>
/// 已經產生的回顧成品：每月心情卡、年度回顧冊（之後還有 AI 月回顧）。
///
/// 為什麼要存一份而不是每次即時算：規格說 Plus 到期或取消後，「已經產生的成品照樣看得到、
/// 可以匯出，只是不會再產生新的」。即時算的話，到期那一刻全部都看不到了。
/// 所以一個已經結束的月份（或年份），Plus 使用者第一次打開時存下來，之後一律讀這一份。
/// 進行中的月份不存：那時候資料還在變。
/// </summary>
public sealed class ReviewArtifactRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";

    /// <summary>MONTH／YEAR，見 ReviewArtifactKinds。</summary>
    public string Kind { get; set; } = "";

    /// <summary>哪一段：月是 2026-11，年是 2026。</summary>
    public string Period { get; set; } = "";

    /// <summary>成品內容（JSON）。產生當下的樣子，之後不再改。</summary>
    public string Payload { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

public static class ReviewArtifactKinds
{
    public const string Month = "MONTH";
    public const string Year = "YEAR";

    /// <summary>AI 月回顧。本人同意後才會產生；關閉時可以選「留著」或「一起刪掉」。</summary>
    public const string AiMonth = "AI_MONTH";
}
