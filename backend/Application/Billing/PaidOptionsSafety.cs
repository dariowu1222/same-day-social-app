using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SameDaySocialApp.Application.Billing;

/// <summary>
/// 付費功能的設定。全部預設關閉：沒寫就跟 main 一模一樣。
/// </summary>
public sealed class PaidOptionsOptions
{
    public const string SectionName = "PaidOptions";

    /// <summary>總開關。關閉時前端看不到任何付費入口，API 回應與沒有這個功能時完全相同。</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 誰來驗證購買憑證。現在只有 "Fake"（假金流，不經過 Google）。
    /// 之後接 Google Play Billing 時新增一個值，權益判斷那一層不用動。
    /// </summary>
    public string Provider { get; set; } = FakeProvider;

    public const string FakeProvider = "Fake";

    /// <summary>
    /// 真的金流。只有列在這裡的才算真的、才准連正式資料庫與外部服務。
    /// 其他任何值（包括打錯字的 "Fakee"、空字串）一律當假金流處理——
    /// 寧可把真的當假的擋下來，也不要讓打錯字的設定繞過防護。
    /// </summary>
    public static readonly IReadOnlyList<string> RealProviders = ["GooglePlay"];

    /// <summary>
    /// Plus 正式開賣的時間。開賣後 90 天內開始訂閱的人鎖價（PM 定案）。
    /// 沒設＝還沒開賣，沒有人鎖價。本機測試由 paid-local 腳本帶入當天。
    /// </summary>
    public DateTimeOffset? LaunchedAt { get; set; }

    public bool UsesFakePayments => !RealProviders.Contains(Provider ?? "", StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 假金流只准寫進本機的資料。
///
/// 為什麼需要這道防護（2026-11-29 查到的）：正式資料庫的連線字串存在開發機的
/// .NET User Secrets 裡，而 User Secrets 是依專案 id 存放的——同一個 repo 開出來的
/// 每一個 git worktree 都是同一個專案 id，所以都讀得到那一份。appsettings.Development.json
/// 裡那個空字串會被 User Secrets 蓋掉，於是在分支上用開發模式啟動後端，
/// 實際連到的是正式 Supabase，而畫面上看不出任何差別。
///
/// 假金流會建立「已付款」的購買紀錄與會員權益。那些東西一旦寫進正式資料庫，
/// 就是真的使用者拿到了沒付錢的權益、真的報表上多了不存在的營收。
/// 所以規則是：付費功能開著、又用假金流，連線字串就必須是空的（檔案儲存模式）
/// 或指向本機。否則後端直接不啟動，並說明原因——讓人當場發現，而不是事後在帳上發現。
///
/// 付費功能關閉時這裡什麼都不做，所以合併回 main 不影響正式環境。
/// 錯誤訊息裡不印主機名稱：這段訊息會出現在 log 與主控台。
/// </summary>
public static class PaidOptionsSafety
{
    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "::1", "[::1]"];

    /// <summary>
    /// 會把資料送到外部、或寫進正式環境的設定。開發機的 User Secrets 裡這幾把都有真的值，
    /// 每個 worktree 都讀得到（2026-11-29 品管查到）：
    ///   Media:ServiceKey   → 上傳的圖片與語音會寫進正式 Supabase Storage
    ///   Smtp:Password      → 會用真的信箱寄信
    ///   Brevo:ApiKey       → 同上，另一個寄信管道
    ///   Ai:ApiKey          → 會把測試內容送到 OpenAI
    ///   Push:FirebaseServiceAccountJsonBase64 → 會發真的推播
    /// 假金流模式下任何一把有值就拒絕啟動，跟資料庫同一套「忘了就擋」。
    /// 登入用的 Google／Facebook 設定不在這裡：那是驗證登入，不會寫進正式環境。
    /// </summary>
    public static readonly IReadOnlyList<string> OutboundSecretKeys =
    [
        "Media:ServiceKey",
        "Smtp:Password",
        "Brevo:ApiKey",
        "Ai:ApiKey",
        "Push:FirebaseServiceAccountJsonBase64",
    ];

    public static void EnsureFakePaymentsStayLocal(IConfiguration configuration, string? connectionString)
    {
        var options = configuration.GetSection(PaidOptionsOptions.SectionName).Get<PaidOptionsOptions>()
                      ?? new PaidOptionsOptions();
        EnsureFakePaymentsStayLocal(options, connectionString);

        if (!options.Enabled || !options.UsesFakePayments) return;

        // 只印設定名稱，不印值
        var present = OutboundSecretKeys.Where(key => !string.IsNullOrWhiteSpace(configuration[key])).ToList();
        if (present.Count > 0)
        {
            throw new InvalidOperationException(
                "付費功能開著而且使用假金流，但以下設定有值，會把測試資料送到正式環境或外部服務："
                + string.Join("、", present)
                + "。請用 paid-local 啟動腳本（它會把這些清空），或把 PaidOptions:Enabled 關掉。");
        }
    }

    public static void EnsureFakePaymentsStayLocal(PaidOptionsOptions options, string? connectionString)
    {
        if (!options.Enabled || !options.UsesFakePayments) return;
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        if (PointsAtThisMachine(connectionString)) return;

        throw new InvalidOperationException(
            "付費功能開著而且使用假金流，但資料庫連線指向遠端主機。假金流只能寫進本機資料，"
            + "不然假的購買紀錄與會員權益會進到正式資料庫。"
            + "要在本機開發付費功能，請用 paid-local 啟動設定（它會把連線字串清空、改用檔案儲存），"
            + "或把 PaidOptions:Enabled 關掉。");
    }

    /// <summary>
    /// 連線字串裡的每一個主機都是本機才算。
    /// 解析不了的一律當成「不是本機」：寧可擋錯，也不要放一條看不懂的連線過去。
    /// </summary>
    internal static bool PointsAtThisMachine(string connectionString)
    {
        string? hosts;
        try
        {
            hosts = new NpgsqlConnectionStringBuilder(connectionString).Host;
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(hosts)) return false;

        // Npgsql 的 Host 可以是逗號分隔的多台，也可以帶 :port
        return hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(host => LocalHosts.Contains(StripPort(host), StringComparer.OrdinalIgnoreCase));
    }

    private static string StripPort(string host)
    {
        if (host.StartsWith('[')) // [::1]:5432
        {
            var end = host.IndexOf(']');
            return end > 0 ? host[..(end + 1)] : host;
        }
        var colons = host.Count(c => c == ':');
        return colons == 1 ? host[..host.IndexOf(':')] : host; // ::1 本身就有冒號，不能切
    }
}
