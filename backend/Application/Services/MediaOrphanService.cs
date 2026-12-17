using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Infrastructure.Media;
using SameDaySocialApp.Infrastructure.Persistence;

namespace SameDaySocialApp.Application.Services;

/// <summary>
/// Storage 裡沒有任何資料列指到的檔案（孤兒檔）盤點與清除。
///
/// 為什麼會有孤兒檔（2026-12-01 P0）：在這之前沒有任何程式碼刪過 Storage 的檔案——
/// 樹洞保留期滿只刪列、聊天收回只清 content、換大頭照只換陣列，檔案全部留著。
/// 另外，選了圖又沒送出（上傳是在選圖當下就發生的）也會留下一個沒人指到的檔。
///
/// 安全設計：
///   - 預設只列清單，不刪。要刪必須把「核對過的那份清單」原樣送回來，
///     而且只會刪「送回來的」∩「這一刻重新盤點還是孤兒」的檔案。
///   - 比對的不只是正式的媒體欄位：檢舉的 detail／context_snapshot、稽核與處分的備註、
///     通知內文也一起掃，裡面出現的網址都算「有人指到」——寧可少刪，不要刪掉檢舉證據。
///   - 太新的檔案不算（預設 7 天）：上傳到送出之間本來就有時間差，剛上傳的檔還沒寫進資料列。
/// </summary>
public sealed class MediaOrphanService(IServiceProvider services)
{
    /// <summary>上傳只會寫進這六個位置（見 MediaFolders）。根目錄不會有檔案。</summary>
    private static readonly string[] Folders = ["avatars", "avatars/thumbs", "chats", "chats/thumbs", "rants", "rants/thumbs"];

    public async Task<MediaOrphanScan> ScanAsync(int graceDays = 7, CancellationToken ct = default)
    {
        var db = services.GetService<AppDbContext>();
        var media = services.GetService<IMediaStorage>();
        if (db == null || media == null || !media.IsConfigured) return MediaOrphanScan.NotRun;

        var referenced = await ReferencedPathsAsync(db, ct: ct);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, graceDays));

        var scanned = 0;
        var tooNew = 0;
        var unrecognized = 0;
        var orphans = new List<MediaOrphan>();
        foreach (var folder in Folders)
        {
            foreach (var obj in await media.ListAsync(folder, ct))
            {
                scanned++;
                // 不是上傳程式會產生的檔名：不知道怎麼來的，不動它
                if (!MediaPaths.IsValid(obj.Path)) { unrecognized++; continue; }
                if (referenced.Contains(obj.Path)) continue;
                // 沒有建立時間的當成太新：不知道多老就不動它
                if (obj.CreatedAt is not { } created || created > cutoff) { tooNew++; continue; }
                orphans.Add(new MediaOrphan(obj.Path, obj.Bytes, created, obj.Url));
            }
        }

        orphans.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new MediaOrphanScan(true, scanned, scanned - tooNew - unrecognized - orphans.Count, tooNew, orphans, HashOf(orphans.Select(x => x.Path)), unrecognized);
    }

    /// <summary>
    /// 只刪「核對過的清單」裡、而且這一刻重新盤點仍然是孤兒的檔案。
    /// 清單之後才被指到（例如有人剛好引用）、或已經不在的，一律略過。
    /// </summary>
    public async Task<MediaOrphanDeleteOutcome> DeleteAsync(IReadOnlyCollection<string> approvedPaths, int graceDays = 7, CancellationToken ct = default)
    {
        var scan = await ScanAsync(graceDays, ct);
        if (!scan.Ran) return new MediaOrphanDeleteOutcome(false, 0, approvedPaths.Count, 0, false);

        var approved = approvedPaths.ToHashSet(StringComparer.Ordinal);
        var targets = scan.Orphans.Where(x => approved.Contains(x.Path)).ToList();
        if (targets.Count == 0) return new MediaOrphanDeleteOutcome(true, 0, approved.Count, 0, false);

        var media = services.GetRequiredService<IMediaStorage>();
        var ok = await media.DeleteAsync(targets.Select(x => x.Url).ToList(), ct);
        return ok
            ? new MediaOrphanDeleteOutcome(true, targets.Count, approved.Count - targets.Count, targets.Sum(x => x.Bytes), false)
            : new MediaOrphanDeleteOutcome(true, 0, approved.Count, 0, true);
    }

    /// <summary>清單指紋：排序後的路徑逐行串起來取 SHA-256 前 16 碼。刪除時用來確認「核對的就是這一份」。</summary>
    public static string HashOf(IEnumerable<string> paths)
    {
        var joined = string.Join('\n', paths.OrderBy(x => x, StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..16].ToLowerInvariant();
    }

    /// <summary>網址 → bucket 內路徑；不是上傳時會產生的格式回 null（規則在 MediaPaths，三處共用）</summary>
    public static string? PathIn(string? url) => MediaPaths.FromUrl(url);

    /// <summary>
    /// 資料庫裡所有指到 Storage 的路徑。excludePostIds／excludeReplyIds 是「這一批正要清掉的列」，
    /// 它們自己的引用不算——樹洞保留期滿清除用這個確認檔案沒有別人在用（同一張圖可能被別的貼文、
    /// 大頭照、檢舉證據指到：發文只檢查網址是不是自家 Storage，不檢查是不是本人上傳的）。
    /// excludeUserIds 是「這一批正要真刪的帳號」（AccountPurgeService）：他們的大頭照、今日、通知、
    /// 送出的訊息，以及別人引用到他們訊息的 quoted_content 都會一起清掉，所以不算
    /// </summary>
    public static async Task<HashSet<string>> ReferencedPathsAsync(
        AppDbContext db,
        IReadOnlyCollection<string>? excludePostIds = null,
        IReadOnlyCollection<string>? excludeReplyIds = null,
        CancellationToken ct = default,
        IReadOnlyCollection<string>? excludeUserIds = null)
    {
        var skipPosts = excludePostIds?.ToList() ?? [];
        var skipReplies = excludeReplyIds?.ToList() ?? [];
        var skipUsers = excludeUserIds?.ToList() ?? [];
        var refs = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? text)
        {
            foreach (var path in MediaPaths.InText(text)) refs.Add(path);
        }
        void AddAll(IEnumerable<string?> texts) { foreach (var t in texts) Add(t); }

        // 樹洞：刪除中（30 天內）的也算——保留期內還要能查證，保留期滿由 purge-deleted-rants 連檔一起清
        foreach (var p in await db.RantPosts.AsNoTracking().Where(x => !skipPosts.Contains(x.Id)).Select(x => new { x.ImageUrls, x.ThumbUrls, x.ImageUrl, x.AudioUrl, x.Content }).ToListAsync(ct))
        {
            AddAll(p.ImageUrls); AddAll(p.ThumbUrls); Add(p.ImageUrl); Add(p.AudioUrl); Add(p.Content);
        }
        foreach (var r in await db.RantReplies.AsNoTracking().Where(x => !skipReplies.Contains(x.Id)).Select(x => new { x.ImageUrl, x.ThumbUrl, x.AudioUrl, x.Content }).ToListAsync(ct))
        {
            Add(r.ImageUrl); Add(r.ThumbUrl); Add(r.AudioUrl); Add(r.Content);
        }

        // 聊天：圖片、語音訊息的網址放在 content；引用別人的圖時也會出現在 quoted_content
        var purgingMessageIds = skipUsers.Count == 0
            ? new HashSet<string>()
            : (await db.ChatMessages.AsNoTracking().Where(x => skipUsers.Contains(x.SenderId)).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        foreach (var m in await db.ChatMessages.AsNoTracking()
                     .Where(x => x.Content.Contains("/storage/v1/object/public/") || (x.QuotedContent != null && x.QuotedContent.Contains("/storage/v1/object/public/")))
                     .Select(x => new { x.SenderId, x.Content, x.QuotedContent, x.QuotedMessageId }).ToListAsync(ct))
        {
            if (skipUsers.Contains(m.SenderId)) continue;
            Add(m.Content);
            if (m.QuotedMessageId == null || !purgingMessageIds.Contains(m.QuotedMessageId)) Add(m.QuotedContent);
        }

        foreach (var photos in await db.Users.AsNoTracking().Where(x => !skipUsers.Contains(x.Id)).Select(x => x.PhotoDataUrls).ToListAsync(ct)) AddAll(photos);

        // 檢舉證據與後台紀錄：裡面出現的網址也算有人指到
        foreach (var r in await db.Reports.AsNoTracking().Select(x => new { x.Detail, x.ContextSnapshot, x.Resolution }).ToListAsync(ct))
        {
            Add(r.Detail); Add(r.ContextSnapshot); Add(r.Resolution);
        }
        AddAll(await db.ChatReports.AsNoTracking().Select(x => x.Reason).ToListAsync(ct));
        AddAll(await db.RantReports.AsNoTracking().Select(x => x.Reason).ToListAsync(ct));
        AddAll(await db.ModerationAudits.AsNoTracking().Select(x => x.Note).ToListAsync(ct));
        AddAll(await db.AccountSanctions.AsNoTracking().Select(x => x.Reason).ToListAsync(ct));
        AddAll(await db.TodayEntries.AsNoTracking().Where(x => !skipUsers.Contains(x.UserId)).Select(x => x.Content).ToListAsync(ct));
        foreach (var n in await db.Notifications.AsNoTracking().Where(x => !skipUsers.Contains(x.RecipientId)).Select(x => new { x.Title, x.Body }).ToListAsync(ct))
        {
            Add(n.Title); Add(n.Body);
        }

        return refs;
    }
}

public sealed record MediaOrphan(string Path, long Bytes, DateTimeOffset CreatedAt, string Url);

/// <summary>
/// Scanned = Storage 裡的檔案總數；Referenced = 有資料列指到的；TooNew = 寬限期內不算的；
/// Orphans = 可以刪的清單；ListHash = 清單指紋；Unrecognized = 檔名不是上傳程式產生的格式、一律不動的。Ran = false 代表沒有資料庫或 Storage 沒設定。
/// </summary>
public sealed record MediaOrphanScan(bool Ran, int Scanned, int Referenced, int TooNew, IReadOnlyList<MediaOrphan> Orphans, string ListHash, int Unrecognized = 0)
{
    public static MediaOrphanScan NotRun { get; } = new(false, 0, 0, 0, [], HashOf([]));
    public long OrphanBytes => Orphans.Sum(x => x.Bytes);
    private static string HashOf(IEnumerable<string> paths) => MediaOrphanService.HashOf(paths);
}

/// <summary>Deleted = 真的刪掉的；Skipped = 清單上但這次沒刪的（已被指到、已不在、或太新）；Failed = Storage 回錯誤，什麼都沒刪。</summary>
public sealed record MediaOrphanDeleteOutcome(bool Ran, int Deleted, int Skipped, long DeletedBytes, bool Failed);
