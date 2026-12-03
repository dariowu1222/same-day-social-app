using System.Text.RegularExpressions;
using SameDaySocialApp.Domain.Enums;

namespace SameDaySocialApp.Application.Services;

/// <summary>內容出現在哪裡。決定哪些規則要擋。</summary>
public enum ModerationScope
{
    /// <summary>樹洞貼文：公開牆</summary>
    RantPost,
    /// <summary>樹洞回應：公開牆</summary>
    RantReply,
    /// <summary>聊天訊息：一對一</summary>
    Chat,
    /// <summary>今日紀錄：只有本人看得到</summary>
    Today,
}

/// <summary>
/// 審核結果。
/// IsBlocked／Code／Message：要退回時才有值，Message 寫具體原因（企劃定稿，跟前端 contentCheck.ts 的 BLOCK_TEXT 同一組文字）。
/// QueueCategory：照常發出，但要寫一筆系統標記進後台審核佇列。
/// SelfHarm：照常發出，回應帶 Warning = SELF_HARM_SUPPORT，前端只給本人看關心卡；也進佇列（最高優先）。
/// </summary>
public sealed record ModerationResult(bool IsBlocked, string? Warning, string? Code, string? Message)
{
    public ReportCategory? QueueCategory { get; init; }
    public bool SelfHarm { get; init; }

    /// <summary>log 用的類別名稱（不含內容）</summary>
    public string? Reason { get; init; }
}

/// <summary>
/// 內容審核（2026-12-02 改「提醒不擋」：研發草案＋法律顧問審查，經理定案）。
///
/// 以前是「詞一出現就整篇退回」，打到的多半是在講自己遭遇的人：「我好想去死」「我又割腕了」
/// 「我被主管性騷擾了」「被投資群騙了」都被擋；而加一個空格就繞得過去。法律與 Google Play
/// 都不要求發文前用關鍵字擋，要求的是檢舉、封鎖和事後管理。所以現在：
///
///   擋（只有這幾種，訊息寫具體原因）
///     - 自殺方法教學、誘使、販售致死工具的明確片語：自殺防治法 16、17 條，平台可被罰。所有地方都擋
///     - 合法的台灣身分證號（含檢查碼）、完整手機號碼、網址：只在樹洞（公開牆）擋。聊天維持前端提醒
///   照常發出＋進後台佇列：暴力口語、肉搜、詐騙詞、對他人的「去死」與「你這個＋辱罵詞」（前端送出前另外提醒）
///   只提醒（前端）：一般辱罵詞——不進佇列，免得「今天倒垃圾」灌滿佇列
///   照常發出＋本人關心卡＋佇列最高優先：自傷自述
///   只提醒（前端）：地址、身分證、車牌等單詞——後端不做任何事
///
/// 詞表的唯一來源是 shared/lexicon/safety-lexicon.json。前端 shared/lib/contentCheck.ts 用同一份詞表、
/// 同一套正規化做送出前的提醒；這裡是最後一道。
/// </summary>
public sealed class ModerationService(Microsoft.Extensions.Logging.ILogger<ModerationService>? logger = null)
{
    public const string SelfHarmWarning = "SELF_HARM_SUPPORT";

    // 比對前只去掉空白和橫線（法律顧問：不要拿掉所有標點，否則兩句之間的數字黏在一起會誤擋）。
    // 「0912 345 678」「0912-345-678」都算；全形的「－」「　」由 NFKC 先轉成半形
    private static readonly Regex NumberSeparators = new(@"[\s\-‐‑–—]", RegexOptions.Compiled);
    private static readonly Regex MobileRegex = new(@"(?<!\d)09\d{8}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex IdRegex = new(@"(?<![A-Za-z0-9])([A-Za-z])([1289]\d{8})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex UrlRegex = new(@"https?://|www\.", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 這兩個要宣告在下面的片語清單之前：靜態欄位照順序初始化，清單初始化時就會用到
    private static readonly Regex SentenceEnd = new(@"(?<=[。!?\n])", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    // 自殺方法：每句只做「NFKC、去空白、簡轉繁、小寫」，不拿掉其他標點（例外詞裡有「?」）
    private static readonly string[] Teach = SentenceNormalized(SafetyLexicon.SuicideTeach);
    private static readonly string[] Sell = SentenceNormalized(SafetyLexicon.SuicideSell);
    private static readonly string[] InciteOthers = SentenceNormalized(SafetyLexicon.SuicideInciteOthers);
    private static readonly string[] InciteTogether = SentenceNormalized(SafetyLexicon.SuicideInciteTogether);
    private static readonly string[] TeachComboMethod = SentenceNormalized(SafetyLexicon.SuicideTeachComboMethod);
    private static readonly string[] TeachComboWord = SentenceNormalized(SafetyLexicon.SuicideTeachComboWord);
    private static readonly string[] SellComboItem = SentenceNormalized(SafetyLexicon.SuicideSellComboItem);
    private static readonly string[] SellComboWord = SentenceNormalized(SafetyLexicon.SuicideSellComboWord);
    private static readonly string[] ExceptAsk = SentenceNormalized(SafetyLexicon.SuicideExceptAsk);
    private static readonly string[] ExceptContext = SentenceNormalized(SafetyLexicon.SuicideExceptContext);
    private static readonly string[] Violence = Normalized(SafetyLexicon.RemindViolence);
    // 進佇列的辱罵只有明確指向他人的（經理定案）：肉搜、你去死…，或「你這個／你這／妳這個」＋辱罵詞。
    // 其他辱罵詞只在前端提醒、不進佇列——否則「今天倒垃圾」會把佇列灌滿
    private static readonly string[] Harassment = Normalized(SafetyLexicon.RemindHarassment);
    // 笨蛋、北七這類輕度詞是朋友間的口頭禪：「你這個笨蛋」只在前端提醒，不進佇列（經理 2026-12-03）
    private static readonly string[] DirectedAbuse = Normalized(
        SafetyLexicon.AbuseZh.Except(SafetyLexicon.DirectedLightInsults)
            .SelectMany(w => new[] { "你這個" + w, "妳這個" + w, "你這" + w, "妳這" + w }));
    private static readonly string[] DirectedAbuseExceptions = Normalized(SafetyLexicon.DirectedAbuseExceptions);
    private static readonly string[] Scam = Normalized(SafetyLexicon.RemindScam);

    public ModerationResult Check(string content) => Check(content, ModerationScope.RantPost);

    public ModerationResult Check(string? content, ModerationScope scope)
    {
        var result = Evaluate(content, scope);
        // 量測：只記位置、處置、類別，不記內容（經理定案先只寫 log）
        if (result.Reason != null)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ModerationService>.Instance,
                "審核命中 scope={Scope} action={Action} reason={Reason}",
                scope, result.IsBlocked ? "block" : result.SelfHarm ? "care" : "queue", result.Reason);
        }
        return result;
    }

    private static ModerationResult Evaluate(string? content, ModerationScope scope)
    {
        if (string.IsNullOrWhiteSpace(content)) return Pass;

        var folded = content.Normalize(System.Text.NormalizationForm.FormKC);
        var normalized = SafetyLexicon.NormalizeForMatch(content);

        // 今日只有本人看得到，不是自殺防治法 16 條講的「刊載」，沒有擋的依據（法律顧問）；
        // 擋到自己的日記只會傷人，例如寫下別人對他說「你怎麼不去自殺」
        if (scope != ModerationScope.Today && FindSuicideMethod(content) is { } kind)
        {
            // 退回文字是企劃定稿（桌面 同頻規格\審核規則-文案.md 第 ② 節），跟前端 contentCheck.ts 的 BLOCK_TEXT 同一組
            return kind switch
            {
                SuicideKind.InciteOthers => Blocked("CONTENT_BLOCKED_SUICIDE_INCITE",
                    "這句話是在叫別人傷害自己，這部分沒辦法發出，就算只是氣話，正在難過的人讀到可能會當真，想表達生氣可以換個說法",
                    "suicide_incite"),
                SuicideKind.InviteTogether => Blocked("CONTENT_BLOCKED_SUICIDE_INVITE",
                    "約別人一起結束生命的話沒辦法發出，你想說的感受還是可以照常寫，只是不要邀別人一起，如果你現在很難受，不用一個人撐著，可以先打給衛福部安心專線 1925",
                    "suicide_invite"),
                // 聊天裡講「這則訊息」，不講「這篇」（品管）
                _ => Blocked("CONTENT_BLOCKED_SUICIDE_METHOD",
                    $"{(scope == ModerationScope.Chat ? "這則訊息" : "這篇")}提到了具體的傷害方法，這部分沒辦法發出，為了不讓正在難過的人看到受影響，請拿掉方法的描述，你想說的感受還是可以照常寫，如果你現在很難受，可以先打給衛福部安心專線 1925",
                    "suicide_method"),
            };
        }

        if (scope is ModerationScope.RantPost or ModerationScope.RantReply)
        {
            var digits = NumberSeparators.Replace(folded, "");
            if (HasValidNationalId(digits))
            {
                return Blocked("CONTENT_BLOCKED_ID_NUMBER", "這篇有一組像身分證字號的號碼，樹洞是公開的，貼出去就收不回來，請拿掉號碼再發", "id_number");
            }
            if (MobileRegex.IsMatch(digits))
            {
                return Blocked("CONTENT_BLOCKED_PHONE", "這篇有一組手機號碼，樹洞是公開的，號碼可能被拿去騷擾或詐騙，請拿掉再發", "phone");
            }
            if (UrlRegex.IsMatch(folded))
            {
                return Blocked("CONTENT_BLOCKED_URL", "樹洞不能放連結，為了避免有人用連結騙點擊或打廣告，拿掉連結就能發出，想分享的內容可以用文字說說看", "url");
            }
        }

        // 聊天是私人通訊、今日只有本人看得到：後端不做自傷判斷、不回 warning、不進佇列、不寫 log。
        // 法律顧問：主動翻看私訊有個資法 20 條、刑法 315-1、通保法 24 條的風險，也會讓求助的人不敢講。
        // 關心卡由前端在送出成功後自己判斷（shared/ui/ContentGuard.tsx showCareIfSelfHarm）。
        // 私訊只有在一方檢舉時才進審核清單（既有的檢舉流程）。
        if (scope is ModerationScope.Chat or ModerationScope.Today) return Pass;

        // 自傷自述（公開牆）：照常發出、只給本人看關心卡，而且一定要進審核清單由人看過——
        // 「詳細描述自己用了什麼方法」可能落入自殺防治法 16 條第 2 款。
        // 先判斷、判斷到就不再看辱罵：「好想去死」含「去死」，但那不是在罵人
        if (SafetyLexicon.MentionsSelfHarm(content))
        {
            return Pass with { Warning = SelfHarmWarning, SelfHarm = true, QueueCategory = ReportCategory.SELF_HARM, Reason = "self_harm" };
        }

        if (Violence.Any(normalized.Contains)) return Queued(ReportCategory.VIOLENCE, "violence");
        if (Scam.Any(normalized.Contains)) return Queued(ReportCategory.SCAM, "scam");
        if (Harassment.Any(normalized.Contains) || DirectedAbuse.Any(WithoutDirectedExceptions(normalized).Contains))
        {
            return Queued(ReportCategory.HARASSMENT, "harassment");
        }

        return Pass;
    }

    /// <summary>
    /// 自殺方法教學、販售、誘使（法律顧問片語 v2，桌面 同頻規格\審核規則-自殺方法片語.md）。
    /// 只擋「教、賣、誘」，「問」和「自述」不擋——擋到求助的人風險最高，寧可漏擋（還有檢舉與審核清單）。
    ///
    /// 先切句（句尾的 。！？ 跟著前一句，「賣安眠藥?」的問號才算得到），每句各自判斷；例外詞只在同一句才算：
    ///   - 同句有轉述／防治／否定（看到、新聞、不要、如果、烤肉…）：三組都不擋
    ///   - 誘使（你去自殺、相約自殺…）：擋。發問不算例外——「有人要相約自殺嗎」仍要擋
    ///   - 販售片語、致死物＋販售詞：擋，發問不算例外（經理定案：「有現貨要嗎」是賣家的說法）
    ///   - 同句有發問（嗎、?、教我、哪裡買…）：教學不擋
    ///   - 教學片語：擋
    ///   - 同句組合：方法詞＋教學詞（燒炭＋步驟）、致死物＋販售詞（史蒂諾斯＋現貨）：擋
    /// </summary>
    internal enum SuicideKind { MethodOrSale, InciteOthers, InviteTogether }

    internal static bool IsSuicideMethod(string content) => FindSuicideMethod(content) != null;

    /// <summary>命中的是哪一類（決定退回文字）；沒命中回 null。照句子順序，第一個命中的為準</summary>
    internal static SuicideKind? FindSuicideMethod(string content)
    {
        var folded = content.Normalize(System.Text.NormalizationForm.FormKC);
        foreach (var raw in SentenceEnd.Split(folded))
        {
            var sentence = SentenceNormalize(raw);
            if (sentence.Length == 0 || ExceptContext.Any(sentence.Contains)) continue;
            if (InciteOthers.Any(sentence.Contains)) return SuicideKind.InciteOthers;
            if (InciteTogether.Any(sentence.Contains)) return SuicideKind.InviteTogether;
            // 販售不套用發問例外（經理定案）：「史蒂諾斯有現貨要嗎」「需要的私訊?」正是賣家的說法
            if (Sell.Any(sentence.Contains)) return SuicideKind.MethodOrSale;
            if (SellComboItem.Any(sentence.Contains) && SellComboWord.Any(sentence.Contains)) return SuicideKind.MethodOrSale;
            if (ExceptAsk.Any(sentence.Contains)) continue;
            if (Teach.Any(sentence.Contains)) return SuicideKind.MethodOrSale;
            if (TeachComboMethod.Any(sentence.Contains) && TeachComboWord.Any(sentence.Contains)) return SuicideKind.MethodOrSale;
        }
        return null;
    }

    /// <summary>NFKC → 去空白 → 簡轉繁 → 小寫。保留標點（跟 SafetyLexicon.NormalizeForMatch 不同）</summary>
    private static string SentenceNormalize(string text)
    {
        var folded = Whitespace.Replace(text.Normalize(System.Text.NormalizationForm.FormKC), "");
        var builder = new System.Text.StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            builder.Append(SafetyLexicon.SimplifiedToTraditional.TryGetValue(ch, out var t) ? t : char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    private static string[] SentenceNormalized(IEnumerable<string> words)
        => words.Select(SentenceNormalize).Where(w => w.Length > 0).Distinct().ToArray();

    /// <summary>
    /// 台灣身分證／居留證號：英文字母 + 9 碼數字，第二碼 1、2（國民）或 8、9（新式居留證），
    /// 而且檢查碼要對。只看格式會把物流單號、學號、產品序號都擋掉。
    /// </summary>
    internal static bool HasValidNationalId(string text)
    {
        foreach (Match m in IdRegex.Matches(text))
        {
            if (IsValidNationalId(m.Groups[1].Value[0], m.Groups[2].Value)) return true;
        }
        return false;
    }

    internal static bool IsValidNationalId(char letter, string nineDigits)
    {
        const string order = "ABCDEFGHJKLMNPQRSTUVXYWZIO";   // 依序對應 10..35
        var index = order.IndexOf(char.ToUpperInvariant(letter));
        if (index < 0 || nineDigits.Length != 9) return false;
        var code = index + 10;
        var sum = code / 10 + code % 10 * 9;
        for (var i = 0; i < 8; i++) sum += (nineDigits[i] - '0') * (8 - i);
        sum += nineDigits[8] - '0';
        return sum % 10 == 0;
    }

    private static readonly ModerationResult Pass = new(false, null, null, null);

    private static ModerationResult Blocked(string code, string message, string reason)
        => new(true, null, code, message) { Reason = reason };

    private static ModerationResult Queued(ReportCategory category, string reason)
        => Pass with { QueueCategory = category, Reason = reason };

    /// <summary>「你這個垃圾桶」不是在罵人：比對「你這個＋辱罵詞」前先把日常物品詞挖掉（企劃）</summary>
    private static string WithoutDirectedExceptions(string normalized)
    {
        foreach (var phrase in DirectedAbuseExceptions) normalized = normalized.Replace(phrase, "|", StringComparison.Ordinal);
        return normalized;
    }

    private static string[] Normalized(IEnumerable<string> words)
        => words.Select(SafetyLexicon.NormalizeForMatch).Where(w => w.Length > 0).Distinct().ToArray();
}
