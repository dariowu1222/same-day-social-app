using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 同一瞬間發出的貼文，往下翻牆的時候一篇都不能少。
///
/// 牆的翻頁位置是「上一頁最後一篇的時間」，下一頁拿比它早的。兩篇的時間一模一樣、
/// 又剛好被頁的邊界切開時，後面那篇就翻不到。所以規則訂在發時間的地方：
/// 不管同時來多少篇，每一篇拿到的時間都不一樣（UniqueInstant）。
/// </summary>
public sealed class RantWallPagingTests
{
    /// <summary>把「現在」釘在同一個點上連要一千次：一千個都不同、一個比一個晚、都是整數微秒。</summary>
    [Fact]
    public void TheSameMomentAskedAThousandTimesGivesAThousandDifferentTimes()
    {
        var now = DateTimeOffset.UtcNow;

        var times = Enumerable.Range(0, 1000).Select(_ => UniqueInstant.Next(now)).ToList();

        Assert.Equal(1000, times.Distinct().Count());
        for (var i = 1; i < times.Count; i++)
        {
            Assert.True(times[i] > times[i - 1], $"第 {i} 個沒有比前一個晚");
        }
        // 資料庫只存到微秒；發出去的時間不能帶更細的部分，否則存進去會撞在一起
        Assert.All(times, t => Assert.Equal(0, t.UtcTicks % 10));
    }

    /// <summary>很多執行緒一起要：沒有任何兩個拿到同一個時間。</summary>
    [Fact]
    public void CallersOnManyThreadsNeverGetTheSameTime()
    {
        var times = new ConcurrentBag<DateTimeOffset>();

        Parallel.For(0, 20_000, _ => times.Add(UniqueInstant.Next()));

        Assert.Equal(20_000, times.Distinct().Count());
    }

    /// <summary>
    /// 十個人同時各發五十篇，再照 App 的方式翻到底：一頁二十篇（牆）、一頁五十篇（搜尋頁）、
    /// 一頁一篇（每一篇之間都是頁的邊界，最容易漏）——三種翻法都要拿齊五百篇、沒有重複。
    /// </summary>
    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    [InlineData(1)]
    public void PostsCreatedAtTheSameMomentAllShowUpWhenPagingTheWall(int pageSize)
    {
        var databaseName = $"{nameof(PostsCreatedAtTheSameMomentAllShowUpWhenPagingTheWall)}_{pageSize}";
        var authors = Enumerable.Range(0, 10).Select(i => $"author_{i}").ToList();
        using (var seed = TestWorld.Db(databaseName))
        {
            foreach (var author in authors)
            {
                seed.Users.Add(TestWorld.User(author));
            }
            seed.SaveChanges();
        }

        var created = new ConcurrentBag<string>();
        Parallel.For(0, 500, i =>
        {
            using var db = TestWorld.Db(databaseName);
            var result = Service(db).Create(authors[i % authors.Count], $"第 {i} 篇", RantMode.JUST_SAYING);
            created.Add(result.Post!.Id);
        });

        var seen = new List<string>();
        using (var db = TestWorld.Db(databaseName))
        {
            var wall = Service(db);
            DateTimeOffset? cursor = null;
            while (true)
            {
                var page = wall.GetPublicPosts(cursor, pageSize);
                seen.AddRange(page.Select(post => post.Id));
                if (page.Count < pageSize)
                {
                    break;
                }
                cursor = page[^1].CreatedAt;
            }
        }

        Assert.Equal(500, seen.Distinct().Count());
        Assert.Equal(500, seen.Count);
        Assert.Empty(created.Except(seen));
    }

    private static RantService Service(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);

        return new RantService(
            TestWorld.Storage(),
            new TodayAnalyzerService(),
            new ModerationService(),
            services.BuildServiceProvider());
    }
}
