using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

public sealed record ThanksPreset(string Id, string Text);

public enum GratitudeError
{
    None,

    /// <summary>
    /// 貼文或回應不存在、不是你的貼文、是你自己的回應、被隱藏、貼文已刪除……一律同一個答案：
    /// 分開回等於讓人用這支 API 探測某則回應的狀態。
    /// </summary>
    NotFound,

    AlreadyThanked,
    UnknownPreset,
}

public sealed record ThanksReceivedItem(
    string ThanksId,
    string RantPostId,
    string RantReplyId,
    /// <summary>貼文開頭幾個字。貼文已被作者刪除時是空字串（PostDeleted = true）。</summary>
    string PostExcerpt,
    bool PostDeleted,
    string ReplyExcerpt,
    string PresetText,
    DateTimeOffset CreatedAt);

public sealed record BookmarkItem(
    string RantPostId,
    string RantReplyId,
    /// <summary>回應已經看不到了（作者收回、後台下架、作者帳號停用）。這時 ReplyContent 與 PostExcerpt 都是空的。</summary>
    bool Gone,
    string ReplyContent,
    string PostExcerpt,
    DateTimeOffset? RepliedAt,
    DateTimeOffset BookmarkedAt);

/// <summary>
/// 樹洞的感謝、收藏、「你接住過幾個人」與「這篇有 N 個人回應了你」（UI 規格 S19–S23，全部免費）。
///
/// 什麼看得到、什麼能動，全部交給 RantService.GetPost 判斷——那是樹洞唯一一份可見性規則
/// （作者收回、後台下架、作者隱藏、貼文刪除、作者帳號停用）。這裡不再寫第二份。
///
/// 三條共同規則：
///  ・只有發文者能謝、能收藏，對象只能是別人的回應（UI 只在這時候顯示那兩個選項，後端照樣擋）
///  ・別人看不到任何數字：感謝、收藏、接住數只有本人看得到，沒有排行、沒有公開計數
///  ・「接住」是發文者自己的感受：只有發文者謝過或收藏過才算，單純有人回應不算
/// </summary>
public sealed class RantGratitudeService
{
    private const string ThanksCollection = "rantReplyThanks";
    private const string BookmarkCollection = "rantReplyBookmarks";
    private const string DismissalCollection = "rantCardDismissals";

    /// <summary>發文滿多久才出現「這篇有 N 個人回應了你」。</summary>
    public static readonly TimeSpan CaughtCardDelay = TimeSpan.FromHours(24);

    /// <summary>
    /// 謝謝的預設文案（企劃定稿 10 句）。代號一旦用了就不能改意思：資料庫存的是代號。
    /// 「謝謝你願意陪我」已拿掉——在匿名樹洞裡像在邀對方繼續互動，私聊的橋還沒做。
    /// </summary>
    public static readonly IReadOnlyList<ThanksPreset> Presets =
    [
        new("caught", "謝謝你接住我"),
        new("better", "你的話讓我好過一點"),
        new("eased", "讀到的時候，心裡鬆了一點"),
        new("listened", "謝謝你願意停下來聽我說"),
        new("not_alone", "原來不是只有我這樣，謝謝你"),
        new("no_rush", "謝謝你沒有急著給答案"),
        new("advice", "你的建議我會試試看"),
        new("laugh", "謝謝你讓我笑了一下"),
        new("lighter", "今天好像沒那麼難了，謝謝"),
        new("remember", "我會記得這句話"),
    ];

    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly RantService rants;
    private readonly NotificationService notifications;
    private readonly TimeProvider time;

    public RantGratitudeService(
        IServiceProvider services, JsonStorageService storage, RantService rants,
        NotificationService notifications, TimeProvider time)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.rants = rants;
        this.notifications = notifications;
        this.time = time;
    }

    /// <summary>
    /// 依貼文想要的回應方式，把最合適的句子排前面（規格 S19 選做）。不給貼文就是原本的順序。
    /// 只調順序，十句都在。
    /// </summary>
    public IReadOnlyList<ThanksPreset> PresetsFor(RantMode? mode)
    {
        string[] first = mode switch
        {
            RantMode.GIVE_ADVICE => ["advice"],
            RantMode.DISTRACT_ME => ["laugh", "lighter"],
            RantMode.COMFORT_ME => ["caught", "better", "eased"],
            RantMode.FIND_SIMILAR => ["not_alone"],
            RantMode.JUST_SAYING => ["listened", "no_rush"],
            _ => [],
        };
        return Presets.OrderBy(x => Array.IndexOf(first, x.Id) is var i and >= 0 ? i : first.Length).ToList();
    }

    // ── 謝謝這則回應（S19）──

    public GratitudeError Thank(string rantId, string replyId, string userId, string? presetId)
    {
        var preset = Presets.FirstOrDefault(x => x.Id == presetId);
        if (preset == null) return GratitudeError.UnknownPreset;

        var (post, reply) = ThankableReply(rantId, replyId, userId);
        if (post == null || reply == null) return GratitudeError.NotFound;

        // 任一方封鎖過對方就不能謝（品管 2026-11-29）：感謝會送通知，封鎖的人不能因此收到對方的訊號。
        // 回「找不到」，不透露是封鎖擋下的
        if (BlockedWith(userId).Contains(reply.UserId)) return GratitudeError.NotFound;

        if (AllThanks().Any(x => x.RantReplyId == replyId)) return GratitudeError.AlreadyThanked;

        var record = new RantReplyThankRecord
        {
            Id = $"thanks_{Guid.NewGuid():N}",
            RantPostId = rantId,
            RantReplyId = replyId,
            ThankerId = userId,
            ReplyAuthorId = reply.UserId,
            PresetId = preset.Id,
            CreatedAt = time.GetUtcNow(),
        };
        if (!TryInsert(ThanksCollection, record, x => db!.RantReplyThanks.Add(x)))
        {
            return GratitudeError.AlreadyThanked; // 同時按兩次：唯一索引擋下後到的那一次
        }

        // 收到的人只知道「對方」覺得被接住了，不知道發文者是誰——跟樹洞本來的匿名一致
        notifications.Add(
            reply.UserId,
            "RANT_THANKS",
            "收到一份謝謝",
            $"你在〈{Excerpt(post.Content, 12)}〉的回應，讓對方覺得被接住了",
            linkType: "thanks",
            linkId: record.Id);
        return GratitudeError.None;
    }

    // ── 收藏（S22）──

    public GratitudeError Bookmark(string rantId, string replyId, string userId)
    {
        var (_, reply) = ThankableReply(rantId, replyId, userId);
        if (reply == null) return GratitudeError.NotFound;
        if (AllBookmarks().Any(x => x.UserId == userId && x.RantReplyId == replyId)) return GratitudeError.None;

        TryInsert(BookmarkCollection, new RantReplyBookmarkRecord
        {
            Id = $"bookmark_{Guid.NewGuid():N}",
            UserId = userId,
            RantPostId = rantId,
            RantReplyId = replyId,
            ReplyAuthorId = reply.UserId,
            CreatedAt = time.GetUtcNow(),
        }, x => db!.RantReplyBookmarks.Add(x));
        return GratitudeError.None; // 重複收藏當作成功：結果就是「已收藏」
    }

    /// <summary>取消收藏。不檢查回應還在不在——已經看不到的那一則也要能從清單拿掉（S22）。</summary>
    public void Unbookmark(string replyId, string userId)
    {
        if (db != null)
        {
            db.RantReplyBookmarks.RemoveRange(
                db.RantReplyBookmarks.Where(x => x.UserId == userId && x.RantReplyId == replyId));
            db.SaveChanges();
            return;
        }
        var all = storage.ReadCollection<RantReplyBookmarkRecord>(BookmarkCollection);
        storage.WriteCollection(BookmarkCollection, all.Where(x => !(x.UserId == userId && x.RantReplyId == replyId)).ToList());
    }

    public List<BookmarkItem> BookmarksOf(string userId)
    {
        var mine = AllBookmarks().Where(x => x.UserId == userId).OrderByDescending(x => x.CreatedAt).ToList();
        var posts = new Dictionary<string, RantPost?>();
        var items = new List<BookmarkItem>();
        foreach (var bookmark in mine)
        {
            if (!posts.TryGetValue(bookmark.RantPostId, out var post))
            {
                post = rants.GetPost(bookmark.RantPostId, userId);
                posts[bookmark.RantPostId] = post;
            }
            var reply = post == null ? null : Flatten(post.Replies).FirstOrDefault(x => x.Id == bookmark.RantReplyId);
            items.Add(reply == null
                ? new BookmarkItem(bookmark.RantPostId, bookmark.RantReplyId, true, "", "", null, bookmark.CreatedAt)
                : new BookmarkItem(bookmark.RantPostId, bookmark.RantReplyId, false, reply.Content,
                    post!.IsDeleted ? "" : Excerpt(post.Content, 20), reply.CreatedAt, bookmark.CreatedAt));
        }
        return items;
    }

    // ── 收到的感謝（S20）與接住數（S21）──

    /// <summary>
    /// 別人謝過我的回應。我自己收回的回應不列（內容已經沒了），貼文被作者刪掉的照列、只是沒有貼文摘要。
    /// </summary>
    public List<ThanksReceivedItem> ThanksReceivedBy(string userId)
    {
        var received = AllThanks().Where(x => x.ReplyAuthorId == userId).OrderByDescending(x => x.CreatedAt).ToList();
        var items = new List<ThanksReceivedItem>();
        foreach (var thanks in received)
        {
            var post = rants.GetPost(thanks.RantPostId, userId);
            var reply = post == null ? null : Flatten(post.Replies).FirstOrDefault(x => x.Id == thanks.RantReplyId);
            if (reply == null) continue;

            items.Add(new ThanksReceivedItem(
                thanks.Id, thanks.RantPostId, thanks.RantReplyId,
                post!.IsDeleted ? "" : Excerpt(post.Content, 12),
                post.IsDeleted,
                Excerpt(reply.Content, 20),
                Presets.FirstOrDefault(x => x.Id == thanks.PresetId)?.Text ?? "",
                thanks.CreatedAt));
        }
        return items;
    }

    /// <summary>
    /// 你接住過幾個人：謝過你、或收藏過你回應的「不同發文者」人數（PM 定案）。
    /// 只算你還留著的回應——收回的那一則，連同它換來的感謝一起不算。
    /// </summary>
    public int CaughtCountOf(string userId)
    {
        var liveReplyIds = LiveReplyIdsBy(userId);
        var thankers = AllThanks()
            .Where(x => x.ReplyAuthorId == userId && liveReplyIds.Contains(x.RantReplyId))
            .Select(x => x.ThankerId);
        var keepers = AllBookmarks()
            .Where(x => x.ReplyAuthorId == userId && liveReplyIds.Contains(x.RantReplyId))
            .Select(x => x.UserId);
        return thankers.Concat(keepers).Where(x => x != userId).Distinct().Count();
    }

    // ── 「這篇有 N 個人回應了你」（S23）與詳情頁欄位 ──

    /// <summary>
    /// 在貼文詳情上補這一組功能的欄位。只在付費功能開啟時由 RantsController 呼叫；
    /// 欄位沒填（null）就不會出現在 JSON 裡，所以關閉時回應跟 main 一模一樣。
    ///
    /// 只有發文者本人看到 caughtByCount、showCaughtCard，以及每則回應的 thankedByMe／bookmarkedByMe。
    /// </summary>
    public void Decorate(RantPost post, string? viewerId)
    {
        // IsMine 是 controller 事後標的，這裡直接比對伺服器端的 UserId（作者刪掉的貼文 UserId 是空的）
        if (string.IsNullOrEmpty(viewerId) || post.UserId != viewerId) return;

        var replies = Flatten(post.Replies).ToList();
        var others = replies.Where(x => x.UserId != viewerId && !x.IsHidden).ToList();

        // N 是「回應這篇的不同人數」。RantReply.UserId 不往外送，但在伺服器裡是有的。
        var responders = others.Select(x => x.UserId).Where(x => !string.IsNullOrEmpty(x)).Distinct().Count();
        post.CaughtByCount = responders;
        post.ShowCaughtCard = ShouldShowCaughtCard(post, responders, viewerId);

        var replyIds = replies.Select(x => x.Id).ToHashSet();
        var thanked = AllThanks().Where(x => replyIds.Contains(x.RantReplyId)).Select(x => x.RantReplyId).ToHashSet();
        var kept = AllBookmarks()
            .Where(x => x.UserId == viewerId && replyIds.Contains(x.RantReplyId))
            .Select(x => x.RantReplyId)
            .ToHashSet();
        // 跟發文者有封鎖關係的回應者：不給 thankedByMe，前端就不會出現「謝謝」。收藏只影響自己，照常
        var blocked = BlockedWith(viewerId);
        foreach (var reply in replies)
        {
            reply.ThankedByMe = blocked.Contains(reply.UserId) ? null : thanked.Contains(reply.Id);
            reply.BookmarkedByMe = kept.Contains(reply.Id);
        }
    }

    /// <summary>跟這個人有封鎖關係的人（不論誰封鎖誰）。</summary>
    private HashSet<string> BlockedWith(string userId)
    {
        var rows = db != null
            ? db.UserBlocks.AsNoTracking()
                .Where(x => x.BlockerId == userId || x.BlockedId == userId)
                .Select(x => new { x.BlockerId, x.BlockedId })
                .ToList()
                .Select(x => (x.BlockerId, x.BlockedId))
            : storage.ReadCollection<UserBlockRecord>("userBlocks")
                .Where(x => x.BlockerId == userId || x.BlockedId == userId)
                .Select(x => (x.BlockerId, x.BlockedId));
        return rows.Select(x => x.BlockerId == userId ? x.BlockedId : x.BlockerId).ToHashSet();
    }

    /// <summary>「收起」：之後這篇不再出現那張卡。只能收自己的貼文。</summary>
    public bool DismissCaughtCard(string rantId, string userId)
    {
        var post = rants.GetPost(rantId, userId);
        if (post == null || post.UserId != userId) return false;
        if (IsDismissed(rantId, userId)) return true;

        TryInsert(DismissalCollection, new RantCardDismissalRecord
        {
            Id = $"dismiss_{Guid.NewGuid():N}",
            UserId = userId,
            RantPostId = rantId,
            CreatedAt = time.GetUtcNow(),
        }, x => db!.RantCardDismissals.Add(x));
        return true;
    }

    /// <summary>
    /// 什麼時候不出現（規格 S23）：
    ///  ・發文還沒滿 24 小時、沒有人回應、貼文已刪、按過收起
    ///  ・貼文被檢舉成立（後台處理過）、或有人以「擔心對方想傷害自己」檢舉過（不論審沒審）
    ///  ・內文提到可能跟自傷有關的字詞
    /// 後兩項的原因一樣：那時候發文者需要的不是「去謝謝大家」的提示。
    /// </summary>
    private bool ShouldShowCaughtCard(RantPost post, int responders, string viewerId)
    {
        if (post.IsDeleted || responders == 0) return false;
        if (time.GetUtcNow() - post.CreatedAt < CaughtCardDelay) return false;
        if (SafetyLexicon.MentionsSelfHarm(post.Content)) return false;
        if (IsDismissed(post.Id, viewerId)) return false;

        if (db != null)
        {
            var target = ReportTargetType.RANT_POST.ToString();
            var resolved = ReportStatus.RESOLVED.ToString();
            var selfHarm = ReportCategory.SELF_HARM.ToString();
            if (db.Reports.AsNoTracking().Any(r =>
                    r.TargetType == target && r.TargetId == post.Id
                    && (r.Status == resolved || r.Category == selfHarm)))
            {
                return false;
            }
        }
        return true;
    }

    // ── 共用 ──

    /// <summary>
    /// 可以被這個人謝、被這個人收藏的回應：是他自己的貼文、貼文沒刪、回應不是他的、回應沒被隱藏。
    /// 可見性完全交給 GetPost：它看不到的，這裡也拿不到。
    /// </summary>
    private (RantPost? Post, RantReply? Reply) ThankableReply(string rantId, string replyId, string userId)
    {
        // GetPost 不標 IsMine（那是 controller 的事），所以直接比對伺服器端的 UserId。
        // 作者刪掉的貼文 UserId 是空的，自然不會等於任何人。
        var post = rants.GetPost(rantId, userId);
        if (post == null || post.IsDeleted || post.UserId != userId) return (null, null);

        var reply = Flatten(post.Replies).FirstOrDefault(x => x.Id == replyId);
        if (reply == null || reply.IsHidden || string.IsNullOrEmpty(reply.UserId) || reply.UserId == userId)
        {
            return (post, null);
        }
        return (post, reply);
    }

    private HashSet<string> LiveReplyIdsBy(string userId)
    {
        if (db != null)
        {
            return db.RantReplies.AsNoTracking()
                .Where(x => x.UserId == userId && x.DeletedAt == null)
                .Select(x => x.Id)
                .ToHashSet();
        }
        return storage.ReadCollection<RantPost>("rantPosts")
            .SelectMany(x => Flatten(x.Replies))
            .Where(x => x.UserId == userId)
            .Select(x => x.Id)
            .ToHashSet();
    }

    private bool IsDismissed(string rantId, string userId)
        => db != null
            ? db.RantCardDismissals.AsNoTracking().Any(x => x.UserId == userId && x.RantPostId == rantId)
            : storage.ReadCollection<RantCardDismissalRecord>(DismissalCollection)
                .Any(x => x.UserId == userId && x.RantPostId == rantId);

    private List<RantReplyThankRecord> AllThanks()
        => db != null
            ? db.RantReplyThanks.AsNoTracking().ToList()
            : storage.ReadCollection<RantReplyThankRecord>(ThanksCollection);

    private List<RantReplyBookmarkRecord> AllBookmarks()
        => db != null
            ? db.RantReplyBookmarks.AsNoTracking().ToList()
            : storage.ReadCollection<RantReplyBookmarkRecord>(BookmarkCollection);

    private bool TryInsert<T>(string collection, T record, Action<T> addToDb) where T : class
    {
        if (db == null)
        {
            storage.InsertOne(collection, record);
            return true;
        }

        addToDb(record);
        try
        {
            db.SaveChanges();
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    internal static IEnumerable<RantReply> Flatten(IEnumerable<RantReply> replies)
        => replies.SelectMany(x => new[] { x }.Concat(Flatten(x.Replies)));

    /// <summary>前幾個字，超過就加「…」。以「字」為單位切，不會把表情符號切成一半。</summary>
    internal static string Excerpt(string? text, int length)
    {
        var value = (text ?? "").ReplaceLineEndings(" ").Trim();
        var info = new StringInfo(value);
        return info.LengthInTextElements <= length ? value : info.SubstringByTextElements(0, length) + "…";
    }
}
