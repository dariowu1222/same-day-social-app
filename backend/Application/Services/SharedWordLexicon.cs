namespace SameDaySocialApp.Application.Services;

/// <summary>
/// 配對卡理由裡那句「你們今天都提到「加班」」。
///
/// 為什麼需要：原本的理由是照事件類型選的固定句，兩個人只要都被歸到「工作壓力」，
/// 不管各自寫了什麼，卡片上都是同一句。使用者看不出這個人跟自己哪裡有關。
///
/// 做法刻意選最笨的那一種——同一個詞在兩則原文裡都出現才算，由程式比對字串，
/// 不讓模型造句。理由會出現在陌生人的卡片上，寫錯比寫得普通嚴重得多：
/// 普通的句子只是沒加分，編出來的共同點會讓人覺得被騙。
///
/// 幾條不能鬆的規則，全部有測試釘住：
/// 1. 詞要逐字出現在兩邊，不做同義詞（「淋雨」不會被當成「下雨」）。
/// 2. 動詞是「提到」，不是「都在」。對方寫「今天不用加班」一樣算提到，句子仍然為真。
/// 3. 生病、分手、過世這類事不當話題：這些詞不進詞表，而且任何一邊的內容
///    出現 SensitiveMarkers 裡的字，整對就不引用，退回原本的固定句。
/// 4. 最多兩個詞。再多卡片上那一條會折成三行。
///
/// 詞表認不到的說法（「留下來趕工」其實是加班）不在這裡處理，那要靠 AI 分析補，
/// 是之後的事。認不到就退回固定句，不會錯，只是少一次加分。
/// </summary>
public static class SharedWordLexicon
{
    public const int MaxWords = 2;

    /// <summary>
    /// Question：這個詞當話題時的破冰問題，沒有就用原本照事件類型選的句子。
    /// NotIn：這個詞出現在這些字串裡時不算（「很機車」不是在講機車）。
    /// </summary>
    internal sealed record Entry(string Word, string? Question = null, string[]? NotIn = null);

    internal static readonly Entry[] Lexicon =
    [
        // 工作
        new("加班", "你今天加班到幾點？"),
        new("開會", "今天的會開了多久？"),
        new("會議"),
        new("主管", "你的主管是什麼樣的人？"),
        new("老闆"),
        new("同事", "你跟同事平常會一起吃飯嗎？"),
        new("客戶"),
        new("報告"),
        new("簡報"),
        new("面試"),
        new("下班", "你下班後第一件事通常是什麼？"),
        new("上班"),
        new("請假"),
        new("出差"),
        new("薪水"),
        new("離職"),
        new("遲到"),
        new("值班"),
        new("輪班"),
        new("夜班"),
        new("打工"),
        new("實習"),
        new("專案"),

        // 學業
        new("考試", "你在準備的是什麼考試？"),
        new("期中考"),
        new("期末考"),
        new("段考"),
        new("作業"),
        new("論文"),
        new("上課"),
        new("翹課"),
        new("教授"),
        new("老師"),
        new("同學"),
        new("畢業"),
        new("社團"),
        new("補習"),
        new("讀書"),
        new("圖書館"),
        new("選課"),
        new("宿舍"),
        new("開學"),

        // 天氣
        new("下雨", "你今天有帶傘嗎？"),
        new("淋雨", "淋完雨之後，有先洗個熱水澡嗎？"),
        new("雨天", "雨天你喜歡待在哪裡？"),
        new("颱風", "颱風天你都怎麼過？"),
        new("太陽"),
        new("寒流"),
        new("彩虹"),
        new("夕陽", "你今天看到的夕陽是什麼顏色？"),
        new("月亮"),
        new("星星"),
        new("好熱"),
        new("好冷"),
        new("帶傘"),

        // 交通
        new("捷運", "你搭捷運的時候都在做什麼？"),
        new("公車"),
        new("火車"),
        new("高鐵"),
        new("塞車", "塞車的時候你都聽什麼？"),
        new("騎車"),
        new("機車", NotIn: ["很機車", "超機車", "好機車", "真機車", "有夠機車", "太機車"]),
        new("開車"),
        new("通勤", "你通勤要多久？"),
        new("走路"),
        new("迷路"),
        new("計程車"),
        new("腳踏車"),
        new("機場"),

        // 吃的喝的
        new("咖啡", "你今天喝的是哪一種咖啡？"),
        new("奶茶", "你的奶茶固定點什麼甜度？"),
        new("珍奶", "你的珍奶固定點什麼甜度？"),
        new("手搖", "你的手搖固定點什麼？"),
        new("早餐", "你今天早餐吃了什麼？"),
        new("午餐", "你今天午餐吃了什麼？"),
        new("晚餐", "你今天晚餐吃了什麼？"),
        new("宵夜", "你的宵夜首選是什麼？"),
        new("便當"),
        new("泡麵", "你最常煮哪一種泡麵？"),
        new("火鍋", "你吃火鍋一定要加什麼？"),
        new("拉麵"),
        new("蛋糕"),
        new("甜點", "你最近吃到最喜歡的甜點是什麼？"),
        new("冰淇淋"),
        new("啤酒"),
        new("煮飯", "你最拿手的一道菜是什麼？"),
        new("外送"),
        new("便利商店", "你在便利商店最常買什麼？"),
        new("超商", "你在超商最常買什麼？"),
        new("夜市", "你逛夜市一定會買什麼？"),
        new("早午餐"),
        new("燒烤"),
        new("炸雞"),
        new("鹹酥雞"),
        new("滷肉飯"),
        new("牛肉麵"),
        new("水餃"),
        new("麵包"),
        new("巧克力"),
        new("布丁"),
        new("豆花"),
        new("吐司"),
        new("飯糰"),
        new("壽司"),
        new("披薩"),
        new("漢堡"),
        new("薯條"),

        // 生活
        new("搬家", "搬家最累的是哪一段？"),
        new("打掃"),
        new("大掃除"),
        new("洗衣服"),
        new("倒垃圾"),
        new("洗碗"),
        new("房租"),
        new("房東"),
        new("室友"),
        new("買菜"),
        new("逛街"),
        new("網購"),
        new("包裹"),
        new("停電"),
        new("停水"),
        new("冷氣"),
        new("洗澡"),
        new("泡澡"),
        new("鬧鐘"),
        new("鑰匙"),
        new("錢包"),

        // 休閒
        new("散步", "你平常都去哪裡散步？"),
        new("跑步", "你通常跑多遠？"),
        new("健身", "你最近在練什麼？"),
        new("健身房"),
        new("游泳"),
        new("爬山", "你最近爬了哪一座山？"),
        new("瑜珈"),
        new("瑜伽"),
        new("打球"),
        new("籃球"),
        new("羽球"),
        new("棒球"),
        new("電影", "你最近看了哪一部電影？"),
        new("電影院"),
        new("追劇", "你最近在追哪一部？"),
        new("動漫"),
        new("漫畫"),
        new("小說", "你最近在讀哪一本小說？", NotIn: ["從小說"]),
        new("看書", "你最近在讀哪一本？"),
        new("音樂", "你最近在聽誰的音樂？"),
        new("聽歌", "你最近在聽誰的歌？"),
        new("耳機"),
        new("演唱會"),
        new("唱歌"),
        new("打電動", "你最近在玩什麼遊戲？"),
        new("遊戲", "你最近在玩什麼遊戲？"),
        new("拍照", "你最近拍到最喜歡的一張是什麼？"),
        new("畫畫"),
        new("日記"),
        new("露營"),
        new("旅行", "你最想再去一次的地方是哪裡？"),
        new("出國"),
        new("海邊", "你上一次去海邊是什麼時候？"),
        new("看海"),
        new("河堤", "你常去的是哪一段河堤？"),
        new("公園"),
        new("夜景"),
        new("展覽"),
        new("書店"),
        new("咖啡廳", "你有沒有一間常去的咖啡廳？"),
        new("桌遊"),
        new("烘焙"),
        new("吉他"),
        new("鋼琴"),
        new("跳舞"),
        new("釣魚"),

        // 動物與植物
        new("貓", "你也是會停下來看貓的人嗎？", NotIn: ["熊貓", "貓空", "貓頭鷹", "躲貓貓"]),
        new("貓咪", "你也是會停下來看貓的人嗎？"),
        new("狗狗", "你也是看到狗狗會多看兩眼的人嗎？"),
        new("小狗", "你也是看到小狗會多看兩眼的人嗎？"),
        new("遛狗"),
        new("兔子"),
        new("倉鼠"),
        new("盆栽"),

        // 身邊的人。伴侶相關的詞刻意不放：在配對卡上把「男朋友」標成兩個人的共同點很怪。
        new("家人"),
        new("爸爸"),
        new("媽媽"),
        new("爸媽"),
        new("阿嬤"),
        new("阿公"),
        new("奶奶"),
        new("爺爺"),
        new("外婆"),
        new("外公"),
        new("哥哥"),
        new("姊姊"),
        new("姐姐"),
        new("弟弟"),
        new("妹妹"),
        new("朋友", NotIn: ["男朋友", "女朋友", "小朋友"]),
        new("閨蜜"),
        new("鄰居"),
        new("小孩"),

        // 作息與狀態
        new("失眠", "睡不著的時候，你都做什麼？"),
        new("睡不著", "睡不著的時候，你都做什麼？"),
        new("熬夜", "你熬夜的時候都在做什麼？"),
        new("賴床"),
        new("早起"),
        new("睡過頭"),
        new("午睡"),
        new("補眠"),
        new("發呆", "你最常在哪裡發呆？"),
        new("放空", "你最常在哪裡放空？"),
        new("耍廢", "你耍廢的時候都在做什麼？"),
        new("拖延"),
        new("趕工"),

        // 日子
        new("週末", "你週末通常怎麼過？"),
        new("周末", "你周末通常怎麼過？"),
        new("假日"),
        new("連假"),
        new("放假"),
        new("生日"),
        new("過年"),
        new("跨年"),
        new("聖誕"),
        new("月底"),
        new("星期一"),
        new("週一"),
    ];

    /// <summary>
    /// 任何一邊的內容出現這些字，整對就不引用任何詞。
    ///
    /// 不只是「這些詞不當話題」：有人寫「媽媽住院了」、另一個人寫「媽媽煮了晚餐」，
    /// 卡片上寫「你們今天都提到媽媽」字面上沒錯，但對前者來說很刺。
    /// 寧可少引用，也不要在別人難過的事上面標重點。
    /// </summary>
    internal static readonly string[] SensitiveMarkers =
    [
        "住院", "急診", "手術", "開刀", "化療", "癌", "生病", "確診", "身心科", "憂鬱症", "躁鬱", "恐慌",
        "過世", "去世", "往生", "喪禮", "告別式", "葬",
        "分手", "離婚", "劈腿", "出軌", "失戀", "被甩", "流產",
        "自殺", "自殘", "想死", "不想活",
        "家暴", "性騷擾", "霸凌", "被打",
        "裁員", "資遣", "欠債", "車禍",
    ];

    private static readonly Dictionary<string, Entry> ByWord =
        Lexicon.GroupBy(x => x.Word).ToDictionary(g => g.Key, g => g.First());

    /// <summary>兩則內容都逐字出現的詞，最多 MaxWords 個，照在「我」這一則裡出現的先後排。</summary>
    public static List<string> Find(string? mine, string? theirs)
    {
        if (string.IsNullOrWhiteSpace(mine) || string.IsNullOrWhiteSpace(theirs)) return [];
        if (IsSensitive(mine) || IsSensitive(theirs)) return [];

        var hits = new List<(string Word, int At)>();
        foreach (var entry in Lexicon)
        {
            var at = IndexOf(mine, entry);
            if (at < 0 || IndexOf(theirs, entry) < 0) continue;
            hits.Add((entry.Word, at));
        }

        // 「咖啡廳」和「咖啡」同時中的話只留比較長的，不然會寫成「咖啡廳和咖啡」。
        hits = hits
            .Where(h => !hits.Any(o => o.Word.Length > h.Word.Length && o.Word.Contains(h.Word, StringComparison.Ordinal)))
            .ToList();

        return hits
            // 超過兩個時先留比較長的：字數多的詞通常比較具體（便利商店 > 上班）。
            .OrderByDescending(h => h.Word.Length).ThenBy(h => h.At)
            .Take(MaxWords)
            .OrderBy(h => h.At)
            .Select(h => h.Word)
            .ToList();
    }

    /// <summary>
    /// 理由那一句。詞用「」包起來：新版前端會換成標記，舊版前端照字面顯示也讀得通。
    /// 其他理由句都不能出現「」，前端靠這個分辨（有測試）。
    /// </summary>
    public static string Reason(IReadOnlyList<string> words) =>
        $"你們今天都提到{string.Join("和", words.Select(w => $"「{w}」"))}";

    /// <summary>第一個有配問題的詞的破冰問題；都沒有就回 null，呼叫端用原本的句子。</summary>
    public static string? QuestionFor(IReadOnlyList<string>? words) =>
        words?.Select(w => ByWord.TryGetValue(w, out var e) ? e.Question : null).FirstOrDefault(q => q != null);

    /// <summary>
    /// 卡片上那段「今天想說的話」。
    ///
    /// 平常取開頭 limit 個字。但理由寫了「你們都提到加班」，卡片上的那段話就一定要看得到
    /// 「加班」——不然標記沒有東西可標，使用者會以為理由是編的。所以共同的詞落在
    /// 開頭那一段之外時，改從它所在的那個分句開始取。
    /// </summary>
    public static string Summarize(string content, IReadOnlyList<string>? words, int limit = 42)
    {
        if (content.Length <= limit) return content;

        var first = -1;
        var length = 0;
        foreach (var word in words ?? [])
        {
            var at = ByWord.TryGetValue(word, out var entry) ? IndexOf(content, entry) : content.IndexOf(word, StringComparison.Ordinal);
            if (at < 0 || (first >= 0 && at >= first)) continue;
            first = at;
            length = word.Length;
        }

        if (first < 0 || first + length <= limit) return $"{content[..limit]}...";

        var start = ClauseStart(content, first);
        var end = Math.Min(content.Length, start + limit);
        return $"…{content[start..end]}{(end < content.Length ? "..." : "")}";
    }

    private const string ClauseBreaks = "，。！？；、…\n\r ,.!?;";

    /// <summary>往回找最近的標點，從那個分句的開頭取；十二個字內找不到就只往回退四個字。</summary>
    private static int ClauseStart(string content, int at)
    {
        for (var i = at - 1; i >= 0 && at - i <= 12; i--)
        {
            if (ClauseBreaks.Contains(content[i])) return i + 1;
        }

        return Math.Max(0, at - 4);
    }

    private static bool IsSensitive(string text) =>
        SensitiveMarkers.Any(m => text.Contains(m, StringComparison.Ordinal));

    /// <summary>這個詞第一次「算數」的位置；只出現在 NotIn 的字串裡不算。</summary>
    private static int IndexOf(string text, Entry entry)
    {
        var from = 0;
        while (from <= text.Length - entry.Word.Length)
        {
            var at = text.IndexOf(entry.Word, from, StringComparison.Ordinal);
            if (at < 0) return -1;
            if (!InsideExcluded(text, at, entry)) return at;
            from = at + 1;
        }

        return -1;
    }

    private static bool InsideExcluded(string text, int at, Entry entry)
    {
        foreach (var context in entry.NotIn ?? [])
        {
            // 這個詞在 context 裡可能不只出現一次（躲貓貓），每個位置都要對一次。
            for (var offset = context.IndexOf(entry.Word, StringComparison.Ordinal);
                 offset >= 0;
                 offset = context.IndexOf(entry.Word, offset + 1, StringComparison.Ordinal))
            {
                var begin = at - offset;
                if (begin >= 0 && begin + context.Length <= text.Length
                    && string.CompareOrdinal(text, begin, context, 0, context.Length) == 0)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
