using System.Text;
using System.Text.RegularExpressions;

namespace SameDaySocialApp.Application.Services;

/// <summary>App 自己的程式出錯時，前端送來的一筆回報。欄位全部當成不可信的輸入。</summary>
public sealed class ClientErrorReport
{
    public string? Kind { get; set; }
    public string? Name { get; set; }
    public string? Message { get; set; }
    public string? Stack { get; set; }
    public string? Route { get; set; }
    public string? AppVersion { get; set; }
    public string? Build { get; set; }
    public string? Platform { get; set; }
}

/// <summary>整理過、可以寫進紀錄的一筆。</summary>
public sealed record ClientErrorEntry(
    string Kind,
    string Name,
    string Message,
    string Stack,
    string Route,
    string AppVersion,
    string Build,
    string Platform,
    string Device);

public enum ClientErrorAdmission
{
    /// <summary>記下來。</summary>
    Logged,

    /// <summary>記下來，而且這一筆剛好用完這個小時的額度——呼叫端要多記一行說明後面會被丟掉。</summary>
    LoggedAndCapReached,

    /// <summary>這個小時的額度用完了，丟掉。</summary>
    Dropped,
}

/// <summary>
/// 前端錯誤回報的收件處。
///
/// 為什麼需要：App 在使用者手機上壞掉（整頁白掉、按了沒反應）的時候，後端完全不會知道——
/// 請求根本沒送出來。上線前後最需要知道的偏偏是這一種。
///
/// 刻意做得很小：
///   · 不建資料表，只寫一行伺服器紀錄（跟其他紀錄一樣在 Render 後台看、有設 OTLP 就一起送出去）
///   · 不帶登入憑證、不記是誰。要知道的是「哪裡壞了、哪一版、哪種手機」，不是「誰遇到」
///   · 訊息與堆疊在這裡再清一次：前端是使用者手上的程式，送什麼來都有可能
///
/// 這是一個不用登入就能打的端點，所以有三道限制：單筆大小（8 KB）、
/// 每個來源每分鐘的次數（Program.cs 的限流）、全站每小時寫進紀錄的筆數（這裡）。
/// 第三道是為了紀錄量：就算有人換很多來源一起打，一小時最多也只多出這麼多行。
/// </summary>
public sealed partial class ClientErrorIntake
{
    public const string RatePolicy = "client-error";
    public const int MaxBodyBytes = 8 * 1024;
    public const int HourlyCap = 300;

    internal const int MaxMessageLength = 300;
    internal const int MaxStackLength = 1500;
    internal const int MaxStackFrames = 12;
    internal const int MaxRouteLength = 80;

    // 遮蔽用的比對規則在很長的字串上會變成平方級的運算（8 KB 全是同一個字要算四分之一秒）。
    // 這是不用登入就能打的端點，所以一律先截短再比對——反正最後只留幾百個字。
    internal const int MaxMessageScan = 600;
    internal const int MaxFrameScan = 400;
    internal const int MaxStackLinesScanned = 200;

    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly object gate = new();
    private DateTimeOffset windowStart = DateTimeOffset.MinValue;
    private int inWindow;

    /// <summary>這一筆要不要寫進紀錄。只有真的要寫的才來問，空的回報不佔額度。</summary>
    public ClientErrorAdmission Admit(DateTimeOffset now)
    {
        lock (gate)
        {
            if (now - windowStart >= Window || now < windowStart)
            {
                windowStart = now;
                inWindow = 0;
            }

            if (inWindow >= HourlyCap) return ClientErrorAdmission.Dropped;

            inWindow++;
            return inWindow == HourlyCap
                ? ClientErrorAdmission.LoggedAndCapReached
                : ClientErrorAdmission.Logged;
        }
    }

    /// <summary>
    /// 把一筆回報整理成可以寫進紀錄的樣子。沒有任何可用內容時回 null。
    ///
    /// 每個欄位都有長度上限，而且壓成單行：紀錄是一行一筆，
    /// 讓外面送進來的字串自己帶換行，就等於讓人可以偽造紀錄。
    /// </summary>
    public static ClientErrorEntry? Sanitize(ClientErrorReport? report, string? userAgent)
    {
        if (report == null) return null;

        var message = Head(SingleLine(report.Message), MaxMessageScan);
        message = Truncate(ShortenUrls(Redact(message, digits: true)), MaxMessageLength);
        var stack = CleanStack(report.Stack);
        if (message.Length == 0 && stack.Length == 0) return null;

        return new ClientErrorEntry(
            Kind: report.Kind is "error" or "unhandledrejection" ? report.Kind : "other",
            Name: Token(report.Name, 60, fallback: "Error"),
            Message: message,
            Stack: stack,
            Route: CleanRoute(report.Route),
            AppVersion: Token(report.AppVersion, 20, fallback: "?"),
            Build: Token(report.Build, 12, fallback: "?"),
            Platform: report.Platform is "android" or "ios" or "web" ? report.Platform : "other",
            Device: DescribeDevice(userAgent));
    }

    // ── 各欄位的整理 ──

    /// <summary>只留字母、數字與 . _ - +。版本號、錯誤類別名稱這種欄位不需要別的字元。</summary>
    internal static string Token(string? value, int max, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;

        var sb = new StringBuilder(Math.Min(value.Length, max));
        foreach (var c in value)
        {
            if (sb.Length >= max) break;
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+') sb.Append(c);
        }
        return sb.Length == 0 ? fallback : sb.ToString();
    }

    /// <summary>
    /// 只留路徑本身：問號後面的參數丟掉（聊天室代碼在那裡），看起來像代碼的段落換成 :id。
    /// 這個 App 的固定路徑只有英文字母與連字號，所以帶數字或底線的段落一定是某個東西的代碼。
    /// </summary>
    internal static string CleanRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return "/";

        var path = route.Trim();
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];

        var sb = new StringBuilder();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (sb.Length >= MaxRouteLength) break;
            sb.Append('/');
            sb.Append(IsStaticSegment(segment) ? segment : ":id");
        }

        return sb.Length == 0 ? "/" : Truncate(sb.ToString(), MaxRouteLength);
    }

    private static bool IsStaticSegment(string segment)
    {
        if (segment.Length > 24) return false;
        foreach (var c in segment)
        {
            if (!(char.IsAsciiLetter(c) || c == '-')) return false;
        }
        return true;
    }

    /// <summary>
    /// 堆疊只留「在哪一個檔案的哪一行」。
    ///
    /// Chrome 的堆疊開頭是把錯誤訊息再寫一次，訊息已經另外收了（而且遮過），這裡不能再留一份：
    /// 位置的數字是不遮的——壓縮過的程式一行可以有上百萬個字元，那些數字就是位置——
    /// 所以混進來的訊息行裡如果有電話號碼，就會原樣留下。
    /// 因此不是「看起來像」就收，而是要長得完全是一行位置才收。
    ///
    /// 網址只留檔名與行列：主機、路徑、參數對除錯沒有幫助，參數還可能帶著不該留下的東西。
    /// </summary>
    internal static string CleanStack(string? stack)
    {
        if (string.IsNullOrWhiteSpace(stack)) return "";

        var lines = new List<string>();
        foreach (var raw in stack.Split('\n'))
        {
            if (lines.Count >= MaxStackLinesScanned) break;

            var line = Head(SingleLine(raw), MaxFrameScan);
            if (line.Length > 0) lines.Add(line);
        }

        // Chrome：「at fn (網址:行:列)」。有任何一行是這個格式，就只收這個格式——
        // 這時候帶 @ 的行一定是訊息（裡面有信箱之類的），不是位置。
        var frames = lines.Where(line => ChromeFrame().IsMatch(line)).ToList();
        // Safari／Firefox：「fn@網址:行:列」，堆疊裡本來就沒有訊息行
        if (frames.Count == 0) frames = lines.Where(line => SafariFrame().IsMatch(line)).ToList();

        var cleaned = frames
            .Take(MaxStackFrames)
            // 先遮再縮：縮完之後 Safari 的「fn@檔名.js」長得像信箱，會被誤遮
            .Select(line => Truncate(ShortenUrls(Redact(line, digits: false)), 160));

        return Truncate(string.Join(" | ", cleaned), MaxStackLength);
    }

    /// <summary>從 User-Agent 只取出系統與瀏覽器核心的大版號，例如「Android 13 Chrome 124」。</summary>
    internal static string DescribeDevice(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return "";
        if (userAgent.Length > 400) userAgent = userAgent[..400];

        var parts = new List<string>(2);

        var android = AndroidVersion().Match(userAgent);
        var ios = IosVersion().Match(userAgent);
        if (android.Success) parts.Add("Android " + android.Groups[1].Value);
        else if (ios.Success) parts.Add("iOS " + ios.Groups[1].Value);

        var chrome = ChromeVersion().Match(userAgent);
        var safari = SafariVersion().Match(userAgent);
        if (chrome.Success) parts.Add("Chrome " + chrome.Groups[1].Value);
        else if (safari.Success) parts.Add("Safari " + safari.Groups[1].Value);

        return string.Join(' ', parts);
    }

    // ── 共用的小工具 ──

    /// <summary>控制字元與各種換行都換成空白，連續空白併成一個。</summary>
    internal static string SingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var sb = new StringBuilder(value.Length);
        var lastWasSpace = true;   // 開頭的空白直接略過
        foreach (var c in value)
        {
            var isSpace = char.IsControl(c) || char.IsWhiteSpace(c) || c is '\u2028' or '\u2029';
            if (isSpace)
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
            }
            else
            {
                sb.Append(c);
                lastWasSpace = false;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 把可能是個人資料或憑證的片段蓋掉。
    ///
    /// 錯誤訊息大多是瀏覽器自己寫的英文句子，但有幾種會把資料的片段帶進來：
    /// 解析 JSON 失敗時會引用一小段內容（用雙引號包著），網址可能帶著參數。
    /// 單引號裡的是屬性名稱（「reading 'nickname'」），那是程式碼、要留著。
    /// </summary>
    internal static string Redact(string value, bool digits)
    {
        if (value.Length == 0) return value;

        value = JwtLike().Replace(value, "[token]");
        value = Email().Replace(value, "[email]");
        value = DoubleQuoted().Replace(value, "\"[…]\"");
        if (digits) value = LongDigits().Replace(value, "[number]");
        return value;
    }

    /// <summary>網址只留最後一段檔名與後面的行列。</summary>
    internal static string ShortenUrls(string value)
        => Url().Replace(value, m =>
        {
            var path = m.Groups["path"].Value;
            var slash = path.LastIndexOf('/');
            var file = slash >= 0 ? path[(slash + 1)..] : path;
            if (file.Length == 0) file = "(root)";
            return file + m.Groups["pos"].Value;
        });

    internal static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..(max - 1)] + "…";

    /// <summary>只取開頭的一段，不加刪節號（給比對之前用的）。</summary>
    private static string Head(string value, int max)
        => value.Length <= max ? value : value[..max];

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}(?:\.[A-Za-z0-9_-]+){0,2}")]
    private static partial Regex JwtLike();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex DoubleQuoted();

    [GeneratedRegex(@"\d{7,}")]
    private static partial Regex LongDigits();

    // 路徑（到問號、井號、冒號、空白或右括號為止）＋可有可無的參數＋可有可無的「:行:列」
    [GeneratedRegex(@"[a-z][a-z0-9+.-]*://(?<path>[^\s)?#:]*(?::\d+(?=/))?[^\s)?#:]*)(?:[?#][^\s):]*)?(?<pos>(?::\d+){0,2})", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    // 結尾一定是「:行:列」（可能包在括號裡），或是瀏覽器內建函式的幾種固定寫法
    [GeneratedRegex(@"^at \S.*?(?::\d+:\d+\)?|\(<anonymous>\)|\(native\)|\(index \d+\))$")]
    private static partial Regex ChromeFrame();

    [GeneratedRegex(@"^[^@]*@(?:\S+:\d+(?::\d+)?|\[native code\])$")]
    private static partial Regex SafariFrame();

    [GeneratedRegex(@"Android (\d+)")]
    private static partial Regex AndroidVersion();

    [GeneratedRegex(@"(?:iPhone|iPad|iPod)[^)]*? OS (\d+)")]
    private static partial Regex IosVersion();

    [GeneratedRegex(@"(?:Chrome|CriOS)/(\d+)")]
    private static partial Regex ChromeVersion();

    [GeneratedRegex(@"Version/(\d+)[^ ]* (?:Mobile/\S+ )?Safari")]
    private static partial Regex SafariVersion();
}
