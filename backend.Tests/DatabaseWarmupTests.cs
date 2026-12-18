using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 啟動時的資料庫暖機。
///
/// 它每次部署都會跑，而且跑在主機的背景服務裡——背景服務丟出未處理的例外會讓整個
/// 後端停下來。所以這裡守的是三件事：不寫資料、沒有資料庫時安靜略過、
/// 怎麼失敗都不往外丟。「有沒有變快」量不出來，要看線上那一行紀錄。
/// </summary>
public sealed class DatabaseWarmupTests
{
    [Fact]
    public async Task RunsEveryStepAndReportsTimings()
    {
        using var provider = Build(nameof(RunsEveryStepAndReportsTimings), withDatabase: true);

        var result = await DatabaseWarmup.RunAsync(provider.GetRequiredService<IServiceScopeFactory>(), CancellationToken.None);

        Assert.False(result.Skipped);
        Assert.Null(result.Failure);
        Assert.Null(result.FailedStep);
        Assert.True(result.TotalMs >= 0);
    }

    /// <summary>暖機只能讀。它跑完之後，每一張表的筆數都要跟跑之前一樣。</summary>
    [Fact]
    public async Task WritesNothing()
    {
        using var provider = Build(nameof(WritesNothing), withDatabase: true);
        int Rows()
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return db.Users.Count() + db.RantPosts.Count() + db.RantReplies.Count() + db.RantReactions.Count()
                + db.TodayEntries.Count() + db.Matches.Count();
        }

        var before = Rows();
        await DatabaseWarmup.RunAsync(provider.GetRequiredService<IServiceScopeFactory>(), CancellationToken.None);

        Assert.Equal(before, Rows());
        Assert.True(before > 0, "測試資料沒有放進去的話，這個測試什麼都沒驗到");
    }

    /// <summary>本機用 JSON 檔案模式開發時沒有資料庫，暖機要安靜略過。</summary>
    [Fact]
    public async Task SkipsQuietlyWithoutADatabase()
    {
        using var provider = Build(nameof(SkipsQuietlyWithoutADatabase), withDatabase: false);

        var result = await DatabaseWarmup.RunAsync(provider.GetRequiredService<IServiceScopeFactory>(), CancellationToken.None);

        Assert.True(result.Skipped);
        Assert.Null(result.Failure);
    }

    /// <summary>資料庫連不上（部署當下資料庫剛好在維護）時，暖機回報失敗在哪一步，但不丟例外。</summary>
    [Fact]
    public async Task AFailureIsReportedNotThrown()
    {
        var services = new ServiceCollection();
        services.AddScoped<AppDbContext>(_ => throw new InvalidOperationException("連不上"));
        using var provider = services.BuildServiceProvider();

        var result = await DatabaseWarmup.RunAsync(provider.GetRequiredService<IServiceScopeFactory>(), CancellationToken.None);

        Assert.False(result.Skipped);
        Assert.Equal("model", result.FailedStep);
        Assert.IsType<InvalidOperationException>(result.Failure);
    }

    /// <summary>
    /// 背景服務本身：啟動不會被暖機卡住，暖機失敗也不會讓服務以例外收場。
    /// </summary>
    [Fact]
    public async Task TheHostedServiceNeverFaults()
    {
        var services = new ServiceCollection();
        services.AddScoped<AppDbContext>(_ => throw new InvalidOperationException("boom"));
        using var provider = services.BuildServiceProvider();
        var service = new DatabaseWarmupService(
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseWarmupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;

        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
    }

    private static ServiceProvider Build(string databaseName, bool withDatabase)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWebHostEnvironment>(new TestEnvironment());
        services.AddSingleton<JsonStorageService>();
        services.AddScoped<TodayAnalyzerService>();
        services.AddScoped<ModerationService>();
        services.AddScoped<RantService>();
        if (withDatabase)
        {
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        }

        var provider = services.BuildServiceProvider();
        if (withDatabase)
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new UserRecord { Id = "user_a", Nickname = "a", Status = "ACTIVE" });
            db.RantPosts.Add(new RantPostRecord
            {
                Id = "rant_1", UserId = "user_a", Nickname = "匿名", Content = "測試用", Mode = "JUST_SAYING",
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.SaveChanges();
        }

        return provider;
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "backend.Tests";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } =
            Path.Combine(Path.GetTempPath(), "tongpin-tests", Guid.NewGuid().ToString("N"));
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
