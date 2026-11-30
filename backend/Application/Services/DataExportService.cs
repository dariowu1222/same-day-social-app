using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Review;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

public sealed record DataExportStatus(string ExportId, string Status, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public enum ExportRequestError
{
    None,

    /// <summary>今天已經匯出過了（台灣日期）。</summary>
    AlreadyToday,
}

/// <summary>
/// 匯出我的原始資料（UI 規格 S24，免費，任何訂閱狀態都能用）。PM 定案先做 JSON。
///
/// 內容只有本人的：個人資料、今日紀錄、自己發的樹洞貼文與回應、收到的感謝、收藏、
/// 回顧成品（月心情卡、年冊、AI 月回顧）、AI 同意紀錄、購買紀錄。
/// 別人寫的內容只有「你收藏的那一則回應」（規格明訂）；自己的回應只附貼文代號，不附別人的貼文內容。
///
/// 資料量小，當場整理好就存起來（status 直接是 ready）；7 天內可以下載。
/// 每天一次，防止被拿來反覆打資料庫。
/// </summary>
public sealed class DataExportService
{
    public static readonly TimeSpan DownloadWindow = TimeSpan.FromDays(7);
    private const string Collection = "dataExports";
    private static readonly TimeSpan Taiwan = TimeSpan.FromHours(8);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 中文直接可讀
    };

    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly ProfileLookup profiles;
    private readonly RantGratitudeService gratitude;
    private readonly ReviewService review;
    private readonly BillingService billing;
    private readonly NotificationService notifications;
    private readonly TimeProvider time;

    public DataExportService(
        IServiceProvider services, JsonStorageService storage, ProfileLookup profiles, RantGratitudeService gratitude,
        ReviewService review, BillingService billing, NotificationService notifications, TimeProvider time)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.profiles = profiles;
        this.gratitude = gratitude;
        this.review = review;
        this.billing = billing;
        this.notifications = notifications;
        this.time = time;
    }

    public (ExportRequestError Error, DataExportStatus? Status) Request(string userId)
    {
        var now = time.GetUtcNow();
        var today = now.ToOffset(Taiwan).Date;
        if (ExportsOf(userId).Any(x => x.CreatedAt.ToOffset(Taiwan).Date == today))
        {
            return (ExportRequestError.AlreadyToday, null);
        }

        var record = new DataExportRecord
        {
            Id = $"export_{Guid.NewGuid():N}",
            UserId = userId,
            CreatedAt = now,
            ExpiresAt = now + DownloadWindow,
        };
        try
        {
            record.Payload = JsonSerializer.Serialize(Build(userId, now), Json);
            record.Status = "ready";
        }
        catch (Exception)
        {
            record.Status = "failed";
        }
        Save(record);

        if (record.Status == "ready")
        {
            notifications.Add(userId, "DATA_EXPORT_READY", "資料匯出", "你的資料已經整理好了", linkType: "data_export", linkId: record.Id);
        }
        return (ExportRequestError.None, StatusOf(record));
    }

    /// <summary>只有本人查得到自己的匯出；過期的回 expired。</summary>
    public DataExportStatus? Status(string userId, string exportId)
    {
        var record = ExportsOf(userId).FirstOrDefault(x => x.Id == exportId);
        return record == null ? null : StatusOf(record);
    }

    /// <summary>這個人最近一份匯出（隱私頁那一列要顯示「下載我的資料」或「匯出我的資料」）。沒有回 null。</summary>
    public DataExportStatus? Latest(string userId)
    {
        var record = ExportsOf(userId).OrderByDescending(x => x.CreatedAt).FirstOrDefault();
        return record == null ? null : StatusOf(record);
    }

    /// <summary>下載內容。不是本人的、過期的、沒準備好的都回 null。</summary>
    public string? Download(string userId, string exportId)
    {
        var record = ExportsOf(userId).FirstOrDefault(x => x.Id == exportId);
        if (record is not { Status: "ready" } || record.ExpiresAt <= time.GetUtcNow()) return null;
        return record.Payload;
    }

    private DataExportStatus StatusOf(DataExportRecord record)
        => new(record.Id, record.ExpiresAt <= time.GetUtcNow() ? "expired" : record.Status, record.CreatedAt, record.ExpiresAt);

    private object Build(string userId, DateTimeOffset now)
    {
        var profile = profiles.Find(userId);
        return new
        {
            exportedAt = now,
            note = "這是你在同頻 Today 的資料。別人寫的內容只包含你收藏的回應",
            profile,
            todayEntries = TodayEntries(userId).Select(x => new
            {
                x.CreatedAt, x.Content, x.EventType, x.EmotionTags, x.ResponseMode, x.Visibility,
            }),
            rantPosts = RantPosts(userId),
            rantReplies = RantReplies(userId),
            thanksReceived = gratitude.ThanksReceivedBy(userId).Select(x => new
            {
                x.CreatedAt, thanks = x.PresetText, yourReply = x.ReplyExcerpt, x.RantPostId,
            }),
            bookmarks = gratitude.BookmarksOf(userId).Where(x => !x.Gone).Select(x => new
            {
                x.BookmarkedAt, reply = x.ReplyContent, x.RantPostId,
            }),
            reviews = review.ArtifactsOf(userId).Select(x => new
            {
                kind = x.Kind, period = x.Period, createdAt = x.CreatedAt, content = JsonDocument.Parse(x.Payload).RootElement,
            }),
            aiMonthlyReviewConsents = review.ConsentsOf(userId).Select(x => new { x.Action, x.At }),
            // 購買憑證不放：那是可以拿去兌換的東西
            purchases = billing.PurchasesOf(userId).Select(x => new
            {
                x.ProductId, x.Kind, x.Status, x.PriceTwd, x.IsTrial, x.StartsAt, x.ExpiresAt, x.OrderId,
            }),
        };
    }

    private List<TodayEntry> TodayEntries(string userId)
        => db != null
            ? db.TodayEntries.AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.CreatedAt)
                .AsEnumerable().Select(x => x.ToDomain()).ToList()
            : storage.ReadCollection<TodayEntry>("todayEntries").Where(x => x.UserId == userId).OrderBy(x => x.CreatedAt).ToList();

    private IEnumerable<object> RantPosts(string userId)
    {
        if (db != null)
        {
            return db.RantPosts.AsNoTracking()
                .Where(x => x.UserId == userId && x.DeletedAt == null)
                .OrderBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.CreatedAt, x.Content, x.Mode, x.HashTags, x.ImageUrls, x.AudioUrl })
                .ToList();
        }
        return storage.ReadCollection<RantPost>("rantPosts")
            .Where(x => x.UserId == userId)
            .Select(x => new { x.Id, x.CreatedAt, x.Content, x.Mode, x.HashTags, x.ImageUrls, x.AudioUrl })
            .ToList();
    }

    private IEnumerable<object> RantReplies(string userId)
    {
        if (db != null)
        {
            return db.RantReplies.AsNoTracking()
                .Where(x => x.UserId == userId && x.DeletedAt == null)
                .OrderBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.RantPostId, x.CreatedAt, x.Content, x.ImageUrl, x.AudioUrl })
                .ToList();
        }
        return storage.ReadCollection<RantPost>("rantPosts")
            .SelectMany(post => RantGratitudeService.Flatten(post.Replies).Select(reply => (post, reply)))
            .Where(x => x.reply.UserId == userId)
            .Select(x => new { x.reply.Id, RantPostId = x.post.Id, x.reply.CreatedAt, x.reply.Content, x.reply.ImageUrl, x.reply.AudioUrl })
            .ToList();
    }

    private List<DataExportRecord> ExportsOf(string userId)
        => db != null
            ? db.DataExports.AsNoTracking().Where(x => x.UserId == userId).ToList()
            : storage.ReadCollection<DataExportRecord>(Collection).Where(x => x.UserId == userId).ToList();

    private void Save(DataExportRecord record)
    {
        if (db != null)
        {
            db.DataExports.Add(record);
            db.SaveChanges();
            return;
        }
        storage.InsertOne(Collection, record);
    }
}
