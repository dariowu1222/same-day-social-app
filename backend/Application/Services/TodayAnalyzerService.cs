using SameDaySocialApp.Domain.Enums;

namespace SameDaySocialApp.Application.Services;

public sealed record TodayAnalysis(
    EventType EventType,
    List<EmotionTag> EmotionTags,
    List<string> ValueTags,
    List<string> InterestTags,
    ResponseMode ResponseMode);

public sealed class TodayAnalyzerService
{
    public TodayAnalysis Analyze(string content, ResponseMode responseMode)
    {
        var text = content.ToLowerInvariant();
        var eventType = ResolveEventType(text);
        var emotions = ResolveEmotionTags(text);
        var values = ResolveValueTags(text);
        var interests = ResolveInterestTags(text);

        if (emotions.Count == 0)
        {
            emotions.Add(EmotionTag.CALM);
        }

        return new TodayAnalysis(eventType, emotions.Distinct().ToList(), values, interests, responseMode);
    }

    private static EventType ResolveEventType(string text)
    {
        // 工作相關的詞先認出來，再看有沒有受挫的訊號才決定是哪一種。
        //
        // 以前這七個詞全部直接判成 WORK_STRESS，但「上班／同事／會議／客戶」
        // 本身是中性的——「今天上班順手把案子做完了」會被標成工作壓力，
        // 標籤和事實相反，然後拿去跟真的在工作上受挫的人配 +30 分。
        if (ContainsAny(text, "上班", "主管", "同事", "工作", "加班", "會議", "客戶"))
        {
            // 受挫的訊號要「真的有說」才算：「今天不用加班」「上班不累」不是工作壓力
            return Feels(text, "加班", "壓力", "罵", "煩", "累", "崩潰", "趕", "績效", "deadline", "做不完", "喘不過氣")
                ? EventType.WORK_STRESS
                : EventType.WORK;
        }
        if (ContainsAny(text, "家人", "爸", "媽", "家庭", "父母")) return EventType.FAMILY;
        // 「男朋友／女朋友」裡面有「朋友」兩個字，要先認出來，
        // 不然「跟男朋友吵架了」會被歸成友情
        if (ContainsAny(text, "男朋友", "女朋友", "男友", "女友")) return EventType.RELATIONSHIP;
        if (ContainsAny(text, "朋友", "閨蜜", "兄弟")) return EventType.FRIENDSHIP;
        // 「喜歡」單獨不算：「我喜歡今天的晚霞」不是感情事件，要喜歡的是一個人才算
        if (ContainsAny(text, "曖昧", "分手", "感情", "戀愛", "告白", "暗戀", "交往") || LikesSomeone(text))
        {
            return EventType.RELATIONSHIP;
        }
        if (ContainsAny(text, "讀書", "考試", "作業", "課", "學習")) return EventType.STUDY;
        if (ContainsAny(text, "錢", "薪水", "房租", "省錢", "花費")) return EventType.MONEY;
        if (ContainsAny(text, "生病", "睡不著", "健康", "醫生", "疲倦")) return EventType.HEALTH;
        // 「今天很不開心」裡也有「開心」兩個字，要真的開心才算小確幸
        if ((Feels(text, "開心") && !text.Contains("不開心")) || ContainsAny(text, "小確幸", "咖啡", "早餐", "散步"))
        {
            return EventType.SMALL_HAPPINESS;
        }
        return EventType.RANDOM;
    }

    /// <summary>
    /// 情緒標籤。配對拿它來算共鳴、也拿它判斷這個人今天是不是心情低落，
    /// 所以標錯的代價不是「少一個標籤」，而是把人推給完全不對的對象。
    ///
    /// 以前是單純看字有沒有出現，有兩種錯會把意思整個反過來：
    ///   · 否定句照樣算——「今天不累」標成累、「沒有生氣」標成生氣
    ///   · 單一個字當關鍵字——「氣」會中「天氣、空氣、運氣、客氣」，
    ///     「今天天氣很好」被標成生氣，然後被當成心情低落的人去配對
    /// 現在每個詞都要通過 Feels 的兩道檢查（見下方）。
    ///
    /// 「生氣」那一類不再收單一個「氣」字，改成列出真的在講生氣的說法。
    /// 帶「氣」但不是生氣的詞（天氣、氣氛、勇氣…）遠比生氣的說法多，
    /// 而且漏標一次生氣（退回其他標籤或平靜）比錯標一次生氣輕得多。
    /// </summary>
    private static List<EmotionTag> ResolveEmotionTags(string text)
    {
        var tags = new List<EmotionTag>();
        // 「睡不著」本身不一定是累：「興奮到睡不著」不算
        if (Feels(text, "累", "疲", "加班", "睡不飽", "睡不好", "失眠", "無力")
            || (Feels(text, "睡不著") && !Feels(text, "興奮", "期待", "開心")))
        {
            tags.Add(EmotionTag.TIRED);
        }
        if (Feels(text, AngryWords) || IsAngryAtSomeone(text)) tags.Add(EmotionTag.ANGRY);
        // 「不開心、不太快樂、沒有很高興」：把開心否定掉，講的就是心情不好
        if (Feels(text, "難過", "哭", "失落", "失望", "後悔", "氣餒", "不歡而散",
                "心情不好", "心情很差", "心情差", "低落", "沮喪", "難受")
            || Denies(text, "開心", "快樂", "高興", "幸福"))
        {
            tags.Add(EmotionTag.SAD);
        }
        // 「一個人」只是在說狀態：自己說了很自在、很享受，或是喜歡一個人，就不是孤單
        if (Feels(text, "孤單", "寂寞", "空虛", "沒人懂", "沒有人懂", "想找人說", "想找人聊", "想找人陪")
            || (Feels(text, "一個人") && !ContainsAny(text, "自在", "享受", "喜歡一個人", "習慣一個人")))
        {
            tags.Add(EmotionTag.LONELY);
        }
        if (Feels(text, "焦慮", "焦躁", "擔心", "煩惱", "緊張", "不安", "壓力", "煎熬", "喘不過氣", "崩潰"))
        {
            tags.Add(EmotionTag.ANXIOUS);
        }
        if (Feels(text, "開心", "快樂", "高興", "幸福", "舒服")) tags.Add(EmotionTag.HAPPY);
        if (Feels(text, "期待", "興奮")) tags.Add(EmotionTag.EXCITED);
        if (Feels(text, "委屈", "誤會", "冤枉", "不是我的問題", "不公平", "不被尊重")) tags.Add(EmotionTag.WRONGED);
        if (Feels(text, "平靜", "還好", "慢慢來")) tags.Add(EmotionTag.CALM);
        return tags;
    }

    private static readonly string[] AngryWords =
    [
        "生氣", "火大", "怒", "不爽", "抓狂", "惱火",
        "好煩", "很煩", "超煩", "煩死", "煩躁", "心煩",
        "氣死", "氣炸", "氣瘋", "氣壞", "氣哭", "氣到", "氣得", "氣不過",
        "氣呼呼", "氣沖沖", "氣噗噗", "氣鼓鼓", "氣憤", "氣惱", "氣頭上",
        "悶氣", "火氣", "怨氣", "賭氣", "嘔氣", "出氣", "受氣", "發脾氣",
        "很氣", "好氣", "超氣", "太氣", "真氣", "有夠氣", "更氣", "最氣", "又氣", "越氣", "被氣", "在氣",
    ];

    private static List<string> ResolveValueTags(string text)
    {
        var tags = new List<string>();
        if (ContainsAny(text, "不公平", "委屈", "誤會")) tags.Add("FAIRNESS");
        if (ContainsAny(text, "不敢", "壓力", "主管")) tags.Add("RESPECT");
        if (ContainsAny(text, "慢慢", "陪", "聽")) tags.Add("GENTLE_COMPANY");
        if (ContainsAny(text, "省錢", "存錢", "花費")) tags.Add("FINANCIAL_STABILITY");
        return tags.Distinct().ToList();
    }

    private static List<string> ResolveInterestTags(string text)
    {
        var tags = new List<string>();
        if (ContainsAny(text, "電影", "動畫", "影集")) tags.Add("MOVIE");
        if (ContainsAny(text, "咖啡", "早餐")) tags.Add("FOOD");
        if (ContainsAny(text, "散步", "運動", "健身")) tags.Add("EXERCISE");
        if (ContainsAny(text, "程式", "coding", "工程師")) tags.Add("CODING");
        if (ContainsAny(text, "讀書", "學習")) tags.Add("LEARNING");
        return tags.Distinct().ToList();
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        return keywords.Any(text.Contains);
    }

    // ── 「真的有這個感覺」的判斷 ──

    /// <summary>
    /// 這些詞裡有沒有任何一個是「真的在說自己有這個感覺」。
    /// 一個詞可能出現好幾次，只要有一次通過就算（「不累…才怪，累死了」）。
    /// </summary>
    private static bool Feels(string text, params string[] words)
    {
        foreach (var word in words)
        {
            for (var at = text.IndexOf(word, StringComparison.Ordinal);
                 at >= 0;
                 at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                if (IsInsideAnotherWord(text, at, word)) continue;
                if (IsDenied(text, at, word)) continue;
                return true;
            }
        }

        return false;
    }

    /// <summary>這些詞裡有沒有任何一個是被否定掉的（「不開心」之於「開心」）。</summary>
    private static bool Denies(string text, params string[] words)
    {
        foreach (var word in words)
        {
            for (var at = text.IndexOf(word, StringComparison.Ordinal);
                 at >= 0;
                 at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                if (!IsInsideAnotherWord(text, at, word) && IsDenied(text, at, word)) return true;
            }
        }

        return false;
    }

    // 緊貼在詞前面的否定說法。只看「緊貼」的：中間隔了別的字就不猜（「不只累」是累）。
    // 以「不」「沒」結尾的說法（並不、一點都不、從沒…）不用列，單字那兩個已經涵蓋。
    //
    // 刻意不收的兩種：
    //   · 「別」——會把「特別累」判成不累
    //   · 「不要」「別」這種勸人的話——「告訴自己不要哭」「朋友叫我不要難過」，
    //     被勸的人正在哭、正在難過。當成否定會把最需要被接住的貼文標成平靜。
    private static readonly string[] Negators =
    [
        "不", "沒",
        "沒有", "沒在", "沒很", "沒太", "沒那麼", "沒什麼", "沒被",
        "沒有很", "沒有太", "沒有那麼", "沒有在", "沒有被", "沒有真的",
        "不會", "不太", "不再", "不算", "不用", "不必", "不需要", "不至於", "不覺得",
        "不怎麼", "不那麼", "不會很", "不會太", "不會那麼", "不會被", "不用被",
        "不是", "不是很", "不是太", "不是那麼", "不是在", "不是真的",
        // 隔著幾個字的否定：「沒有讓我失望」「沒什麼好擔心的」「不用再加班」
        "沒讓我", "沒讓人", "沒有讓我", "沒有讓人", "不讓我", "不讓人", "不會讓我", "不會讓人",
        "沒什麼好", "沒有什麼好", "不用再", "不必再",
    ];

    // 否定的否定是肯定：「不得不加班」是加班，「很難不生氣」是生氣，「沒有不開心」是開心。
    private static readonly string[] NegationCancellers =
    [
        "不得", "不能", "不會", "不可能", "沒有", "不是", "無法", "沒辦法", "沒法", "很難", "怎能", "怎麼能", "哪能",
    ];

    // 「忍住沒哭」「忍著不哭」：有那個感覺，只是忍著。
    private static readonly string[] HoldingBack = ["忍住", "忍著", "憋住", "憋著"];

    // 前面的否定被後面推翻：「說不生氣是騙人的」「不累才怪」。
    private static readonly string[] TakeBacks = ["是騙人", "才怪", "是假的", "怎麼可能"];

    // 接在詞後面的否定：「開心不起來」「壓力不大」。
    private static readonly string[] TrailingDenials = ["不起來", "不大"];

    private static bool IsNegated(string text, int at)
    {
        foreach (var negator in Negators)
        {
            var start = at - negator.Length;
            if (start < 0 || string.CompareOrdinal(text, start, negator, 0, negator.Length) != 0) continue;

            // 只有「不…」這種單純的否定前面再接一個否定，才算雙重否定
            if (negator == "不" && NegationCancellers.Any(c => EndsAt(text, start, c))) return false;
            if (HoldingBack.Any(h => EndsAt(text, start, h))) return false;

            // 「不是…」前面是這些字的時候不是否定：
            //   · 「是不是太累了」在問、「要不是很累」是假設，兩種都表示其實有
            //   · 「還不是加班害的」是反問，也是有。但「還不是很累」是「還沒有很累」，
            //     所以「還」只對單獨的「不是」算例外
            if (start > 0 && negator.StartsWith("不是", StringComparison.Ordinal))
            {
                var before = text[start - 1];
                if (before is '是' or '要') continue;
                if (before == '還' && negator == "不是") continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// 這個詞在這裡是被否定掉的：前面有否定（而且沒有被後面推翻），或後面直接接否定。
    /// </summary>
    private static bool IsDenied(string text, int at, string word)
    {
        var after = at + word.Length;
        if (TrailingDenials.Any(d => StartsAt(text, after, d))) return true;
        return IsNegated(text, at) && !IsTakenBack(text, after);
    }

    private static bool IsTakenBack(string text, int after)
    {
        // 只看同一句裡緊接著的幾個字，免得被下一句的話影響
        var end = Math.Min(text.Length, after + 8);
        for (var i = after; i < end; i++)
        {
            if (char.IsLetterOrDigit(text[i])) continue;
            end = i;
            break;
        }

        var rest = text.AsSpan(after, end - after);
        foreach (var phrase in TakeBacks)
        {
            if (rest.Contains(phrase, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static bool StartsAt(string text, int start, string value)
        => start + value.Length <= text.Length && string.CompareOrdinal(text, start, value, 0, value.Length) == 0;

    // ── 對某個人生氣、喜歡某個人 ──

    private const string Persons = "我你妳他她";

    // 「氣」當動詞用的時候，前面通常是這些字（主詞或副詞），或者根本沒有字。
    // 用「前面是什麼」來認，而不是列出不算的詞：以「氣」結尾的名詞太多了
    // （天氣、運氣、人氣、才氣、力氣…），「今天天氣我很喜歡」不能因為後面接了「我」就變成生氣。
    private const string BeforeAngryVerb = "我你妳他她們很好真超還也都就在會要想是只又更最";

    /// <summary>「氣他」「氣我」「氣自己」：對一個人生氣。</summary>
    private static bool IsAngryAtSomeone(string text)
    {
        for (var at = text.IndexOf('氣'); at >= 0; at = text.IndexOf('氣', at + 1))
        {
            var after = at + 1;
            var atPerson = (after < text.Length && Persons.Contains(text[after])) || StartsAt(text, after, "自己");
            if (!atPerson) continue;

            var standsAlone = at == 0 || !char.IsLetter(text[at - 1]) || BeforeAngryVerb.Contains(text[at - 1]);
            if (standsAlone && !IsNegated(text, at)) return true;
        }

        return false;
    }

    /// <summary>
    /// 喜歡的是一個人：「喜歡他」「喜歡上她了」「有一個喜歡的人」。
    /// 「喜歡他們家的拉麵」不算。
    /// </summary>
    private static bool LikesSomeone(string text)
    {
        // 不收「喜歡一個人」：「我喜歡一個人旅行」是喜歡獨處
        if (ContainsAny(text, "喜歡的人", "喜歡的對象", "喜歡上一個人")) return true;

        for (var at = text.IndexOf("喜歡", StringComparison.Ordinal);
             at >= 0;
             at = text.IndexOf("喜歡", at + 1, StringComparison.Ordinal))
        {
            var after = at + 2;
            if (after < text.Length && text[after] == '上') after++;
            if (after >= text.Length || !Persons.Contains(text[after])) continue;
            if (after + 1 < text.Length && text[after + 1] == '們') continue;
            return true;
        }

        return false;
    }

    private static bool EndsAt(string text, int end, string value)
        => end >= value.Length && string.CompareOrdinal(text, end - value.Length, value, 0, value.Length) == 0;

    // 這個字只是另一個不相干的詞的一部分。
    private static readonly Dictionary<string, string[]> UnrelatedCompounds = new()
    {
        ["累"] = ["累積", "累計", "累進", "累加", "積累", "月累", "連累", "拖累"],
        ["怒"] = ["怒放"],   // 心花怒放
        ["哭"] = ["笑到哭", "笑哭", "哭笑不得"],
        ["無力"] = ["無力償還", "無力負擔"],
        ["壓力"] = ["壓力鍋"],
        ["加班"] = ["加班費"],
        // 「麻煩同事幫我代班」是客氣話；「今天工作好麻煩」才是煩
        ["煩"] = ["麻煩你", "麻煩妳", "麻煩您", "麻煩他", "麻煩她", "麻煩大家", "麻煩同事", "麻煩主管", "麻煩客戶", "麻煩幫", "麻煩了"],
        ["崩潰"] = ["笑到崩潰"],
        ["喘不過氣"] = ["笑到喘不過氣"],
    };

    // 以「氣」結尾的說法後面接這些字時，講的不是生氣：
    // 很氣派、好氣色、好氣質、很氣餒、生氣勃勃、真氣功……
    private const string NotAngerAfterQi = "派餒色質氛勢場息溫候象味魄概度量壓泡球喘管功定勃墊流體";

    // 這些字後面接「氣」是另一個詞（冷氣、天氣、脾氣、小氣…），
    // 所以「冷氣壞了」「天氣到了冬天」「他小氣到不行」裡的「氣壞、氣到」不是在生氣。
    //
    // 刻意不收「人、才、大」：這幾個字後面的「氣」多半是動詞——
    // 「令人氣憤」「被家人氣到」「剛才氣死我了」，比「人氣到了高峰」常見得多。
    private const string NounBeforeQi = "冷暖空天脾運力口語勇客帥神香手名景電節元志士骨風福小";

    // 例外：那個字其實是前一個詞的結尾，「氣」還是動詞。
    //   · 「今天氣死了」「昨天氣到睡不著」的「天」是日子，不是天氣
    //   · 「被奧客氣死」的「客」是客人，不是客氣
    //   · 「被護士氣哭」的「士」是人，不是士氣
    private static readonly Dictionary<char, string> EndsAnEarlierWord = new()
    {
        ['天'] = "今昨明每整那這前後當白半幾",
        ['客'] = "奧顧乘房旅遊常貴",
        ['士'] = "護女男人博碩紳",
    };

    private static bool BelongsToANounEndingInQi(string text, int at)
    {
        if (at == 0 || !NounBeforeQi.Contains(text[at - 1])) return false;

        var endsAnEarlierWord = at >= 2
            && EndsAnEarlierWord.TryGetValue(text[at - 1], out var before)
            && before.Contains(text[at - 2]);
        return !endsAnEarlierWord;
    }

    private static bool IsInsideAnotherWord(string text, int at, string word)
    {
        if (word.StartsWith('氣') && BelongsToANounEndingInQi(text, at)) return true;

        if (UnrelatedCompounds.TryGetValue(word, out var compounds))
        {
            foreach (var compound in compounds)
            {
                var start = at - compound.IndexOf(word, StringComparison.Ordinal);
                if (start >= 0 && start + compound.Length <= text.Length
                    && string.CompareOrdinal(text, start, compound, 0, compound.Length) == 0)
                {
                    return true;
                }
            }
        }

        var after = at + word.Length;
        if (after >= text.Length) return false;
        if (word.EndsWith('氣') && NotAngerAfterQi.Contains(text[after])) return true;
        return word.EndsWith('煩') && text[after] == '惱';   // 好煩惱：是擔心，不是生氣
    }
}
