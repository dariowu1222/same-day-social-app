using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Media;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

/// <summary>
/// 刪除帳號的寬限期到了，真的刪。
///
/// 申請刪除時（AuthService.DeleteAccount）只把帳號標成 DELETED、記下到期日；30 天內登入可以復原。
/// 到期之後由排程打 /api/maintenance/purge-deleted-accounts，這裡把個資、內容、上傳的檔案清掉。
///
/// users 那一列不刪，改成「已離開的使用者」的殼：chat_messages.sender_id 等外鍵是 on delete cascade，
/// 刪列會把對方手上的整段對話一起帶走；檢舉紀錄、處分紀錄也要指得到人。
///
/// 留著的：檢舉（reports／chat_reports／rant_reports）、處分、後台稽核、聊天室成員關係、
/// 別人封鎖他的紀錄。檢舉照 PR #17 的保存期限另外清，不因刪帳號提早清。
///
/// 保存中延後：這個人身上有保存中的檢舉（保存中，或違法性內容下架未滿 180 天），整個帳號延後，
/// 隔天再試；刪掉等於把證據一起刪了。
///
/// 分批：一批 50 人、每人一個交易、批與批之間停 1 秒、一次最多 20 批。
/// 先刪這一批的檔案，失敗就整批跳過（資料列不動，下次再試）——不會出現「列刪了、檔案找不到是誰的」。
/// 紀錄只記人數、列數、檔案數，不記是誰。
/// </summary>
public sealed class AccountPurgeService
{
    public const int BatchSize = 50;
    public const int MaxBatches = 20;
    internal const string LeftUserName = "已離開的使用者";

    private readonly AppDbContext? db;
    private readonly IMediaStorage? media;
    private readonly ILogger<AccountPurgeService>? logger;

    /// <summary>批與批之間的停頓；測試換成不等</summary>
    internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

    public AccountPurgeService(IServiceProvider services)
    {
        db = services.GetService<AppDbContext>();
        media = services.GetService<IMediaStorage>();
        logger = services.GetService<ILogger<AccountPurgeService>>();
    }

    public async Task<AccountPurgeOutcome> PurgeDueAsync(CancellationToken ct = default)
    {
        if (db == null) return new AccountPurgeOutcome(0, 0, 0, 0, 0, false);

        var now = DateTimeOffset.UtcNow;
        var deleted = nameof(AccountStatus.DELETED);
        var skipped = new List<string>();
        int purged = 0, deferred = 0, failed = 0, rows = 0, files = 0;

        for (var batchNo = 0; batchNo < MaxBatches; batchNo++)
        {
            if (batchNo > 0) await Pause(TimeSpan.FromSeconds(1), ct);

            var batch = await db.Users
                .Where(u => u.Status == deleted
                            && u.DeletionRequestedAt != null
                            && u.PurgeAfter != null && u.PurgeAfter <= now
                            && u.PurgedAt == null
                            && !skipped.Contains(u.Id))
                .OrderBy(u => u.PurgeAfter)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0) break;

            // 保存中的人整個延後
            var ids = batch.Select(u => u.Id).ToList();
            var held = HeldUserIds(db, ids);
            deferred += held.Count;
            skipped.AddRange(held);
            batch = batch.Where(u => !held.Contains(u.Id)).ToList();
            if (batch.Count == 0) continue;
            ids = batch.Select(u => u.Id).ToList();

            // 先刪檔：這一批人的大頭照、樹洞貼文與回應的媒體、聊天送出的圖片語音
            var (deletedFiles, ok) = await DeleteMediaAsync(batch, ct);
            if (!ok)
            {
                failed += batch.Count;
                skipped.AddRange(ids);
                logger?.LogWarning("刪除帳號到期：{Count} 個帳號的檔案刪除失敗，資料列留到下次再試", batch.Count);
                continue;
            }
            files += deletedFiles;

            foreach (var user in batch)
            {
                try
                {
                    var done = await PurgeOneAsync(user.Id, now, ct);
                    if (done == null) continue; // 中間被復原或已經清過，這次不算
                    rows += done.Value;
                    purged++;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // 這個人留到下次；交易已經回滾，換下一個
                    db.ChangeTracker.Clear();
                    failed++;
                    skipped.Add(user.Id);
                    logger?.LogWarning(ex, "刪除帳號到期：有 1 個帳號的資料列清除失敗，留到下次再試");
                }
            }
        }

        if (purged + deferred + failed > 0)
        {
            logger?.LogInformation(
                "刪除帳號到期：刪完 {Purged} 個、保存中延後 {Deferred} 個、失敗 {Failed} 個；清掉 {Rows} 列、{Files} 個檔案",
                purged, deferred, failed, rows, files);
        }
        return new AccountPurgeOutcome(purged, deferred, failed, rows, files, true);
    }

    /// <summary>這一批裡身上有保存中檢舉的人（被檢舉的是他，或被檢舉的是他的貼文、回應）</summary>
    private static HashSet<string> HeldUserIds(AppDbContext db, List<string> ids)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-ReportService.IllegalTakedownRetentionDays);
        var held = db.Reports.AsNoTracking()
            .Where(r => ids.Contains(r.ReportedUserId)
                        && (r.LegalHold || (r.IllegalTakedownAt != null && r.IllegalTakedownAt >= since)))
            .Select(r => r.ReportedUserId)
            .ToHashSet();

        var preserved = ReportService.PreservedRantTargetIds(db);
        if (preserved.Count > 0)
        {
            held.UnionWith(db.RantPosts.AsNoTracking().Where(p => ids.Contains(p.UserId) && preserved.Contains(p.Id)).Select(p => p.UserId));
            held.UnionWith(db.RantReplies.AsNoTracking().Where(r => ids.Contains(r.UserId) && preserved.Contains(r.Id)).Select(r => r.UserId));
        }
        return held;
    }

    private async Task<(int Files, bool Ok)> DeleteMediaAsync(List<UserRecord> batch, CancellationToken ct)
    {
        if (media == null || !media.IsConfigured) return (0, true);

        var ids = batch.Select(u => u.Id).ToList();
        var urls = new List<string>();
        urls.AddRange(batch.SelectMany(u => u.PhotoDataUrls));
        foreach (var post in await db!.RantPosts.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToListAsync(ct))
            urls.AddRange(RantService.PostMedia(post));
        foreach (var reply in await db.RantReplies.AsNoTracking().Where(r => ids.Contains(r.UserId)).ToListAsync(ct))
            urls.AddRange(RantService.ReplyMedia(reply));
        // 聊天的圖片、語音網址放在 content 裡，抓出路徑後接回自家的公開網址
        foreach (var content in await db.ChatMessages.AsNoTracking()
                     .Where(m => ids.Contains(m.SenderId) && m.Content.Contains("/storage/v1/object/public/"))
                     .Select(m => m.Content).ToListAsync(ct))
        {
            urls.AddRange(MediaPaths.InText(content).Select(path => media.PublicUrlPrefix + path));
        }

        var postIds = await db.RantPosts.AsNoTracking().Where(p => ids.Contains(p.UserId)).Select(p => p.Id).ToListAsync(ct);
        var replyIds = await db.RantReplies.AsNoTracking().Where(r => ids.Contains(r.UserId)).Select(r => r.Id).ToListAsync(ct);
        var stillUsed = await MediaOrphanService.ReferencedPathsAsync(db, postIds, replyIds, ct, excludeUserIds: ids);

        // 路徑認不得的（不是上傳程式產生的格式）一律不送；別人還指到的不刪
        var list = urls
            .Where(url => MediaOrphanService.PathIn(url) is { } path && !stillUsed.Contains(path))
            .Distinct()
            .ToList();
        if (list.Count == 0) return (0, true);
        return await media.DeleteAsync(list, ct) ? (list.Count, true) : (0, false);
    }

    /// <summary>
    /// 一個人一個交易。回傳刪掉或改掉的列數（只用來寫紀錄）；這個人已經不該清（中間復原了、
    /// 或上一次其實已經 commit 成功）回 null。
    ///
    /// 正式環境開了 EnableRetryOnFailure，重試策略不接受自己 BeginTransaction 的交易
    /// （會丟 "does not support user-initiated transactions"），所以整段交易要交給
    /// CreateExecutionStrategy().ExecuteAsync 跑；連線斷掉重試時整段重來，
    /// 開頭先清掉追蹤、重新查這個人，不沿用上一輪改到一半的實體。
    /// </summary>
    private async Task<int?> PurgeOneAsync(string id, DateTimeOffset dueBy, CancellationToken ct)
    {
        var context = db!;
        if (!context.Database.IsRelational())
        {
            context.ChangeTracker.Clear();
            return await PurgeOneCoreAsync(context, id, dueBy, ct);
        }

        var strategy = context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var tx = await context.Database.BeginTransactionAsync(ct);
            var result = await PurgeOneCoreAsync(context, id, dueBy, ct);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    private static async Task<int?> PurgeOneCoreAsync(AppDbContext context, string id, DateTimeOffset dueBy, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        // 在交易裡重查：條件跟挑批次時一樣，中間被復原（登入取消刪除、後台改狀態）就不動
        var deleted = nameof(AccountStatus.DELETED);
        var user = await context.Users.FirstOrDefaultAsync(u => u.Id == id
                                                                && u.Status == deleted
                                                                && u.DeletionRequestedAt != null
                                                                && u.PurgeAfter != null && u.PurgeAfter <= dueBy
                                                                && u.PurgedAt == null, ct);
        if (user == null) return null;

        // 樹洞：他的貼文與回應比照保留期滿清除——有別人回應的貼文清空成殼，子回應改第一層
        var posts = await context.RantPosts.Where(p => p.UserId == id).ToListAsync(ct);
        var replies = await context.RantReplies.Where(r => r.UserId == id).ToListAsync(ct);
        foreach (var post in posts) post.DeletedAt ??= now;
        foreach (var reply in replies) reply.DeletedAt ??= now;
        var (r1, r2, r3) = RantService.RemoveRows(context, replies, posts);
        var count = r1 + r2 + r3;
        // 清空成殼的貼文還掛著他的 user_id；殼本身已經沒有內容，留著不影響

        // 別人訊息裡引用到他的那一段：拿掉內容，名字改成已離開
        var myMessageIds = context.ChatMessages.Where(m => m.SenderId == id).Select(m => m.Id);
        var quoting = await context.ChatMessages
            .Where(m => m.SenderId != id && m.QuotedMessageId != null && myMessageIds.Contains(m.QuotedMessageId))
            .ToListAsync(ct);
        foreach (var m in quoting)
        {
            m.QuotedContent = null;
            m.QuotedSenderName = LeftUserName;
        }
        count += quoting.Count;

        count += Remove(context, context.ChatMessages.Where(m => m.SenderId == id));
        count += Remove(context, context.TodayEntries.Where(x => x.UserId == id));
        count += Remove(context, context.Matches.Where(x => x.UserId == id || x.MatchedUserId == id));
        count += Remove(context, context.ChatMemberSettings.Where(x => x.UserId == id));
        count += Remove(context, context.UserBlocks.Where(x => x.BlockerId == id));
        count += Remove(context, context.RantReactions.Where(x => x.UserId == id));
        count += Remove(context, context.UserSettings.Where(x => x.UserId == id));
        count += Remove(context, context.Notifications.Where(x => x.RecipientId == id));
        count += Remove(context, context.DeviceTokens.Where(x => x.UserId == id));
        count += Remove(context, context.PushDigestStates.Where(x => x.UserId == id));
        count += Remove(context, context.TaskParticipants.Where(x => x.UserId == id));
        count += Remove(context, context.AdminLoginCodes.Where(x => x.UserId == id));
        count += Remove(context, context.AdminSessions.Where(x => x.UserId == id));
        count += Remove(context, context.PasswordResetTokens.Where(x => x.UserId == id));

        var account = await context.AuthAccounts.FirstOrDefaultAsync(a => a.UserId == id, ct);
        if (account != null)
        {
            var email = account.Username;
            count += Remove(context, context.RegistrationVerificationTokens.Where(x => x.Email == email));
            context.AuthAccounts.Remove(account);
            count++;
        }

        ClearProfile(user, now);
        count++;

        await context.SaveChangesAsync(ct);
        return count;
    }

    private static int Remove<T>(AppDbContext context, IQueryable<T> rows) where T : class
    {
        var list = rows.ToList();
        context.RemoveRange(list);
        return list.Count;
    }

    /// <summary>users 那列只留殼：id、狀態、時間戳。其他個資一律清掉</summary>
    private static void ClearProfile(UserRecord user, DateTimeOffset now)
    {
        user.Nickname = LeftUserName;
        user.AgeRange = null;
        user.Gender = null;
        user.LocationArea = null;
        user.Bio = "";
        user.InterestTags = [];
        user.ValueTags = [];
        user.PhotoDataUrls = [];
        user.Birthday = null;
        user.Relationship = null;
        user.PersonalityTags = [];
        user.AppearanceTags = [];
        user.Height = null;
        user.Weight = null;
        user.Occupation = null;
        user.School = null;
        user.BloodType = null;
        user.DatingGoal = null;
        user.LookingFor = null;
        user.AgeMin = null;
        user.AgeMax = null;
        user.DistanceKm = null;
        user.PreferredArea = null;
        user.Languages = [];
        user.ActiveTime = null;
        user.VoiceFirst = false;
        user.MeetSoon = false;
        user.StatusReason = null;
        user.LastActiveAt = null;
        user.Status = nameof(AccountStatus.DELETED);
        user.PurgeAfter = null;
        user.PurgedAt = now;
        user.UpdatedAt = now;
    }
}

/// <summary>
/// Purged＝這次刪完的帳號數、Deferred＝保存中延後、Failed＝檔案或資料列失敗留到下次、
/// Rows＝清掉或改掉的資料列、Files＝刪掉的檔案數。Ran＝false 代表沒有資料庫
/// </summary>
public sealed record AccountPurgeOutcome(int Purged, int Deferred, int Failed, int Rows, int Files, bool Ran);
