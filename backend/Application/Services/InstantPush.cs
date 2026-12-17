using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

// 即時推播：聊天新訊息與配對成功，事件發生當下就推一則。
//
// 為什麼要有：原本全站只有每兩小時一次的彙總推播（見 PushService），當初是怕把人
// 轟炸到關掉通知。但一對一的對話裡，「對方回你了」晚兩小時才知道，這段對話就斷了；
// 而這個 App 的房間太久沒往來還會關閉。樹洞的互動沒那麼趕，維持彙總。
//
// 怕轟炸的顧慮用規則處理，不是用延遲：
//  ・同一個對話，在對方讀到上一則被通知的訊息之前只推一次——連傳十句只響一聲
//  ・安靜時段（預設 23–08 點）不推，隔天早上由彙總推播交代
//  ・收件人自己的開關、單一對話的靜音、檢舉成立後的靜音，全部照彙總推播的規則走
//  ・內容不放訊息本文，只說誰傳了訊息——鎖定畫面上不該出現私人對話
//
// 送信在背景做：呼叫端只是把一筆工作丟進佇列，送訊息的那個請求不多等任何一趟往返。
// Firebase 憑證沒設、或 Push__InstantEnabled=false 時，連佇列都不會進。

/// <summary>推播共用的時間規則。</summary>
internal static class PushClock
{
    private static readonly TimeZoneInfo Taipei = ResolveTaipei();

    private static TimeZoneInfo ResolveTaipei()
    {
        // Linux（Render）用 IANA 名稱、Windows 用自己的 id，兩邊都試
        foreach (var id in new[] { "Asia/Taipei", "Taipei Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        // 台灣固定 UTC+8、沒有日光節約，找不到時區資料時直接寫死也不會錯
        return TimeZoneInfo.CreateCustomTimeZone("TW", TimeSpan.FromHours(8), "Taipei", "Taipei");
    }

    /// <summary>現在是不是安靜時段（台北時間）。起迄相同代表沒有安靜時段。</summary>
    public static bool IsQuiet(PushOptions options, DateTimeOffset nowUtc)
    {
        var hour = TimeZoneInfo.ConvertTime(nowUtc, Taipei).Hour;
        return options.QuietStartHour > options.QuietEndHour
            ? hour >= options.QuietStartHour || hour < options.QuietEndHour
            : hour >= options.QuietStartHour && hour < options.QuietEndHour;
    }
}

/// <summary>
/// 即時推播已經告訴過誰什麼事。
///
/// 兩個用途：
///  1. 即時推播自己用：同一個對話在對方讀之前不要再推第二次。
///  2. 彙總推播用：已經即時通知過的那幾則，兩小時後不要再報一次。
///
/// 只放在記憶體裡。重啟之後清空，最壞的結果是同一件事被多通知一次；
/// 為了省這一次去開一張表、每則訊息多寫一列並不划算。
/// 這也表示它只在單一執行個體下正確——現在就是單一個體，要橫向擴充時得搬進資料庫。
/// </summary>
public sealed class InstantPushLedger
{
    /// <summary>
    /// 資料庫的時間只到微秒，.NET 的到 0.1 微秒。同一則訊息從資料庫讀回來的時間
    /// 會比手上這個差不到一微秒，直接比大小會把「剛好讀到這一則」判成「還沒讀到」，
    /// 那個人之後就再也收不到這個對話的即時推播。所以比較時一律留一微秒的餘裕。
    /// </summary>
    internal static readonly TimeSpan Slack = TimeSpan.FromTicks(10);

    private readonly ConcurrentDictionary<(string RecipientId, string RoomId), DateTimeOffset> messages = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> matches = new();

    /// <summary>這個人在這間房，到這則訊息為止已經通知過了。</summary>
    public void MarkMessage(string recipientId, string roomId, DateTimeOffset messageAt)
        => messages.AddOrUpdate((recipientId, roomId), messageAt, (_, old) => messageAt > old ? messageAt : old);

    /// <summary>這個人在這間房收過即時推播，而且還沒讀到被通知的那一則。</summary>
    public bool HasUnreadNotice(string recipientId, string roomId, DateTimeOffset readUpTo)
        => messages.TryGetValue((recipientId, roomId), out var notified) && readUpTo + Slack < notified;

    /// <summary>這則訊息是不是已經由即時推播通知過了（它本身，或它之前的）。</summary>
    public bool CoversMessage(string recipientId, string roomId, DateTimeOffset createdAt)
        => messages.TryGetValue((recipientId, roomId), out var notified) && createdAt <= notified + Slack;

    /// <summary>這個人到這個時間點為止的配對通知已經即時推過了。</summary>
    public void MarkMatch(string recipientId, DateTimeOffset at)
        => matches.AddOrUpdate(recipientId, at, (_, old) => at > old ? at : old);

    /// <summary>這個人最新的一則配對通知是不是已經即時推過了。</summary>
    public bool CoversMatch(string recipientId, DateTimeOffset latestCreatedAt)
        => matches.TryGetValue(recipientId, out var notified) && latestCreatedAt <= notified;
}

/// <summary>等著送的即時推播。呼叫端只管丟進來。</summary>
public sealed class InstantPushQueue(IPushSender sender, IOptions<PushOptions> options)
{
    public abstract record Job(string RecipientId, DateTimeOffset EventAt);

    /// <summary>有人在聊天室傳了一則訊息。EventAt 是那則訊息的時間。</summary>
    public sealed record MessageJob(string RecipientId, string RoomId, string SenderId, DateTimeOffset EventAt)
        : Job(RecipientId, EventAt);

    /// <summary>兩個人互相同頻了。RoomId 在聊天對象額度已滿時是 null。</summary>
    public sealed record MatchJob(string RecipientId, string? RoomId, DateTimeOffset EventAt)
        : Job(RecipientId, EventAt);

    // 有界、滿了丟最舊的：推播是輔助，塞爆記憶體比漏推幾則嚴重，
    // 而漏掉的那幾則兩小時內還有彙總推播接著。
    private readonly Channel<Job> channel = Channel.CreateBounded<Job>(
        new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    public ChannelReader<Job> Reader => channel.Reader;

    /// <summary>推播沒接通、或被開關關掉時，什麼都不排。</summary>
    public bool IsActive => options.Value.InstantEnabled && sender.IsConfigured;

    public void MessageSent(string roomId, string senderId, IEnumerable<string> recipientIds, DateTimeOffset sentAt)
    {
        if (!IsActive || string.IsNullOrWhiteSpace(roomId)) return;

        foreach (var recipientId in recipientIds)
        {
            if (string.IsNullOrWhiteSpace(recipientId) || recipientId == senderId) continue;
            channel.Writer.TryWrite(new MessageJob(recipientId, roomId, senderId, sentAt));
        }
    }

    public void Matched(string recipientId, string? roomId, DateTimeOffset at)
    {
        if (!IsActive || string.IsNullOrWhiteSpace(recipientId)) return;
        channel.Writer.TryWrite(new MatchJob(recipientId, roomId, at));
    }
}

/// <summary>一筆即時推播最後怎麼了。只有 Sent 代表真的送出去。</summary>
public enum InstantPushOutcome
{
    Sent,
    Quiet,
    NoDevice,
    TurnedOff,
    NotInRoom,
    AlreadyRead,
    AlreadyNotified,
    Muted,
    Reported,
    SendFailed,
}

/// <summary>決定一筆即時推播要不要送、送什麼。</summary>
internal static class InstantPushDispatcher
{
    public const string AppTitle = "同頻 Today";
    public const string MessageBody = "傳了訊息給你";
    public const string AnonymousMessageBody = "你有一則新訊息";
    public const string MatchTitle = "你們互相同頻了";
    public const string MatchBody = "有人和你一樣按下了同頻，開始聊聊吧";

    public static async Task<InstantPushOutcome> HandleAsync(
        AppDbContext db,
        IPushSender sender,
        InstantPushLedger ledger,
        PushOptions options,
        InstantPushQueue.Job job,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (PushClock.IsQuiet(options, nowUtc)) return InstantPushOutcome.Quiet;

        // 從最常讓事情結束的那一關問起：沒裝 App、或沒開通知權限的人沒有任何 token，
        // 一趟就知道，後面的都不必問。
        var tokens = await TokensQuery(db, job.RecipientId).ToListAsync(ct);
        if (tokens.Count == 0) return InstantPushOutcome.NoDevice;

        // 沒有設定列的人就是沒改過預設值，開關預設都是開的。
        var setting = await SwitchesQuery(db, job.RecipientId).FirstOrDefaultAsync(ct);

        return job switch
        {
            InstantPushQueue.MessageJob message => setting is { NotifyMessage: false }
                ? InstantPushOutcome.TurnedOff
                : await HandleMessageAsync(db, sender, ledger, message, tokens, ct),

            InstantPushQueue.MatchJob match => setting is { NotifyMatch: false }
                ? InstantPushOutcome.TurnedOff
                : await HandleMatchAsync(db, sender, ledger, match, tokens, ct),

            _ => InstantPushOutcome.SendFailed,
        };
    }

    private static async Task<InstantPushOutcome> HandleMessageAsync(
        AppDbContext db,
        IPushSender sender,
        InstantPushLedger ledger,
        InstantPushQueue.MessageJob job,
        List<string> tokens,
        CancellationToken ct)
    {
        var membership = await ReadMarkerQuery(db, job.RoomId, job.RecipientId).FirstOrDefaultAsync(ct);

        // 送出之後、輪到這筆之前，對方退出或封鎖了（封鎖會連帶退出房間）。
        if (membership == null) return InstantPushOutcome.NotInRoom;

        // 已讀水位是「讀到哪一則訊息的時間」，跟彙總推播用的是同一個（見 ChatService.MarkRoomRead）。
        var readUpTo = membership.LastReadAt ?? membership.JoinedAt;

        // 對方就開著這個對話，訊息一到就讀掉了。
        if (job.EventAt <= readUpTo + InstantPushLedger.Slack) return InstantPushOutcome.AlreadyRead;

        // 上一則通知他還沒點開。再推一次不會讓他更想回，只會讓他想關通知。
        if (ledger.HasUnreadNotice(job.RecipientId, job.RoomId, readUpTo)) return InstantPushOutcome.AlreadyNotified;

        var roomSetting = await RoomPreferenceQuery(db, job.RoomId, job.RecipientId).FirstOrDefaultAsync(ct);
        if (roomSetting is { Muted: true }) return InstantPushOutcome.Muted;

        // 跟彙總推播同一條規則（PushService 裡有完整的理由）：收件人檢舉過這個人、
        // 而且審核成立了，就不再為他的訊息推播。排隊中的檢舉與 SELF_HARM 不算。
        if (await UpheldReportQuery(db, job.RecipientId, job.SenderId).AnyAsync(ct))
        {
            return InstantPushOutcome.Reported;
        }

        // 收件人幫這個對話取過備註名的話，聊天列表上顯示的是備註名，通知要跟它一致。
        var name = roomSetting?.NoteName;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = await NicknameQuery(db, job.SenderId).FirstOrDefaultAsync(ct);
        }

        var hasName = !string.IsNullOrWhiteSpace(name);
        var result = await sender.SendAsync(
            tokens,
            hasName ? name!.Trim() : AppTitle,
            hasName ? MessageBody : AnonymousMessageBody,
            job.RoomId,
            ct,
            PushKind.Message(job.RoomId));

        await RemoveDeadTokensAsync(db, result.DeadTokens, ct);

        // 一台都沒送到就不要記成「通知過了」，否則他下一則訊息也不會推。
        if (result.SuccessCount == 0) return InstantPushOutcome.SendFailed;

        ledger.MarkMessage(job.RecipientId, job.RoomId, job.EventAt);
        return InstantPushOutcome.Sent;
    }

    private static async Task<InstantPushOutcome> HandleMatchAsync(
        AppDbContext db,
        IPushSender sender,
        InstantPushLedger ledger,
        InstantPushQueue.MatchJob job,
        List<string> tokens,
        CancellationToken ct)
    {
        var result = await sender.SendAsync(
            tokens, MatchTitle, MatchBody, job.RoomId, ct, PushKind.Match(job.RoomId));

        await RemoveDeadTokensAsync(db, result.DeadTokens, ct);

        if (result.SuccessCount == 0) return InstantPushOutcome.SendFailed;

        ledger.MarkMatch(job.RecipientId, job.EventAt);
        return InstantPushOutcome.Sent;
    }

    // ── 查詢 ──
    // 每一句都單獨拆出來、只拿用得到的欄位，原因有兩個：
    // 一是可以交給真的 PostgreSQL 驅動確認翻得出 SQL（QueryTranslationTests）——
    // 其他測試用的記憶體資料庫什麼都跑得動，而這條路在推播接通之前沒有任何真實流量；
    // 二是刻意不併成一句：這是背景工作，慢半秒沒有人等，簡單的查詢不會有意外。

    internal sealed record Switches(bool NotifyMessage, bool NotifyMatch);

    internal sealed record ReadMarker(DateTimeOffset JoinedAt, DateTimeOffset? LastReadAt);

    internal sealed record RoomPreference(bool Muted, string? NoteName);

    internal static IQueryable<string> TokensQuery(AppDbContext db, string userId)
        => db.DeviceTokens.AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => x.Token)
            .Distinct();

    internal static IQueryable<Switches> SwitchesQuery(AppDbContext db, string userId)
        => db.UserSettings.AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => new Switches(x.NotifyMessage, x.NotifyMatch));

    internal static IQueryable<ReadMarker> ReadMarkerQuery(AppDbContext db, string roomId, string userId)
        => db.ChatRoomUsers.AsNoTracking()
            .Where(x => x.ChatRoomId == roomId && x.UserId == userId)
            .Select(x => new ReadMarker(x.JoinedAt, x.LastReadAt));

    internal static IQueryable<RoomPreference> RoomPreferenceQuery(AppDbContext db, string roomId, string userId)
        => db.ChatMemberSettings.AsNoTracking()
            .Where(x => x.ChatRoomId == roomId && x.UserId == userId)
            .Select(x => new RoomPreference(x.Muted, x.NoteName));

    internal static IQueryable<ReportRecord> UpheldReportQuery(AppDbContext db, string reporterId, string reportedUserId)
    {
        var userTarget = ReportTargetType.USER.ToString();
        var resolved = ReportStatus.RESOLVED.ToString();
        var selfHarm = ReportCategory.SELF_HARM.ToString();

        return db.Reports.AsNoTracking().Where(
            r => r.TargetType == userTarget
                 && r.Status == resolved
                 && r.Category != selfHarm
                 && r.ReporterId == reporterId
                 && r.ReportedUserId == reportedUserId);
    }

    internal static IQueryable<string> NicknameQuery(AppDbContext db, string userId)
        => db.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => x.Nickname);

    /// <summary>FCM 明確說已經失效的 token 當場清掉，下一次就不會再對它送。</summary>
    private static async Task RemoveDeadTokensAsync(AppDbContext db, List<string> deadTokens, CancellationToken ct)
    {
        if (deadTokens.Count == 0) return;

        var rows = await db.DeviceTokens.Where(x => deadTokens.Contains(x.Token)).ToListAsync(ct);
        if (rows.Count == 0) return;

        db.DeviceTokens.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>把佇列裡的即時推播一筆一筆送出去。</summary>
public sealed class InstantPushWorker(
    InstantPushQueue queue,
    InstantPushLedger ledger,
    IPushSender sender,
    IOptions<PushOptions> options,
    IServiceScopeFactory scopes,
    ILogger<InstantPushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetService<AppDbContext>();
                if (db == null) continue;   // JSON 檔案模式沒有 device_tokens，推不了

                var outcome = await InstantPushDispatcher.HandleAsync(
                    db, sender, ledger, options.Value, job, DateTimeOffset.UtcNow, stoppingToken);

                // 這條鏈路唯一的可觀測性。不記是誰、也不記內容，只記種類與結果——
                // 接通推播那天要靠這一行判斷「沒收到」是哪一關擋掉的。
                logger.LogInformation("即時推播 {Kind} → {Outcome}", job.GetType().Name, outcome);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 單筆失敗不能讓整個背景工作收掉。這一則就算了，彙總推播會接著。
                logger.LogWarning(ex, "即時推播處理失敗 {Kind}", job.GetType().Name);
            }
        }
    }
}
