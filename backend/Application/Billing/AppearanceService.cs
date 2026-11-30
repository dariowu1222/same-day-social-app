using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Billing;

/// <summary>
/// 商店畫面上的一格。Price 為 null＝免費。分身造型的付費款整批賣，所以同一批的幾款
/// ProductId 相同、Price 都是整批的價格，前端照 ProductId 收成一張卡。
///
/// 分身造型付費批：OnSale＝現在買得到（轉免費前 14 天停售）；FreeFrom＝哪一天轉成免費款，
/// 購買前要讓人看到這個日期（PM 定案）。已經轉免費的款 Price 是 null、FreeFrom 也是 null。
/// </summary>
public sealed record StoreItem(
    string Id, string Type, string Name, string? ProductId, int? Price, bool Owned, bool Equipped, string Preview,
    bool OnSale = false, DateTimeOffset? FreeFrom = null, string? Batch = null, DateTimeOffset? SaleEndsAt = null);

public enum EquipError
{
    None,
    UnknownItem,
    NotOwned,
}

/// <summary>
/// 外觀：誰擁有什麼、現在套用哪一款（UI 規格 S17、S18、4.5）。
///
/// 擁有一律從購買紀錄算（EntitlementService），永久有效、跨裝置、不受訂閱影響。
/// 套用只能套擁有的；買過的東西被退款之後，套用中的那款自動退回預設款（讀的時候檢查，不靠排程）。
/// </summary>
public sealed class AppearanceService
{
    private const string Collection = "userAppearance";

    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly EntitlementService entitlements;
    private readonly BillingCatalog catalog;
    private readonly TimeProvider time;
    private readonly PaidOptionsOptions options;

    public AppearanceService(
        IServiceProvider services, JsonStorageService storage, EntitlementService entitlements,
        BillingCatalog catalog, TimeProvider time, IOptions<PaidOptionsOptions> options)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.entitlements = entitlements;
        this.catalog = catalog;
        this.time = time;
        this.options = options.Value;
    }

    // ── 分身造型付費批的時間表（見 AvatarBatch）──

    /// <summary>這一款現在是不是付費款：有商品、而且還沒到轉免費的日子。</summary>
    private bool IsPaidNow(AppearanceItem item, DateTimeOffset now)
    {
        if (item.ProductId == null) return false;
        var batch = AppearanceCatalog.BatchOf(item.Batch ?? item.ProductId);
        if (batch == null || options.LaunchedAt is not { } launched) return true;
        return now < batch.FreeAt(launched);
    }

    /// <summary>上架了沒。跟著某一批的款（含同時加的免費款）要等那一批上架；開賣日沒設＝還沒上架。</summary>
    private bool IsReleased(AppearanceItem item, DateTimeOffset now)
    {
        var batch = AppearanceCatalog.BatchOf(item.Batch);
        if (batch == null) return true;
        return options.LaunchedAt is { } launched && now >= batch.ReleaseAt(launched);
    }

    /// <summary>
    /// 這個商品現在能不能買。主題、螢火蟲、聊天背景沒有時間表，隨時能買；
    /// 分身造型的批次要已上架、而且還沒進入轉免費前 14 天的停售期。
    /// </summary>
    public bool IsOnSale(string? productId)
    {
        var batch = AppearanceCatalog.BatchOf(productId);
        if (batch == null) return true;
        if (options.LaunchedAt is not { } launched) return false;
        var now = time.GetUtcNow();
        return now >= batch.ReleaseAt(launched) && now < batch.SaleEndsAt(launched);
    }

    private DateTimeOffset? FreeFromOf(AppearanceItem item, DateTimeOffset now)
    {
        var batch = AppearanceCatalog.BatchOf(item.Batch ?? item.ProductId);
        if (batch == null || options.LaunchedAt is not { } launched) return null;
        var freeAt = batch.FreeAt(launched);
        return now < freeAt ? freeAt : null;
    }

    public List<StoreItem>? Items(string userId, string? type)
    {
        if (type != null && !AppearanceTypes.All.Contains(type)) return null;

        var now = time.GetUtcNow();
        var owned = OwnedItemIds(userId);
        var equipped = EquippedOf(userId, owned);
        return AppearanceCatalog.Items
            .Where(x => (type == null || x.Type == type) && IsReleased(x, now))
            .OrderBy(x => IsPaidNow(x, now) ? 1 : 0) // 免費的永遠排在最前面（規格 S17）
            .Select(x =>
            {
                var paid = IsPaidNow(x, now);
                return new StoreItem(
                    x.Id, x.Type, x.Name, paid ? x.ProductId : null,
                    paid ? catalog.Find(x.ProductId!)?.PriceTwd : null,
                    owned.Contains(x.Id),
                    equipped.GetValueOrDefault(x.Type) == x.Id,
                    x.Preview,
                    OnSale: paid && IsOnSale(x.ProductId),
                    FreeFrom: paid ? FreeFromOf(x, now) : null,
                    // 同一批上架的免費款也帶批次，前端在這批還沒轉免費前標「新」（新不等於付費，UI 規格 S18）
                    Batch: x.Batch != null && FreeFromOf(x, now) != null ? x.Batch : null,
                    // 停售日＝轉免費前 14 天（UI 規格 S18）。只有還沒轉免費的付費款才有
                    SaleEndsAt: paid && FreeFromOf(x, now) is { } freeAt ? freeAt - AvatarBatch.SaleEndsBeforeFree : null);
            })
            .ToList();
    }

    public EquipError Equip(string userId, string? type, string? itemId)
    {
        var item = AppearanceCatalog.Find(itemId);
        if (item == null || item.Type != type) return EquipError.UnknownItem;
        if (!OwnedItemIds(userId).Contains(item.Id)) return EquipError.NotOwned;

        var now = time.GetUtcNow();
        if (db != null)
        {
            var row = db.UserAppearances.FirstOrDefault(x => x.UserId == userId && x.Type == item.Type);
            if (row == null)
            {
                db.UserAppearances.Add(new UserAppearanceRecord
                {
                    Id = $"appearance_{Guid.NewGuid():N}", UserId = userId, Type = item.Type, ItemId = item.Id, UpdatedAt = now,
                });
            }
            else
            {
                row.ItemId = item.Id;
                row.UpdatedAt = now;
            }
            db.SaveChanges();
            return EquipError.None;
        }

        var all = storage.ReadCollection<UserAppearanceRecord>(Collection);
        all.RemoveAll(x => x.UserId == userId && x.Type == item.Type);
        all.Add(new UserAppearanceRecord
        {
            Id = $"appearance_{Guid.NewGuid():N}", UserId = userId, Type = item.Type, ItemId = item.Id, UpdatedAt = now,
        });
        storage.WriteCollection(Collection, all);
        return EquipError.None;
    }

    /// <summary>
    /// 一批人現在用的樹洞分身造型（樹洞貼文與回應上顯示）。用預設款的人不在結果裡。
    /// 一次查完，不要一篇一篇問：牆上一頁有幾十個作者。
    /// </summary>
    public Dictionary<string, string> AvatarStylesOf(IReadOnlyCollection<string> userIds)
    {
        var ids = userIds.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        if (ids.Count == 0) return [];

        var rows = db != null
            ? db.UserAppearances.AsNoTracking()
                .Where(x => x.Type == AppearanceTypes.AvatarStyle && ids.Contains(x.UserId))
                .ToList()
            : storage.ReadCollection<UserAppearanceRecord>(Collection)
                .Where(x => x.Type == AppearanceTypes.AvatarStyle && ids.Contains(x.UserId))
                .ToList();

        var result = new Dictionary<string, string>();
        foreach (var row in rows)
        {
            var item = AppearanceCatalog.Find(row.ItemId);
            if (item == null) continue;
            // 付費款要還擁有才顯示（退款後退回預設款）。免費款、已轉免費的款不用查。
            if (!OwnedItemIds(row.UserId).Contains(item.Id)) continue;
            result[row.UserId] = item.Id;
        }
        return result;
    }

    private HashSet<string> OwnedItemIds(string userId)
    {
        var now = time.GetUtcNow();
        var grants = entitlements.For(userId).Features;
        return AppearanceCatalog.Items
            .Where(x => IsReleased(x, now) && (!IsPaidNow(x, now) || grants.Contains(AppearanceCatalog.GrantOf(x.Id))))
            .Select(x => x.Id)
            .ToHashSet();
    }

    private Dictionary<string, string> EquippedOf(string userId, HashSet<string> owned)
    {
        var rows = db != null
            ? db.UserAppearances.AsNoTracking().Where(x => x.UserId == userId).ToList()
            : storage.ReadCollection<UserAppearanceRecord>(Collection).Where(x => x.UserId == userId).ToList();

        var result = new Dictionary<string, string>();
        foreach (var type in AppearanceTypes.All)
        {
            var chosen = rows.FirstOrDefault(x => x.Type == type)?.ItemId;
            // 沒選過、或選的那款已經不擁有：用這一類的第一個免費款
            result[type] = chosen != null && owned.Contains(chosen)
                ? chosen
                : AppearanceCatalog.Items.First(x => x.Type == type && x.ProductId == null && x.Batch == null).Id;
        }
        return result;
    }
}
