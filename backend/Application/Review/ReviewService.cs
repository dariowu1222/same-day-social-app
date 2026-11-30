using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Review;

public sealed record ReviewEntry(string Id, string Content, EventType EventType, List<EmotionTag> EmotionTags, DateTimeOffset CreatedAt);

/// <summary>
/// 回顧頁的一天。Mood 是當天出現最多次的心情（同次數取最後寫的那則的第一個）；
/// EventType 同理。沒寫的那天 HasEntry = false，其他欄位是空的。
/// </summary>
public sealed record ReviewDay(
    string Date,
    bool HasEntry,
    EmotionTag? Mood,
    List<EmotionTag> EmotionTags,
    EventType? EventType,
    List<ReviewEntry> Entries);

public sealed record EventCount(EventType EventType, int Count);

public sealed record MoodPoint(string Date, EmotionTag? Mood);

/// <summary>長期起伏與常見的事（Plus，即時計算）。不給百分比：畫面上不顯示百分比。</summary>
public sealed record ReviewSummary(string Range, string From, string To, List<EventCount> TopEventTypes, List<MoodPoint> MoodSeries);

/// <summary>每月心情卡。Saved = 已經存成成品（Plus 到期後照樣看得到）。</summary>
public sealed record MonthCard(
    string Period,
    int DaysWritten,
    int EntryCount,
    EmotionTag? Mood,
    Dictionary<EmotionTag, int> EmotionCounts,
    List<EventCount> TopEventTypes,
    bool Complete,
    bool EnoughData,
    int DaysNeeded,
    bool Saved);

public sealed record YearMonth(string Period, int DaysWritten, EmotionTag? Mood);

/// <summary>年度回顧冊（這一年的你）。</summary>
public sealed record YearBook(
    string Period,
    int DaysWritten,
    int EntryCount,
    EmotionTag? Mood,
    List<EventCount> TopEventTypes,
    List<YearMonth> Months,
    bool Complete,
    bool EnoughData,
    bool Saved);

/// <summary>AI 月回顧。Generator 記是哪一個產生的（目前只有不連網路的 offline）。</summary>
public sealed record AiMonthReview(
    string Period, string Text, int DaysWritten, bool EnoughData, int DaysNeeded, string Generator, bool Saved);

public enum ReviewAccess
{
    Ok,

    /// <summary>沒有 Plus，而且沒有已經產生過的成品。</summary>
    PlusRequired,

    /// <summary>AI 月回顧：本人還沒同意（或已經撤回），不產生新的。</summary>
    ConsentRequired,

    /// <summary>參數不合法（日期格式、範圍太大等）。</summary>
    BadRequest,
}

public sealed record ReviewResult<T>(ReviewAccess Access, T? Value) where T : class;

/// <summary>
/// 回顧（UI 規格 S13、4.2）。資料來源是本人每天的今日紀錄：心情標籤、事件類型、日期。
///
/// 權限：
///  ・最近 7 天（含原文）免費
///  ・更早的日子、長期起伏、常見的事：Plus 才能即時查
///  ・每月心情卡、年度回顧冊：Plus 才能產生；已經產生（已結束的月份第一次打開時存下來）的，
///    Plus 到期之後照樣讀得到——規格的「已產生的成品照樣能看、能匯出，不再產生新的」
///
/// 日期一律是台灣時間的日曆日。「今天」看伺服器時鐘，不收前端給的時間。
/// 底下的今日紀錄從來不會因為 Plus 到期而刪除。
/// </summary>
public sealed class ReviewService
{
    public const int FreeDays = 7;
    public const int MaxRangeDays = 400;

    /// <summary>每月心情卡至少要寫幾天才出現（「再寫幾天，這個月的卡片就會出現」）。</summary>
    public const int MonthCardMinDays = 5;

    /// <summary>年度回顧冊至少要寫幾天才有內容（PM 定案 30 天）。</summary>
    public const int YearBookMinDays = 30;

    private const string ArtifactCollection = "reviewArtifacts";
    private static readonly TimeSpan Taiwan = TimeSpan.FromHours(8);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private const string ConsentCollection = "aiReviewConsents";

    private readonly AppDbContext? db;
    private readonly JsonStorageService storage;
    private readonly EntitlementService entitlements;
    private readonly IAiMonthReviewer reviewer;
    private readonly TimeProvider time;

    public ReviewService(
        IServiceProvider services, JsonStorageService storage, EntitlementService entitlements,
        IAiMonthReviewer reviewer, TimeProvider time)
    {
        db = services.GetService<AppDbContext>();
        this.storage = storage;
        this.entitlements = entitlements;
        this.reviewer = reviewer;
        this.time = time;
    }

    public DateOnly TodayInTaiwan() => DateOnly.FromDateTime(time.GetUtcNow().ToOffset(Taiwan).DateTime);

    // ── 每一天（免費 7 天，更早要 Plus）──

    public ReviewResult<List<ReviewDay>> Days(string userId, DateOnly? from, DateOnly? to)
    {
        var today = TodayInTaiwan();
        var end = to ?? today;
        var start = from ?? end.AddDays(-(FreeDays - 1));
        if (end > today) end = today;
        if (start > end || end.DayNumber - start.DayNumber + 1 > MaxRangeDays)
        {
            return new(ReviewAccess.BadRequest, null);
        }

        var freeStart = today.AddDays(-(FreeDays - 1));
        if (start < freeStart && !entitlements.Has(userId, Features.LongReview))
        {
            return new(ReviewAccess.PlusRequired, null);
        }

        var byDay = EntriesBetween(userId, start, end)
            .GroupBy(x => DayOf(x.CreatedAt))
            .ToDictionary(x => x.Key, x => x.OrderBy(e => e.CreatedAt).ToList());

        var days = new List<ReviewDay>();
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            if (!byDay.TryGetValue(day, out var entries))
            {
                days.Add(new ReviewDay(Iso(day), false, null, [], null, []));
                continue;
            }
            days.Add(new ReviewDay(
                Iso(day),
                true,
                DominantMood(entries),
                entries.SelectMany(x => x.EmotionTags).Distinct().ToList(),
                DominantEvent(entries),
                entries.Select(x => new ReviewEntry(x.Id, x.Content, x.EventType, x.EmotionTags, x.CreatedAt)).ToList()));
        }
        return new(ReviewAccess.Ok, days);
    }

    // ── 長期起伏、常見的事（Plus，即時計算）──

    public ReviewResult<ReviewSummary> Summary(string userId, string? range)
    {
        var days = range switch
        {
            "4w" => 28,
            "3m" => 91,
            "6m" => 182,
            _ => 0,
        };
        if (days == 0) return new(ReviewAccess.BadRequest, null);
        if (!entitlements.Has(userId, Features.LongReview)) return new(ReviewAccess.PlusRequired, null);

        var end = TodayInTaiwan();
        var start = end.AddDays(-(days - 1));
        var entries = EntriesBetween(userId, start, end);
        var byDay = entries.GroupBy(x => DayOf(x.CreatedAt)).ToDictionary(x => x.Key, x => x.ToList());

        var series = new List<MoodPoint>();
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            series.Add(new MoodPoint(Iso(day), byDay.TryGetValue(day, out var list) ? DominantMood(list) : null));
        }

        return new(ReviewAccess.Ok, new ReviewSummary(range!, Iso(start), Iso(end), TopEvents(entries), series));
    }

    // ── 每月心情卡 ──

    public ReviewResult<MonthCard> Month(string userId, int year, int month)
    {
        if (year < 2000 || year > 9999 || month is < 1 or > 12) return new(ReviewAccess.BadRequest, null);
        var period = $"{year:D4}-{month:D2}";

        var saved = Artifact<MonthCard>(userId, ReviewArtifactKinds.Month, period);
        if (saved != null) return new(ReviewAccess.Ok, saved with { Saved = true });

        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var today = TodayInTaiwan();
        if (first > today) return new(ReviewAccess.BadRequest, null);
        if (!CanMakeBook(userId, first, last)) return new(ReviewAccess.PlusRequired, null);

        var entries = EntriesBetween(userId, first, last < today ? last : today);
        var daysWritten = entries.Select(x => DayOf(x.CreatedAt)).Distinct().Count();
        var complete = last < today;
        var enough = daysWritten >= MonthCardMinDays;

        var card = new MonthCard(
            period,
            daysWritten,
            entries.Count,
            DominantMood(entries),
            entries.SelectMany(x => x.EmotionTags).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count()),
            TopEvents(entries),
            complete,
            enough,
            Math.Max(0, MonthCardMinDays - daysWritten),
            Saved: false);

        // 已經結束、而且有內容的月份才存成成品：進行中的月份資料還在變
        if (complete && enough && SaveArtifact(userId, ReviewArtifactKinds.Month, period, card))
        {
            card = card with { Saved = true };
        }
        return new(ReviewAccess.Ok, card);
    }

    // ── 年度回顧冊 ──

    public ReviewResult<YearBook> Year(string userId, int year)
    {
        if (year < 2000 || year > 9999) return new(ReviewAccess.BadRequest, null);
        var period = $"{year:D4}";

        var saved = Artifact<YearBook>(userId, ReviewArtifactKinds.Year, period);
        if (saved != null) return new(ReviewAccess.Ok, saved with { Saved = true });

        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        var today = TodayInTaiwan();
        if (first > today) return new(ReviewAccess.BadRequest, null);
        if (!CanMakeBook(userId, first, last)) return new(ReviewAccess.PlusRequired, null);

        var entries = EntriesBetween(userId, first, last < today ? last : today);
        var months = Enumerable.Range(1, 12)
            .Select(m =>
            {
                var inMonth = entries.Where(x => DayOf(x.CreatedAt).Month == m).ToList();
                return new YearMonth($"{year:D4}-{m:D2}", inMonth.Select(x => DayOf(x.CreatedAt)).Distinct().Count(),
                    DominantMood(inMonth));
            })
            .ToList();
        var daysWritten = entries.Select(x => DayOf(x.CreatedAt)).Distinct().Count();
        var complete = last < today;
        var enough = daysWritten >= YearBookMinDays;

        var book = new YearBook(period, daysWritten, entries.Count, DominantMood(entries), TopEvents(entries),
            months, complete, enough, Saved: false);
        if (complete && enough && SaveArtifact(userId, ReviewArtifactKinds.Year, period, book))
        {
            book = book with { Saved = true };
        }
        return new(ReviewAccess.Ok, book);
    }

    // ── AI 月回顧（S14）──
    //
    // ・預設關閉，本人要自己打開（要有 Plus 才能打開）；隨時可以關掉，關掉後不再送出任何內容
    // ・每次開關都記一筆，不改舊的（ai_review_consents）
    // ・只送本人自己寫的、那個月的今日紀錄。不含樹洞、聊天、任何別人的內容
    // ・已產生的照樣能看能匯出（Plus 到期、或關掉時選「留著」）；選「一起刪掉」就刪

    public bool AiConsented(string userId)
        => AllConsents().Where(x => x.UserId == userId).OrderBy(x => x.At).LastOrDefault()?.Action
           == AiConsentActions.Granted;

    public ReviewAccess SetAiConsent(string userId, bool enabled, bool deleteExisting)
    {
        if (enabled && !entitlements.Has(userId, Features.AiMonthlyReview)) return ReviewAccess.PlusRequired;

        if (enabled != AiConsented(userId))
        {
            var record = new AiReviewConsentRecord
            {
                Id = $"consent_{Guid.NewGuid():N}",
                UserId = userId,
                Action = enabled ? AiConsentActions.Granted : AiConsentActions.Revoked,
                At = time.GetUtcNow(),
            };
            if (db != null)
            {
                db.AiReviewConsents.Add(record);
                db.SaveChanges();
            }
            else
            {
                storage.InsertOne(ConsentCollection, record);
            }
        }

        if (!enabled && deleteExisting) DeleteArtifacts(userId, ReviewArtifactKinds.AiMonth);
        return ReviewAccess.Ok;
    }

    public ReviewResult<AiMonthReview> AiMonth(string userId, int year, int month)
    {
        if (year < 2000 || year > 9999 || month is < 1 or > 12) return new(ReviewAccess.BadRequest, null);
        var period = $"{year:D4}-{month:D2}";

        var saved = Artifact<AiMonthReview>(userId, ReviewArtifactKinds.AiMonth, period);
        if (saved != null) return new(ReviewAccess.Ok, saved with { Saved = true });

        if (!entitlements.Has(userId, Features.AiMonthlyReview)) return new(ReviewAccess.PlusRequired, null);
        if (!AiConsented(userId)) return new(ReviewAccess.ConsentRequired, null);

        // 只寫已經結束的月份：月回顧是回頭看一整個月，進行中的月份還沒寫完
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        if (last >= TodayInTaiwan()) return new(ReviewAccess.BadRequest, null);

        var ownEntries = EntriesBetween(userId, first, last);
        var daysWritten = ownEntries.Select(x => DayOf(x.CreatedAt)).Distinct().Count();
        if (daysWritten < MonthCardMinDays)
        {
            return new(ReviewAccess.Ok, new AiMonthReview(period, "", daysWritten, false,
                MonthCardMinDays - daysWritten, reviewer.Name, Saved: false));
        }

        var review = new AiMonthReview(period, reviewer.Review(period, ownEntries), daysWritten, true, 0,
            reviewer.Name, Saved: false);
        if (SaveArtifact(userId, ReviewArtifactKinds.AiMonth, period, review)) review = review with { Saved = true };
        return new(ReviewAccess.Ok, review);
    }

    private void DeleteArtifacts(string userId, string kind)
    {
        if (db != null)
        {
            db.ReviewArtifacts.RemoveRange(db.ReviewArtifacts.Where(x => x.UserId == userId && x.Kind == kind));
            db.SaveChanges();
            return;
        }
        var all = storage.ReadCollection<ReviewArtifactRecord>(ArtifactCollection);
        storage.WriteCollection(ArtifactCollection, all.Where(x => !(x.UserId == userId && x.Kind == kind)).ToList());
    }

    public List<AiReviewConsentRecord> ConsentsOf(string userId)
        => AllConsents().Where(x => x.UserId == userId).OrderBy(x => x.At).ToList();

    private List<AiReviewConsentRecord> AllConsents()
        => db != null
            ? db.AiReviewConsents.AsNoTracking().ToList()
            : storage.ReadCollection<AiReviewConsentRecord>(ConsentCollection);

    /// <summary>
    /// 能不能做這段期間的回顧冊（月心情卡、年冊）：現在是 Plus，或這段期間內任何一天是 Plus。
    /// 後者讓 Plus 到期之後，訂閱期間的月份照樣做得出來，不必當時剛好打開過（PM 定案）。
    /// 完全在 Plus 之外的期間不做——那是「不再產生新的」。
    /// </summary>
    private bool CanMakeBook(string userId, DateOnly first, DateOnly last)
        => entitlements.Has(userId, Features.LongReview)
           || entitlements.HadPlusDuring(
               userId,
               new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), Taiwan).ToUniversalTime(),
               new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), Taiwan).ToUniversalTime());

    /// <summary>這個人已經產生的成品（匯出與回顧冊清單用）。不論現在有沒有 Plus。</summary>
    public List<ReviewArtifactRecord> ArtifactsOf(string userId)
        => AllArtifacts().Where(x => x.UserId == userId).OrderBy(x => x.Kind).ThenBy(x => x.Period).ToList();

    // ── 計算 ──

    /// <summary>出現最多次的心情。同次數時取最後寫的那則裡先出現的那個——最近的感受比較代表那段時間的結尾。</summary>
    internal static EmotionTag? DominantMood(IReadOnlyCollection<TodayEntry> entries)
    {
        if (entries.Count == 0) return null;
        var ordered = entries.OrderBy(x => x.CreatedAt).ToList();
        var lastSeen = new Dictionary<EmotionTag, int>();
        for (var i = 0; i < ordered.Count; i++)
        {
            foreach (var tag in ordered[i].EmotionTags) lastSeen[tag] = i;
        }
        return ordered.SelectMany(x => x.EmotionTags)
            .GroupBy(x => x)
            .OrderByDescending(x => x.Count())
            .ThenByDescending(x => lastSeen[x.Key])
            .Select(x => (EmotionTag?)x.Key)
            .FirstOrDefault();
    }

    internal static EventType? DominantEvent(IReadOnlyCollection<TodayEntry> entries)
        => entries.Count == 0
            ? null
            : entries.GroupBy(x => x.EventType)
                .OrderByDescending(x => x.Count())
                .ThenByDescending(x => x.Max(e => e.CreatedAt))
                .First().Key;

    /// <summary>最常出現的三種事件。「隨便聊聊」（RANDOM）不算一件事，不列。</summary>
    internal static List<EventCount> TopEvents(IEnumerable<TodayEntry> entries)
        => entries.Where(x => x.EventType != EventType.RANDOM)
            .GroupBy(x => x.EventType)
            .Select(x => new EventCount(x.Key, x.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.EventType)
            .Take(3)
            .ToList();

    private List<TodayEntry> EntriesBetween(string userId, DateOnly from, DateOnly to)
    {
        // 台灣的日曆日換成 UTC 再查：Npgsql 寫 timestamptz 參數只收 offset 0 的 DateTimeOffset，
        // 帶 +08:00 進去會直接丟例外（記憶體資料庫的測試抓不到這件事）
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), Taiwan).ToUniversalTime();
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), Taiwan).ToUniversalTime();

        if (db != null)
        {
            return db.TodayEntries.AsNoTracking()
                .Where(x => x.UserId == userId && x.CreatedAt >= start && x.CreatedAt < end)
                .AsEnumerable()
                .Select(x => x.ToDomain())
                .ToList();
        }
        return storage.ReadCollection<TodayEntry>("todayEntries")
            .Where(x => x.UserId == userId && x.CreatedAt >= start && x.CreatedAt < end)
            .ToList();
    }

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Taiwan).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    private T? Artifact<T>(string userId, string kind, string period) where T : class
    {
        var record = AllArtifacts().FirstOrDefault(x => x.UserId == userId && x.Kind == kind && x.Period == period);
        return record == null ? null : JsonSerializer.Deserialize<T>(record.Payload, Json);
    }

    private bool SaveArtifact<T>(string userId, string kind, string period, T value)
    {
        var record = new ReviewArtifactRecord
        {
            Id = $"artifact_{Guid.NewGuid():N}",
            UserId = userId,
            Kind = kind,
            Period = period,
            Payload = JsonSerializer.Serialize(value, Json),
            CreatedAt = time.GetUtcNow(),
        };

        if (db == null)
        {
            storage.InsertOne(ArtifactCollection, record);
            return true;
        }

        db.ReviewArtifacts.Add(record);
        try
        {
            db.SaveChanges();
            return true;
        }
        catch (DbUpdateException)
        {
            // 同時打開兩次：另一個請求已經存了，這一份不存也沒關係
            db.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    private List<ReviewArtifactRecord> AllArtifacts()
        => db != null
            ? db.ReviewArtifacts.AsNoTracking().ToList()
            : storage.ReadCollection<ReviewArtifactRecord>(ArtifactCollection);
}
