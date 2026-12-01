using System.Text.RegularExpressions;

namespace SameDaySocialApp.Infrastructure.Media;

/// <summary>
/// Storage 路徑的唯一規則：「判斷還有沒有人在用」「實際送去刪」「孤兒盤點」三處都用這裡，
/// 保證比對的跟刪掉的是同一個字串（品管 2026-12-01）。
///
/// 只接受上傳時會產生的格式：六個位置之一 + 32 碼小寫十六進位 GUID + 白名單副檔名
/// （見 SupabaseMediaStorage.UploadAsync、MediaFolders、MediaContentTypes）。
/// 發文只檢查網址開頭是不是自家 Storage，前綴後面的字串由使用者決定，
/// 所以 rants%2Fx.jpg、rants//x.jpg、rants/./x.jpg 這類變形一律不認——不認就不刪。
/// </summary>
public static partial class MediaPaths
{
    [GeneratedRegex(@"^(avatars|chats|rants)(/thumbs)?/[0-9a-f]{32}\.(jpg|png|webp|gif|webm|m4a|mp3|wav)\z")]
    private static partial Regex Strict();

    /// <summary>
    /// 文字裡夾帶的公開網址（任何 bucket）：抓符合嚴格格式的路徑。結尾不設邊界——這只用來判斷
    /// 「還有人在用」，多認一個只會少刪，不會多刪。
    /// </summary>
    [GeneratedRegex(@"/storage/v1/object/public/[^/\s""'?#]+/((?:avatars|chats|rants)(?:/thumbs)?/[0-9a-f]{32}\.(?:jpg|png|webp|gif|webm|m4a|mp3|wav))")]
    private static partial Regex Embedded();

    private const string PublicMarker = "/storage/v1/object/public/";

    public static bool IsValid(string? path) => path != null && Strict().IsMatch(path);

    /// <summary>
    /// 一個網址欄位 → bucket 內路徑。整個網址必須就是「公開網址 + 合法路徑」（可帶 ? 或 # 尾巴），
    /// 否則回 null。bucket 不比對：只用在「還有沒有人在用」時，多認不會多刪。
    /// </summary>
    public static string? FromUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var at = url.IndexOf(PublicMarker, StringComparison.Ordinal);
        if (at < 0) return null;
        var rest = url[(at + PublicMarker.Length)..];
        var slash = rest.IndexOf('/');
        if (slash <= 0) return null;
        var path = rest[(slash + 1)..].Split('?', '#')[0];
        return IsValid(path) ? path : null;
    }

    /// <summary>自由文字（聊天內容、檢舉快照、通知）裡出現的所有合法路徑</summary>
    public static IEnumerable<string> InText(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains(PublicMarker, StringComparison.Ordinal)) yield break;
        foreach (Match m in Embedded().Matches(text)) yield return m.Groups[1].Value;
    }
}
