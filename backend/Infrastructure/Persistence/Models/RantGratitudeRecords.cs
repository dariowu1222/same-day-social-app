namespace SameDaySocialApp.Infrastructure.Persistence.Models;

/// <summary>
/// 發文者謝謝某一則回應。每則回應只能被謝一次（只有發文者能謝，所以 reply_id 唯一）。
///
/// 只存預設文案的代號，不存任何自由文字：附言開放自由輸入擋不住聯絡方式，
/// 也會變成騷擾管道（2026-11-29 定案）。
/// </summary>
public sealed class RantReplyThankRecord
{
    public string Id { get; set; } = "";
    public string RantPostId { get; set; } = "";
    public string RantReplyId { get; set; } = "";

    /// <summary>送出感謝的人（就是發文者）。</summary>
    public string ThankerId { get; set; } = "";

    /// <summary>收到感謝的人（回應的作者）。冗存一份，查「我收到的感謝」不用再 join 回應表。</summary>
    public string ReplyAuthorId { get; set; } = "";

    public string PresetId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// 收藏一則回應。只存參照，絕不複製內容：複製一份等於讓作者收回、後台下架、
/// 30 天後清除全部失效。讀的時候照樹洞現有的可見性規則判斷還看不看得到。
/// </summary>
public sealed class RantReplyBookmarkRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string RantPostId { get; set; } = "";
    public string RantReplyId { get; set; } = "";

    /// <summary>回應的作者。冗存一份，算「你接住過幾個人」用。</summary>
    public string ReplyAuthorId { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>發文者在自己的貼文上按了「收起」那張「這篇有 N 個人回應了你」的卡，之後這篇不再出現。</summary>
public sealed class RantCardDismissalRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string RantPostId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
