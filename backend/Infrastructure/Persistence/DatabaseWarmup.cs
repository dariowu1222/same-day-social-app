using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using SameDaySocialApp.Application.Services;

namespace SameDaySocialApp.Infrastructure.Persistence;

/// <summary>
/// 後端啟動時先把資料庫這條路走一遍。
///
/// 為什麼需要：部署完之後，伺服器明明醒著（健康檢查很快就回），
/// 第一個要讀資料的請求卻要等十幾秒，之後才回到 1 秒上下。那十幾秒是程式啟動後
/// 第一次用資料庫要付的固定成本——建 EF 的模型、開第一條連線、編譯第一個查詢——
/// 全部落在第一個打開 App 的人身上。外部的保活服務打的是 /health，不碰資料庫，
/// 所以它只能讓伺服器不睡，幫不了這一段。
///
/// 做法：啟動後在背景自己先付掉。不擋啟動、不擋健康檢查；暖機失敗只記一行警告，
/// 行為跟沒有這個服務時完全一樣（第一個請求照舊自己付）。
///
/// 只做讀取。這裡跑的每一步都不能寫資料——它每次部署都會執行。
///
/// 要關掉：設定 <c>Database:WarmupOnStart=false</c>（環境變數 <c>Database__WarmupOnStart</c>），不必改程式。
/// </summary>
public sealed class DatabaseWarmupService(
    IServiceScopeFactory scopes,
    ILogger<DatabaseWarmupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // BackgroundService 會同步跑到第一個 await 才把控制權還給主機。
        // 不先讓出去的話，啟動（連同 Render 等的健康檢查）要等整段暖機做完。
        await Task.Yield();

        var result = await DatabaseWarmup.RunAsync(scopes, stoppingToken);

        if (result.Skipped)
        {
            logger.LogInformation("資料庫暖機略過：沒有設定資料庫（JSON 檔案模式）");
        }
        else if (result.Failure != null)
        {
            if (stoppingToken.IsCancellationRequested) return;   // 還沒暖完就被要求關機，不是問題
            logger.LogWarning(result.Failure,
                "資料庫暖機沒有做完，第一個請求會照舊比較慢 step={Step} elapsedMs={ElapsedMs}",
                result.FailedStep, result.TotalMs);
        }
        else
        {
            logger.LogInformation(
                "資料庫暖機完成 totalMs={TotalMs} modelMs={ModelMs} firstQueryMs={FirstQueryMs} wallMs={WallMs} poolMs={PoolMs}",
                result.TotalMs, result.ModelMs, result.FirstQueryMs, result.WallMs, result.PoolMs);
        }
    }
}

/// <summary>暖機的結果。四段各花多久會寫進紀錄，之後要知道慢在哪一段就看這一行。</summary>
public sealed record WarmupResult(
    bool Skipped, long ModelMs, long FirstQueryMs, long WallMs, long PoolMs, long TotalMs,
    string? FailedStep = null, Exception? Failure = null);

public static class DatabaseWarmup
{
    public static async Task<WarmupResult> RunAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        long modelMs = 0, firstQueryMs = 0, wallMs = 0, poolMs = 0;
        var step = "model";

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db == null) return new WarmupResult(true, 0, 0, 0, 0, total.ElapsedMilliseconds);

            // 1. 模型：EF 第一次被用到時才把所有資料表的對應關係建起來，純 CPU。
            var watch = Stopwatch.StartNew();
            _ = db.Model;
            modelMs = watch.ElapsedMilliseconds;

            // 2. 第一條連線加第一個查詢：TLS、pooler 登入、查詢管線第一次編譯。
            step = "firstQuery";
            watch.Restart();
            await db.Users.AsNoTracking().AnyAsync(ct);
            firstQueryMs = watch.ElapsedMilliseconds;

            // 3. 樹洞牆：不用登入就會打到的第一個畫面，查詢也是全站最複雜的幾個之一。
            //    走跟 API 一樣的那個方法，編譯出來的才是使用者真的會用到的查詢。
            //    兩種都跑：新版 App 要的是摘要，已經上架的舊版要的是連回應一起的完整版，查詢不一樣。
            step = "wall";
            watch.Restart();
            var rants = scope.ServiceProvider.GetService<RantService>();
            rants?.GetPublicPosts(repliesAsSummary: true);
            rants?.GetPublicPosts(repliesAsSummary: false);
            wallMs = watch.ElapsedMilliseconds;

            // 4. 把要留著的那幾條連線一次開好。一個畫面通常同時發兩三個請求，
            //    只開一條的話，另外幾個請求還是要各自等一條新的。
            step = "pool";
            watch.Restart();
            if (db.Database.IsRelational())
            {
                await Task.WhenAll(Enumerable.Range(0, ConnectionPoolDefaults.WarmConnections)
                    .Select(_ => PingAsync(scopes, ct)));
            }
            poolMs = watch.ElapsedMilliseconds;

            return new WarmupResult(false, modelMs, firstQueryMs, wallMs, poolMs, total.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            // 暖機是加分項，任何失敗都不能往外丟——未處理的例外會讓整個主機停下來。
            return new WarmupResult(false, modelMs, firstQueryMs, wallMs, poolMs, total.ElapsedMilliseconds,
                FailedStep: step, Failure: ex);
        }
    }

    private static async Task PingAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
    }
}
