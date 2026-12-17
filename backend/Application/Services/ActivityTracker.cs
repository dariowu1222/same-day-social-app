using System.Collections.Concurrent;
using System.Security.Claims;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;

namespace SameDaySocialApp.Application.Services;

/// <summary>
/// 「這個人最近一次用 App 是什麼時候」。
///
/// users.last_active_at 這個欄位從一開始就在，但全站沒有任何地方寫過它——
/// 2026-12-16 查線上資料，81 列全部是 null。所以配對分不出「昨天還在用的人」
/// 和「三個月沒打開過的人」，兩種人在牌堆裡長得一模一樣；右滑後者只會石沉大海，
/// 而使用者得到的結論是「這個 App 沒有人」。
///
/// 做法：每個帶登入憑證的請求經過時記一筆，同一個人 <see cref="Interval"/> 內只記一次。
/// 判斷在記憶體裡做，真的要寫的時候丟進佇列由背景寫入，所以請求本身不多等任何一趟
/// 資料庫往返（一趟大約 50–75 毫秒，全站 API 不該為這個變慢）。
///
/// 精度刻意只到半小時：配對只需要知道「這幾天有沒有來」。這個欄位也不對外——
/// ProfileController 的說明寫得很清楚，給得出去就等於能盯著任何人何時在線。
///
/// 記憶體裡那張表在重啟後會清空，結果只是每個人多寫一次，不影響正確性。
/// </summary>
public sealed class ActivityTracker
{
    /// <summary>同一個人多久記一次。</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    public sealed record Touch(string UserId, DateTimeOffset At);

    private readonly ConcurrentDictionary<string, DateTimeOffset> lastQueued = new();

    // 有界、滿了丟最舊的：這是輔助資料，塞爆記憶體比少記幾筆嚴重。
    private readonly Channel<Touch> channel = Channel.CreateBounded<Touch>(
        new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    public ChannelReader<Touch> Reader => channel.Reader;

    /// <summary>
    /// 這個人剛剛來過。距離上次記錄還不到 <see cref="Interval"/> 就什麼都不做。
    /// 回傳這次有沒有排進去（給測試看的）。
    /// </summary>
    public bool Seen(string userId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;

        // 同一個人的兩個請求同時進來時只能有一個排進去，所以用比較後交換，不用先讀再寫。
        while (true)
        {
            if (lastQueued.TryGetValue(userId, out var last))
            {
                if (now - last < Interval) return false;
                if (lastQueued.TryUpdate(userId, now, last)) break;
            }
            else if (lastQueued.TryAdd(userId, now))
            {
                break;
            }
        }

        channel.Writer.TryWrite(new Touch(userId, now));
        return true;
    }

    /// <summary>寫入失敗時呼叫，讓這個人的下一個請求重新排一次。</summary>
    public void Forget(string userId) => lastQueued.TryRemove(userId, out _);

    /// <summary>
    /// 把時間寫進 users.last_active_at，只動這一個欄位。
    ///
    /// 不先把整列讀出來：那一列帶著照片網址陣列和自我介紹，為了改一個時間戳
    /// 把它們搬一趟不划算。掛一個只有 id 的空殼、標記這一欄有改，EF 送出去的就是
    /// 一句 UPDATE users SET last_active_at = … WHERE id = …。
    ///
    /// 帳號剛好在這之間被刪掉時 EF 會回報「影響 0 列」，那不是錯誤。
    /// </summary>
    internal static async Task<bool> WriteAsync(AppDbContext db, Touch touch, CancellationToken ct)
    {
        var stub = new UserRecord { Id = touch.UserId };
        db.Users.Attach(stub);
        stub.LastActiveAt = touch.At;
        db.Entry(stub).Property(x => x.LastActiveAt).IsModified = true;

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            db.Entry(stub).State = EntityState.Detached;
        }
    }
}

/// <summary>把佇列裡的活躍記錄一筆一筆寫進資料庫。</summary>
public sealed class ActivityTrackerWorker(
    ActivityTracker tracker,
    IServiceScopeFactory scopes,
    ILogger<ActivityTrackerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var touch in tracker.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetService<AppDbContext>();
                if (db == null) continue;   // JSON 檔案模式不記

                await ActivityTracker.WriteAsync(db, touch, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 單筆失敗不能讓整個背景工作收掉。忘掉這個人，他下一個請求會再排一次。
                tracker.Forget(touch.UserId);
                logger.LogWarning(ex, "最後活躍時間寫入失敗 userId={UserId}", touch.UserId);
            }
        }
    }
}

public static class ActivityTrackingExtensions
{
    /// <summary>
    /// 要放在帳號狀態閘門與 UseAuthorization 之後：走到這裡的請求一定帶著有效的憑證，
    /// 而且帳號沒有被停權或註銷。
    ///
    /// 後台的憑證不算——管理者開後台不代表他在用 App。
    /// </summary>
    public static IApplicationBuilder UseActivityTracking(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            var user = context.User;
            var userId = user?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user?.FindFirst("sub")?.Value;

            if (!string.IsNullOrWhiteSpace(userId)
                && user?.FindFirst(JwtService.AdminScopeClaim)?.Value != JwtService.AdminScopeValue)
            {
                context.RequestServices.GetRequiredService<ActivityTracker>().Seen(userId, DateTimeOffset.UtcNow);
            }

            await next();
        });
}
