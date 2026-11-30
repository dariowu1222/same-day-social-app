namespace SameDaySocialApp.Application.Billing;

/// <summary>外觀類別。主題、螢火蟲、聊天背景只有自己看得到；樹洞分身造型別人也看得到。</summary>
public static class AppearanceTypes
{
    public const string Theme = "theme";
    public const string Firefly = "firefly";
    public const string ChatBackground = "chat_bg";
    public const string AvatarStyle = "avatar_style";

    public static readonly IReadOnlyList<string> All = [Theme, Firefly, ChatBackground, AvatarStyle];
}

/// <summary>
/// 一個可以套用的外觀。ProductId 為 null＝免費、人人都有；否則要擁有那個商品。
/// 分身造型的付費款是「整批」賣的：好幾款共用同一個 ProductId，買一批整批都能用。
/// Batch 不是 null 的，跟著那一批一起上架（付費款本身，以及同時加的免費款）。
/// Preview 是前端用來找預覽素材的代號。
/// </summary>
public sealed record AppearanceItem(
    string Id, string Type, string Name, string? ProductId, string Preview, string? Batch = null);

/// <summary>
/// 樹洞分身造型的一批。上架日從 Plus 開賣日（PaidOptions:LaunchedAt）往後推 OffsetMonths 個月。
///
/// 2026-11-29 PM 定案的時間表：
///  ・上架 3 個月後轉成免費款（人人都能用）
///  ・轉免費前 14 天停售
///  ・轉免費當天起不能再買
///  ・購買前要揭露具體的轉免費日期（台灣時間）
/// 理由：看到某款不再等於「這個人付過錢」，越往後越模糊；早期買的人買的是「先用」。
/// PM 刻意接受上架前 3 個月套用那款的人會被認出買過外觀——外觀本來就是給別人看的，
/// 紅線「不顯示會員身分」指的是 Plus 訂閱身分與等級感。
/// </summary>
public sealed record AvatarBatch(string ProductId, int OffsetMonths)
{
    public const int MonthsUntilFree = 3;
    public static readonly TimeSpan SaleEndsBeforeFree = TimeSpan.FromDays(14);

    public DateTimeOffset ReleaseAt(DateTimeOffset launchedAt) => launchedAt.AddMonths(OffsetMonths);
    public DateTimeOffset FreeAt(DateTimeOffset launchedAt) => ReleaseAt(launchedAt).AddMonths(MonthsUntilFree);
    public DateTimeOffset SaleEndsAt(DateTimeOffset launchedAt) => FreeAt(launchedAt) - SaleEndsBeforeFree;
}

/// <summary>
/// 外觀目錄（UI 規格 S17、S18、4.5）。
///
/// 2026-11-29 PM 定案的價格：外觀主題每款 NT$60；樹洞分身造型免費 4 款、付費每批 4 到 6 款整批 NT$90，不拆賣。
/// 螢火蟲款式與聊天背景比照主題 NT$60（PM 2026-11-29 確認）。
///
/// 主題三款與分身 10 款照 UI 規格 S17、S18 定稿（色票與紋樣在前端）。螢火蟲款式與聊天背景的付費款
/// 還是研發佔位，等 UI 設計。代號一旦用了就不改意思（資料庫存的是代號）。
///
/// 規則：沒有稀有款、限量款、發光特效、動態效果；付費款與免費款質感相同（UI 負責）。
/// </summary>
public static class AppearanceCatalog
{
    public const int ThemePriceTwd = 60;
    public const int AvatarBatchPriceTwd = 90;

    public static readonly IReadOnlyList<AppearanceItem> Items =
    [
        // 主題配色：「預設」免費，就是現在的暖米底加綠。日夜由設定頁的「外觀」決定，
        // 每款配色都有日夜兩組（UI 規格 S17），所以配色跟日夜是兩件事，預設只需要一格
        new("theme_default", AppearanceTypes.Theme, "預設", null, "theme_default"),
        new("theme_dusk", AppearanceTypes.Theme, "黃昏", "theme_dusk", "theme_dusk"),
        new("theme_forest", AppearanceTypes.Theme, "森林", "theme_forest", "theme_forest"),
        new("theme_harbor", AppearanceTypes.Theme, "港口", "theme_harbor", "theme_harbor"),

        // 螢火蟲款式
        new("firefly_default", AppearanceTypes.Firefly, "螢火蟲", null, "firefly_default"),
        new("firefly_warm", AppearanceTypes.Firefly, "暖光", "firefly_warm", "firefly_warm"),

        // 聊天背景
        new("chat_bg_default", AppearanceTypes.ChatBackground, "預設", null, "chat_bg_default"),
        new("chat_bg_paper", AppearanceTypes.ChatBackground, "紙張", "chat_bg_paper", "chat_bg_paper"),

        // 樹洞分身造型（UI 規格 S18 定稿）：素面是沒選的預設，另外免費 4 款
        new("avatar_plain", AppearanceTypes.AvatarStyle, "素面", null, "avatar_plain"),
        new("avatar_dots", AppearanceTypes.AvatarStyle, "圓點", null, "avatar_dots"),
        new("avatar_diagonal", AppearanceTypes.AvatarStyle, "斜紋", null, "avatar_diagonal"),
        new("avatar_rings", AppearanceTypes.AvatarStyle, "同心圓", null, "avatar_rings"),
        new("avatar_twin", AppearanceTypes.AvatarStyle, "雙圓", null, "avatar_twin"),

        // 付費第一批（整批 NT$90），同時加 2 款免費款（PM 定案：每批都要，讓「新款」不等於「付費」）
        new("avatar_b1_wave", AppearanceTypes.AvatarStyle, "波紋", AvatarBatch1, "avatar_b1_wave", AvatarBatch1),
        new("avatar_b1_leaf", AppearanceTypes.AvatarStyle, "葉脈", AvatarBatch1, "avatar_b1_leaf", AvatarBatch1),
        new("avatar_b1_grid", AppearanceTypes.AvatarStyle, "格紋", AvatarBatch1, "avatar_b1_grid", AvatarBatch1),
        new("avatar_b1_half", AppearanceTypes.AvatarStyle, "半月", AvatarBatch1, "avatar_b1_half", AvatarBatch1),
        new("avatar_b1_free_vline", AppearanceTypes.AvatarStyle, "直紋", null, "avatar_b1_free_vline", AvatarBatch1),
        new("avatar_b1_free_corner", AppearanceTypes.AvatarStyle, "角月", null, "avatar_b1_free_corner", AvatarBatch1),
    ];

    public const string AvatarBatch1 = "avatar_batch_1";

    public static readonly IReadOnlyList<AvatarBatch> AvatarBatches =
    [
        new(AvatarBatch1, OffsetMonths: 0), // 跟 Plus 同一天開賣
    ];

    public static AvatarBatch? BatchOf(string? productOrBatchId)
        => AvatarBatches.FirstOrDefault(x => x.ProductId == productOrBatchId);

    /// <summary>外觀類的付費商品（單次購買）。併進 BillingCatalog，走同一套兌換與購買紀錄。</summary>
    public static IEnumerable<BillingProduct> Products()
    {
        foreach (var group in Items.Where(x => x.ProductId != null).GroupBy(x => x.ProductId!))
        {
            var first = group.First();
            var batch = first.Type == AppearanceTypes.AvatarStyle;
            yield return new BillingProduct(
                group.Key,
                ProductKind.OneTime,
                batch ? $"樹洞分身造型（{group.Count()} 款一組）" : first.Name,
                batch ? AvatarBatchPriceTwd : ThemePriceTwd,
                BillingPeriod.None,
                0,
                group.Select(x => GrantOf(x.Id)).ToList());
        }
    }

    public static string GrantOf(string itemId) => $"appearance:{itemId}";

    public static AppearanceItem? Find(string? id) => Items.FirstOrDefault(x => x.Id == id);
}
