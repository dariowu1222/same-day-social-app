using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;

namespace SameDaySocialApp.Application.Review;

/// <summary>
/// 寫一段 AI 月回顧。輸入只有「本人自己寫的、那個月的今日紀錄」——呼叫端保證不會把
/// 樹洞裡別人的回應、聊天訊息或任何其他人的內容放進來（UI 規格 S14）。
/// </summary>
public interface IAiMonthReviewer
{
    /// <summary>識別用的名字，存在成品裡，事後知道是哪一個產生的。</summary>
    string Name { get; }

    string Review(string period, IReadOnlyList<TodayEntry> ownEntries);
}

/// <summary>
/// 不連網路的版本：用統計組一段話。付費分支目前只用這個。
///
/// 為什麼不先接 OpenAI：月回顧要把使用者一整個月的心事交給第三方，而隱私權政策還沒揭露
/// 「AI 第三方處理（OpenAI，美國）」——企劃已把這列為上線前的閘門。流程（同意、撤回、產生、
/// 到期後可讀、刪除）先用這個走通；政策補上之後再新增一個呼叫 OpenAI 的實作替換它，
/// 其他程式不用動。
/// </summary>
public sealed class OfflineMonthReviewer : IAiMonthReviewer
{
    private static readonly Dictionary<EmotionTag, string> Moods = new()
    {
        [EmotionTag.TIRED] = "累",
        [EmotionTag.ANGRY] = "生氣",
        [EmotionTag.SAD] = "難過",
        [EmotionTag.LONELY] = "孤單",
        [EmotionTag.ANXIOUS] = "焦慮",
        [EmotionTag.HAPPY] = "開心",
        [EmotionTag.EXCITED] = "期待",
        [EmotionTag.WRONGED] = "委屈",
        [EmotionTag.CALM] = "平靜",
    };

    private static readonly Dictionary<EventType, string> Events = new()
    {
        [EventType.WORK_STRESS] = "工作上的壓力",
        [EventType.WORK] = "工作",
        [EventType.FAMILY] = "家裡的事",
        [EventType.FRIENDSHIP] = "朋友",
        [EventType.RELATIONSHIP] = "感情",
        [EventType.STUDY] = "學業",
        [EventType.MONEY] = "錢",
        [EventType.HEALTH] = "身體",
        [EventType.SMALL_HAPPINESS] = "生活裡的小確幸",
    };

    public string Name => "offline";

    public string Review(string period, IReadOnlyList<TodayEntry> ownEntries)
    {
        var days = ownEntries.Select(x => x.CreatedAt.ToOffset(TimeSpan.FromHours(8)).Date).Distinct().Count();
        var mood = ReviewService.DominantMood(ownEntries);
        var topEvent = ReviewService.TopEvents(ownEntries).FirstOrDefault();

        var lines = new List<string> { $"這個月你寫了 {days} 天" };
        if (mood is { } m && Moods.TryGetValue(m, out var moodText))
        {
            lines.Add($"最常出現的感受是{moodText}");
        }
        if (topEvent != null && Events.TryGetValue(topEvent.EventType, out var eventText))
        {
            lines.Add($"最常放在心上的是{eventText}");
        }
        lines.Add("謝謝你願意把這些寫下來");
        // 照全站文案規則：句尾不放句號
        return string.Join("，", lines);
    }
}
