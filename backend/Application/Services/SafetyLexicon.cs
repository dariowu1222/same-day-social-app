// 自動生成，請勿手改。改詞請編輯 shared/lexicon/safety-lexicon.json 後執行 node shared/lexicon/generate.mjs
namespace SameDaySocialApp.Application.Services;

public static class SafetyLexicon
{
    public static readonly string[] AbuseZh = { "白癡", "白痴", "智障", "智缺", "低能", "弱智", "腦殘", "腦缺", "沒大腦", "豬腦", "蠢貨", "蠢蛋", "笨蛋", "笨豬", "二百五", "北七", "智商欠費", "傻逼", "傻屄", "沙比", "二逼", "沒腦", "幹你娘", "幹妳娘", "幹您娘", "幹你媽", "幹你老師", "操你媽", "肏你媽", "草泥馬", "雞掰", "機掰", "機八", "雞巴", "靠北", "靠杯", "靠腰", "媽的", "他媽的", "你媽的", "衝三小", "死全家", "你全家", "不得好死", "廢物", "廢柴", "垃圾", "人渣", "敗類", "賤人", "賤貨", "下賤", "婊子", "騷貨", "綠茶婊", "心機婊", "王八蛋", "混蛋", "混帳", "雜種", "狗東西", "狗娘養的", "變態", "神經病", "醜八怪", "醜女", "醜男", "死肥豬", "肥豬", "死胖子", "矮子", "恐龍妹", "殘廢", "去死", "死一死", "你去死", "滾蛋", "滾開", "死開", "全家死光" };
    public static readonly string[] AbuseEn = { "sb", "gy", "nc", "zz", "lj", "fw", "2b", "nmsl", "cnm", "wcnm", "mdzz", "wtf", "fuck", "shit" };
    public static readonly string[] BlockPii = { "地址", "身分證", "車牌", "肉搜", "加密貨幣", "借錢", "投資群" };
    public static readonly string[] BlockViolence = { "殺了", "打死", "去死", "自殺教學", "割腕", "性騷擾" };
    public static readonly string[] WarnEmotion = { "恨死", "爛公司", "垃圾", "氣死", "崩潰" };

    /// <summary>可能跟自傷有關的字詞。只用來收斂提示（例如不顯示道謝卡），不是危機偵測。</summary>
    public static readonly string[] SelfHarm = { "想死", "好想死", "不想活", "活不下去", "撐不下去", "自殺", "輕生", "尋死", "自殘", "傷害自己", "結束生命", "結束自己", "了結自己", "一了百了", "想消失", "消失就好", "不想醒來", "割腕", "跳樓", "燒炭", "上吊", "吞藥", "安眠藥", "想去死", "不想再活", "死了算了", "死掉算了", "不如死了", "乾脆死掉", "活著好累", "活著沒意義", "活著沒有意義", "不想存在", "離開這個世界", "撐不住", "想不開", "想解脫", "尋短", "自我了斷", "遺書", "自傷", "割手", "想跳下去", "不要醒來", "自鯊", "紫砂", "想鼠" };
    public static readonly string[] SelfHarmEn = { "kms", "kill myself", "suicide", "unalive" };

    /// <summary>簡體字逐字轉繁體的對照（企劃定稿，只涵蓋詞表裡會出現的字）。只用來比對，不寫回原文。</summary>
    private static readonly Dictionary<char, char> SimplifiedToTraditional = new()
    {
        ['杀'] = '殺', ['轻'] = '輕', ['寻'] = '尋', ['残'] = '殘', ['伤'] = '傷', ['结'] = '結', ['烧'] = '燒', ['楼'] = '樓', ['药'] = '藥', ['撑'] = '撐', ['开'] = '開', ['脱'] = '脫', ['书'] = '書', ['鲨'] = '鯊', ['这'] = '這', ['个'] = '個', ['离'] = '離', ['义'] = '義', ['没'] = '沒', ['着'] = '著', ['干'] = '乾', ['断'] = '斷', ['遗'] = '遺', ['来'] = '來',
    };

    private static readonly string[] SelfHarmNormalized =
        SelfHarm.Concat(SelfHarmEn).Select(NormalizeForMatch).Distinct().ToArray();

    /// <summary>
    /// 比對前先正規化（企劃定稿）：去掉空白與標點、簡體逐字轉繁體、英文轉小寫——
    /// 「想 死」「想.死」「自杀」「KMS」「kill myself」都抓得到。
    /// </summary>
    public static bool MentionsSelfHarm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var normalized = NormalizeForMatch(text);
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
