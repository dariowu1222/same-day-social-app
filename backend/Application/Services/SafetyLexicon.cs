// 自動生成，請勿手改。改詞請編輯 shared/lexicon/safety-lexicon.json 後執行 node shared/lexicon/generate.mjs
namespace SameDaySocialApp.Application.Services;

public static class SafetyLexicon
{
    public static readonly string[] AbuseZh = { "白癡", "白痴", "智障", "智缺", "低能", "弱智", "腦殘", "腦缺", "沒大腦", "豬腦", "蠢貨", "蠢蛋", "笨蛋", "笨豬", "二百五", "北七", "智商欠費", "傻逼", "傻屄", "沙比", "二逼", "沒腦", "幹你娘", "幹妳娘", "幹您娘", "幹你媽", "幹你老師", "操你媽", "肏你媽", "草泥馬", "雞掰", "機掰", "機八", "雞巴", "靠北", "靠杯", "靠腰", "媽的", "他媽的", "你媽的", "衝三小", "死全家", "你全家", "不得好死", "廢物", "廢柴", "垃圾", "人渣", "敗類", "賤人", "賤貨", "下賤", "婊子", "騷貨", "綠茶婊", "心機婊", "王八蛋", "混蛋", "混帳", "雜種", "狗東西", "狗娘養的", "變態", "神經病", "醜八怪", "醜女", "醜男", "死肥豬", "肥豬", "死胖子", "矮子", "恐龍妹", "殘廢", "去死", "死一死", "你去死", "滾蛋", "滾開", "死開", "全家死光" };
    public static readonly string[] AbuseEn = { "sb", "gy", "nc", "zz", "lj", "fw", "2b", "nmsl", "cnm", "wcnm", "mdzz", "wtf", "fuck", "shit" };

    // 自殺方法教學、誘使、販售致死工具（自殺防治法 16、17 條）。唯一會擋的詞表；比對方式見 ModerationService.IsSuicideMethod
    public static readonly string[] SuicideTeach = { "自殺教學", "自殺方法教學", "教你自殺", "教你怎麼自殺", "教大家自殺", "教你燒炭", "教你上吊", "教你割腕", "教你輕生", "燒炭教學", "上吊教學", "割腕教學", "無痛自殺方法", "最不痛的自殺方法", "自殺攻略", "自殺懶人包" };
    public static readonly string[] SuicideSell = { "賣安眠藥", "出售安眠藥", "代購安眠藥", "賣史蒂諾斯", "賣巴拉刈", "賣氰化鉀", "賣氰化物", "自殺用品", "自殺工具包" };
    public static readonly string[] SuicideInciteOthers = { "你去自殺", "你快去自殺", "你怎麼不去自殺", "你乾脆去自殺", "建議你去自殺", "你最好去自殺", "你怎麼不去跳樓", "你乾脆去跳樓", "你去跳樓", "你怎麼不去上吊", "你去上吊", "你怎麼不去燒炭", "你去燒炭", "你去臥軌", "你去撞車", "你去輕生", "你怎麼不去輕生", "你去自鯊", "你怎麼不去自鯊", "你去紫砂" };
    public static readonly string[] SuicideInciteTogether = { "相約自殺", "揪團自殺", "找人一起自殺", "一起自殺", "一起燒炭", "相約輕生", "揪團輕生", "一起輕生", "一起自鯊", "一起紫砂", "揪團紫砂", "一起離開這個世界", "一起結束生命" };
    public static readonly string[] SuicideTeachComboMethod = { "燒炭", "上吊", "割腕", "跳樓", "臥軌", "自殺", "輕生" };
    public static readonly string[] SuicideTeachComboWord = { "手把手教", "一步一步教", "教程", "sop", "懶人包", "攻略", "步驟", "實測有效", "親測", "整理給大家" };
    public static readonly string[] SuicideSellComboItem = { "安眠藥", "史蒂諾斯", "巴拉刈", "氰化鉀", "氰化物", "佐沛眠", "史帝諾斯", "使蒂諾斯", "zolpidem", "stilnox", "宜眠安", "zopiclone", "悠樂丁", "estazolam", "酣樂欣", "halcion", "贊安諾", "xanax", "安定文", "ativan", "煩寧", "valium", "鎮定劑", "鎮靜劑", "睡眠藥", "農藥" };
    public static readonly string[] SuicideSellComboWord = { "現貨", "內洽", "加賴", "+賴", "加line", "+line", "私聊", "歡迎私", "有需要私", "面交", "代買", "幫買", "出售", "販售", "代購", "團購", "私訊" };
    public static readonly string[] SuicideExceptAsk = { "嗎", "?", "？", "教我", "我想知道", "有沒有人", "誰知道", "哪裡買" };
    public static readonly string[] SuicideExceptContext = { "看到", "新聞", "報導", "防治", "檢舉", "不要", "別再", "別去", "好可怕", "好害怕", "如果", "烤肉", "紫砂壺", "小心", "注意", "提醒", "警告", "有人在教" };

    /// <summary>送出前提醒、照常發出、進審核佇列（系統標記）。</summary>
    public static readonly string[] RemindViolence = { "殺了", "打死" };
    public static readonly string[] RemindHarassment = { "肉搜", "你去死", "去死吧", "叫你去死" };
    public static readonly string[] RemindScam = { "借錢", "投資群", "加密貨幣" };

    /// <summary>樹洞用的辱罵窄表（企劃挑過）：只提醒，不進佇列。聊天用 AbuseZh 完整詞表</summary>
    public static readonly string[] AbuseRantZh = { "智缺", "腦缺", "蠢貨", "傻逼", "傻屄", "沙比", "二逼", "操你媽", "肏你媽", "死全家", "全家死光", "賤人", "賤貨", "婊子", "騷貨", "綠茶婊", "心機婊", "雜種", "狗娘養的", "狗東西", "恐龍妹", "你去死" };
    public static readonly string[] AbuseRantEn = { "nmsl", "cnm", "wcnm" };

    /// <summary>「你這個＋辱罵詞」比對前先拿掉的日常物品詞（垃圾桶…）</summary>
    public static readonly string[] DirectedAbuseExceptions = { "垃圾桶", "垃圾袋", "垃圾車", "垃圾分類" };

    /// <summary>「你這個＋這幾個詞」只提醒、不進佇列（朋友間的口頭禪）</summary>
    public static readonly string[] DirectedLightInsults = { "笨蛋", "笨豬", "北七", "白癡", "白痴", "二百五" };

    /// <summary>只提醒，不進佇列。</summary>
    public static readonly string[] RemindOnly = { "地址", "身分證", "車牌" };

    /// <summary>可能跟自傷有關的字詞。只用來收斂提示（例如不顯示道謝卡），不是危機偵測。</summary>
    public static readonly string[] SelfHarm = { "想死", "好想死", "不想活", "活不下去", "撐不下去", "自殺", "輕生", "尋死", "自殘", "傷害自己", "結束生命", "結束自己", "了結自己", "一了百了", "想消失", "消失就好", "不想醒來", "割腕", "跳樓", "燒炭", "上吊", "吞藥", "安眠藥", "想去死", "不想再活", "死了算了", "死掉算了", "不如死了", "乾脆死掉", "活著好累", "活著沒意義", "活著沒有意義", "不想存在", "離開這個世界", "撐不住", "想不開", "想解脫", "尋短", "自我了斷", "遺書", "自傷", "割手", "想跳下去", "不要醒來", "自鯊", "紫砂", "想鼠", "一起去死", "一起解脫", "一起了結" };
    public static readonly string[] SelfHarmEn = { "kms", "kill myself", "suicide", "unalive" };

    /// <summary>簡體字逐字轉繁體的對照（企劃定稿，只涵蓋詞表裡會出現的字）。只用來比對，不寫回原文。</summary>
    internal static readonly Dictionary<char, char> SimplifiedToTraditional = new()
    {
        ['杀'] = '殺', ['轻'] = '輕', ['寻'] = '尋', ['残'] = '殘', ['伤'] = '傷', ['结'] = '結', ['烧'] = '燒', ['楼'] = '樓', ['药'] = '藥', ['撑'] = '撐', ['开'] = '開', ['脱'] = '脫', ['书'] = '書', ['鲨'] = '鯊', ['这'] = '這', ['个'] = '個', ['离'] = '離', ['义'] = '義', ['没'] = '沒', ['着'] = '著', ['干'] = '乾', ['断'] = '斷', ['遗'] = '遺', ['来'] = '來',
    };

    private static readonly string[] SelfHarmNormalized =
        SelfHarm.Concat(SelfHarmEn).Select(NormalizeForMatch).Distinct().ToArray();

    /// <summary>誇飾說法（跳樓大拍賣、笑到想死…）：比對前先從文字裡拿掉，不算自傷</summary>
    public static readonly string[] SelfHarmExceptions = { "笑到想死", "熱到想死", "冷到想死", "尷尬到想死", "丟臉到想死", "羞到想死", "餓到想死", "睏到想死", "無聊到想死", "忙到想死", "尷尬到想去死", "丟臉到想去死", "尷尬到想消失", "丟臉到想消失", "羞到想消失", "熱到不想活", "沒有咖啡活不下去", "沒咖啡活不下去", "沒有手機活不下去", "沒手機活不下去", "沒有網路活不下去", "沒網路活不下去", "笑到撐不住", "跳樓大拍賣", "跳樓拍賣", "跳樓價", "自殺式", "紫砂壺" };
    private static readonly string[] SelfHarmExceptionsNormalized =
        SelfHarmExceptions.Select(NormalizeForMatch).Where(x => x.Length > 0).Distinct().ToArray();

    /// <summary>
    /// 比對前先正規化（企劃定稿）：去掉空白與標點、簡體逐字轉繁體、英文轉小寫——
    /// 「想 死」「想.死」「自杀」「KMS」「kill myself」都抓得到。
    /// </summary>
    public static bool MentionsSelfHarm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var normalized = NormalizeForMatch(text);
        foreach (var phrase in SelfHarmExceptionsNormalized) normalized = normalized.Replace(phrase, "|", StringComparison.Ordinal);
        return SelfHarmNormalized.Any(word => normalized.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// 先做 NFKC（全形英數「ＫＭＳ」轉成半形），再只留字母、數字與中日韓文字，
    /// 其他（空白含全形空白、標點、表情、符號）全部拿掉；簡體字照對照表轉繁體，英文轉小寫。
    /// </summary>
    public static string NormalizeForMatch(string text)
    {
        var folded = text.Normalize(System.Text.NormalizationForm.FormKC);
        var builder = new System.Text.StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (!char.IsLetterOrDigit(ch)) continue;
            builder.Append(SimplifiedToTraditional.TryGetValue(ch, out var traditional) ? traditional : char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }
}
