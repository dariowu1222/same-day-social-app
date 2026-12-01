using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;

namespace SameDaySocialApp.Application.Services;

/// <summary>共同點的一點。Kind：event／emotion／value／interest／response／personality／city。</summary>
public sealed record SharedPoint(string Kind, string Text);

/// <summary>
/// 「你們今天的共同點」（UI 規格 S16，Plus）。
///
/// 資料範圍是 PM 定案的硬限制，只能用兩種：
///  1. 配對卡上已經顯示給這個使用者的東西：對方的興趣、個性、城市
///  2. 現有配對理由已經用到的東西：sharedTags（本來就在卡片回應裡送給前端）
/// 再加上使用者自己的資料（自己的興趣、個性、城市）用來比對。
///
/// 不能碰對方卡上沒顯示的欄位，也不能從對方今日原文推論任何卡上沒出現的內容——
/// 這個類別的輸入只有 MatchResponse 與「我」，結構上就拿不到別的。
/// Plus 只是把卡片上本來就有的重疊整理成句子，不會多揭露任何東西。
///
/// 不給分數、不給百分比。沒有共同點就回空清單，前端只顯示原本那一句理由。
/// </summary>
public static class SharedPointsService
{
    public const int MaxPoints = 4;

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        // 跟前端 shared/lib/tagLabels.ts 同一份說法
        [nameof(EventType.WORK_STRESS)] = "工作壓力",
        [nameof(EventType.WORK)] = "工作",
        [nameof(EventType.FAMILY)] = "家庭",
        [nameof(EventType.FRIENDSHIP)] = "朋友",
        [nameof(EventType.RELATIONSHIP)] = "感情",
        [nameof(EventType.STUDY)] = "學業",
        [nameof(EventType.MONEY)] = "金錢",
        [nameof(EventType.HEALTH)] = "健康",
        [nameof(EventType.SMALL_HAPPINESS)] = "小確幸",
        [nameof(EmotionTag.TIRED)] = "累",
        [nameof(EmotionTag.ANGRY)] = "生氣",
        [nameof(EmotionTag.SAD)] = "難過",
        [nameof(EmotionTag.LONELY)] = "孤單",
        [nameof(EmotionTag.ANXIOUS)] = "焦慮",
        [nameof(EmotionTag.HAPPY)] = "開心",
        [nameof(EmotionTag.EXCITED)] = "期待",
        [nameof(EmotionTag.WRONGED)] = "委屈",
        [nameof(EmotionTag.CALM)] = "平靜",
        ["FAIRNESS"] = "公平",
        ["RESPECT"] = "被尊重",
        ["GENTLE_COMPANY"] = "溫和陪伴",
        ["FINANCIAL_STABILITY"] = "經濟穩定",
        ["MOVIE"] = "影視",
        ["FOOD"] = "飲食",
        ["EXERCISE"] = "運動",
        ["CODING"] = "程式",
        ["LEARNING"] = "學習",
    };

    private static readonly HashSet<string> EventNames = Enum.GetNames<EventType>().ToHashSet();
    private static readonly HashSet<string> EmotionNames = Enum.GetNames<EmotionTag>().ToHashSet();
    private const string ResponseCompatible = "RESPONSE_COMPATIBLE";

    /// <summary>
    /// 卡片上方那一句配對理由（MatchService.BuildReason）已經講了的主題。共同點清單略過同主題的那一點，
    /// 免得「你們今天都遇到工作壓力相關的事情」下面又一行「你們今天都提到工作壓力的事」（PM 2026-12-01）。
    /// </summary>
    private static string? KindTheReasonAlreadySays(Domain.Enums.MatchType type) => type switch
    {
        Domain.Enums.MatchType.SAME_EVENT => "event",
        Domain.Enums.MatchType.SAME_EMOTION => "emotion",
        Domain.Enums.MatchType.COMPLEMENTARY => "response",
        Domain.Enums.MatchType.SAME_INTEREST => "interest",
        _ => null,
    };

    public static List<SharedPoint> For(MatchResponse card, User me)
    {
        var skip = KindTheReasonAlreadySays(card.MatchType);
        return Collect(card, me).Where(x => x.Kind != skip).Take(MaxPoints).ToList();
    }

    private static List<SharedPoint> Collect(MatchResponse card, User me)
    {
        var points = new List<SharedPoint>();
        var tags = card.SharedTags ?? [];
        var theirInterests = card.Interests ?? [];

        // ── 來自 sharedTags（配對理由本來就用到的）──

        var sharedEvent = tags.FirstOrDefault(x => EventNames.Contains(x) && x != nameof(EventType.RANDOM));
        if (sharedEvent != null)
        {
            points.Add(new SharedPoint("event", $"你們今天都提到{Label(sharedEvent)}的事"));
        }

        var emotions = tags.Where(EmotionNames.Contains).Select(Label).Take(2).ToList();
        if (emotions.Count > 0)
        {
            points.Add(new SharedPoint("emotion", $"今天都有點{string.Join("、", emotions)}"));
        }

        if (tags.Contains(ResponseCompatible))
        {
            points.Add(new SharedPoint("response", "你們想被回應的方式剛好接得上"));
        }

        // sharedTags 裡其他的是價值觀或興趣：在對方卡上的興趣清單裡的算興趣，其餘是價值觀
        var others = tags.Where(x => !EventNames.Contains(x) && !EmotionNames.Contains(x) && x != ResponseCompatible).ToList();
        var values = others.Where(x => !theirInterests.Contains(x)).Select(Label).Take(2).ToList();
        if (values.Count > 0)
        {
            points.Add(new SharedPoint("value", $"都在意{string.Join("、", values)}"));
        }

        // ── 來自卡片上顯示的資料，跟我自己的比 ──

        var interests = others.Where(theirInterests.Contains)
            .Concat(theirInterests.Intersect(me.InterestTags))
            .Distinct()
            .Select(Label)
            .Take(2)
            .ToList();
        if (interests.Count > 0)
        {
            points.Add(new SharedPoint("interest", $"都喜歡{string.Join("、", interests)}"));
        }

        var personality = (card.PersonalityTags ?? []).Intersect(me.PersonalityTags).Take(2).ToList();
        if (personality.Count > 0)
        {
            points.Add(new SharedPoint("personality", $"個性上都{string.Join("、", personality)}"));
        }

        if (!string.IsNullOrWhiteSpace(card.City) && card.City == me.LocationArea)
        {
            points.Add(new SharedPoint("city", $"都在{card.City}"));
        }

        return points;
    }

    private static string Label(string code) => Labels.TryGetValue(code, out var label) ? label : code;
}

/// <summary>
/// 樹洞寫作引導（UI 規格 S15，Plus）。點了只帶進輸入框的提示文字，不會直接寫進內容——
/// 延續 rantCompose「不幫使用者把話講完」的原則。
///
/// 2026-11-29 企劃定稿，11 題 5 組（拿掉「一直在腦中重播的那句話」，補抱怨與轉移注意力的「輕一點」）。
/// 代號一旦用了就不改意思（前端可能記住使用者點過哪一題）；意思變了就換新代號。
/// </summary>
public static class WritingPrompts
{
    public sealed record Prompt(string Id, string Group, string Text);

    public static readonly IReadOnlyList<Prompt> All =
    [
        new("tired_moment", "這週", "這週最累的一刻"),
        new("small_win", "這週", "這週有一件小事撐住了你"),
        new("unsaid", "說不出口", "想對誰說但說不出口的話"),
        new("wish_known", "說不出口", "希望有人知道你其實很在意的事"),
        new("pretend", "說不出口", "假裝沒事的時候，心裡在想什麼"),
        new("body_protest", "身體", "最近身體有沒有在跟你抗議"),
        new("sleep", "身體", "睡前最常想到的事"),
        new("wanted", "其實想要", "今天其實想被怎麼對待"),
        new("let_go", "其實想要", "如果可以先放下一件事，你想放下哪一件"),
        new("eye_roll", "輕一點", "今天有什麼讓你翻白眼的事"),
        new("laughed", "輕一點", "今天有沒有一個讓你笑出來的瞬間"),
    ];
}
