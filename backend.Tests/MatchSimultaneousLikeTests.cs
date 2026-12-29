using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 兩個人同一瞬間互按同頻。
///
/// 「互相同頻」的判斷是：我按下去的時候，對方那一列已經按了。兩邊同時按，
/// 去看對方那一列的時候都還沒存進去，各自存完就都以為只有自己按了——沒有配對
/// 成功、沒有聊天室，而右滑是永久表態，兩個人從此不會再出現在彼此的牌堆。
///
/// 這組測試釘的是結果：不管誰先誰後、差多少，互相按了就一定配得到，而且只開一間房。
/// </summary>
public sealed class MatchSimultaneousLikeTests
{
    private const int Pairs = 40;

    [Fact]
    public void TwoPeopleLikingEachOtherAtTheSameMomentStillMatch()
    {
        var database = nameof(TwoPeopleLikingEachOtherAtTheSameMomentStillMatch);
        using (var seed = TestWorld.Db(database))
        {
            for (var i = 0; i < Pairs; i++)
            {
                seed.Users.AddRange(TestWorld.User(Left(i)), TestWorld.User(Right(i)));
                seed.Matches.AddRange(
                    NewMatch(MatchOf(Left(i), Right(i)), Left(i), Right(i)),
                    NewMatch(MatchOf(Right(i), Left(i)), Right(i), Left(i)));
            }
            seed.SaveChanges();
        }

        // 每一次右滑是一個獨立的請求：各自的資料庫連線、各自的服務。
        // 全部先準備好，等同一個訊號再一起按下去。
        var outcomes = new LikeOutcome?[Pairs * 2];
        using var go = new ManualResetEventSlim(false);
        var threads = Enumerable.Range(0, Pairs * 2).Select(n => new Thread(() =>
        {
            var pair = n / 2;
            var (me, other) = n % 2 == 0 ? (Left(pair), Right(pair)) : (Right(pair), Left(pair));
            var service = BuildRequest(database);
            go.Wait();
            outcomes[n] = service.Like(MatchOf(me, other), me);
        })).ToList();
        threads.ForEach(t => t.Start());
        go.Set();
        threads.ForEach(t => t.Join());

        using var db = TestWorld.Db(database);
        for (var i = 0; i < Pairs; i++)
        {
            var mine = outcomes[i * 2]!;
            var theirs = outcomes[i * 2 + 1]!;
            Assert.Equal(LikeStatus.Ok, mine.Status);
            Assert.Equal(LikeStatus.Ok, theirs.Status);

            // 後到的那一邊看得到先到的那一筆：剛好一邊收到「配對成功」，而且帶著聊天室
            var mutual = new[] { mine.Result!, theirs.Result! }.Where(x => x.IsMutual).ToList();
            Assert.Single(mutual);
            Assert.NotNull(mutual[0].ChatRoomId);

            // 兩邊的那一列都標成互相，各自的卡片才看得出已經配對
            var rows = db.Matches
                .Where(x => x.Id == MatchOf(Left(i), Right(i)) || x.Id == MatchOf(Right(i), Left(i)))
                .ToList();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.True(row.UserLiked && row.MatchedUserLiked));

            // 只開一間房，兩個人都在裡面
            var left = Left(i);
            var right = Right(i);
            var roomsOfLeft = db.ChatRoomUsers.Where(x => x.UserId == left).Select(x => x.ChatRoomId).ToList();
            var roomsOfRight = db.ChatRoomUsers.Where(x => x.UserId == right).Select(x => x.ChatRoomId).ToList();
            Assert.Equal([mutual[0].ChatRoomId!], roomsOfLeft);
            Assert.Equal([mutual[0].ChatRoomId!], roomsOfRight);
        }
    }

    /// <summary>平常的情況不能被改到：一先一後，後按的那一邊配對成功。</summary>
    [Fact]
    public void OneAfterTheOtherStillMatchesOnTheSecondLike()
    {
        var database = nameof(OneAfterTheOtherStillMatchesOnTheSecondLike);
        using (var seed = TestWorld.Db(database))
        {
            seed.Users.AddRange(TestWorld.User(Left(0)), TestWorld.User(Right(0)));
            seed.Matches.AddRange(
                NewMatch(MatchOf(Left(0), Right(0)), Left(0), Right(0)),
                NewMatch(MatchOf(Right(0), Left(0)), Right(0), Left(0)));
            seed.SaveChanges();
        }

        var first = BuildRequest(database).Like(MatchOf(Left(0), Right(0)), Left(0));
        var second = BuildRequest(database).Like(MatchOf(Right(0), Left(0)), Right(0));

        Assert.False(first.Result!.IsMutual);
        Assert.Null(first.Result.ChatRoomId);
        Assert.True(second.Result!.IsMutual);
        Assert.NotNull(second.Result.ChatRoomId);
    }

    private static string Left(int pair) => $"user_left_{pair:00}";
    private static string Right(int pair) => $"user_right_{pair:00}";
    private static string MatchOf(string userId, string matchedUserId) => $"match_{userId}_{matchedUserId}";

    private static MatchService BuildRequest(string database)
    {
        var db = TestWorld.Db(database);
        var forChat = new ServiceCollection().AddSingleton(db).BuildServiceProvider();
        var chat = new ChatService(TestWorld.Storage(), new AppSettingsService(forChat), forChat);

        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(chat);
        return new MatchService(TestWorld.Storage(), services.BuildServiceProvider());
    }

    private static MatchRecordEntity NewMatch(string id, string userId, string matchedUserId)
        => new()
        {
            Id = id,
            UserId = userId,
            MatchedUserId = matchedUserId,
            MatchScore = 50,
            // System.IO 也有一個 MatchType，不寫全名會模稜兩可
            MatchType = SameDaySocialApp.Domain.Enums.MatchType.SAME_EVENT.ToString(),
            SharedTags = [],
            Reason = "同樣被工作壓著",
            Icebreaker = "今天也辛苦了",
            UserLiked = false
        };
}
