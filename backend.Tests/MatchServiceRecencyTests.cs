using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 牌堆先排最近有來的人。
///
/// 為什麼要有這組測試：
/// 以前牌堆只看分數，而分數裡沒有任何一項跟「這個人還在不在」有關。
/// 三個月沒打開 App 的人只要興趣對得上，就排在昨天還在線上的人前面——
/// 右滑他只會石沉大海，使用者得到的結論是這個 App 沒有人。
///
/// 規則是分層：一週內出現過的排最前面，再來是一個月內的，最後才是更久
/// 或沒有紀錄的人；同一層裡才比分數。久沒出現的人不濾掉，留在後面補位。
///
/// 這裡斷言的是順序。GetTodayMatches 回傳的清單就是發牌的順序。
/// </summary>
public sealed class MatchServiceRecencyTests
{
    private const string Me = "user_me";

    private static readonly string[] MyInterests = ["MUSIC", "FOOD", "TRAVEL"];

    /// <summary>
    /// 最核心的一條：昨天還在的人，排在契合度更高但三個月沒來的人前面。
    /// </summary>
    [Fact]
    public void SomeoneSeenThisWeekComesBeforeABetterMatchWhoLeftMonthsAgo()
    {
        var deck = Deck(nameof(SomeoneSeenThisWeekComesBeforeABetterMatchWhoLeftMonthsAgo),
            Person("gone", seenDaysAgo: 90, interests: MyInterests),
            Person("here", seenDaysAgo: 1));

        Assert.Equal(["here", "gone"], deck);
    }

    /// <summary>
    /// 久沒出現的人不是被濾掉，是排到後面。候選池還小的時候，濾掉等於沒有牌可發。
    /// </summary>
    [Fact]
    public void PeopleWhoLeftStillFillTheDeck()
    {
        var people = Enumerable.Range(0, 12).Select(i => Person($"gone_{i}", seenDaysAgo: 200, interests: MyInterests))
            .Concat(Enumerable.Range(0, 3).Select(i => Person($"here_{i}", seenDaysAgo: 2)))
            .ToArray();

        var deck = Deck(nameof(PeopleWhoLeftStillFillTheDeck), people);

        Assert.Equal(10, deck.Count);
        Assert.All(deck.Take(3), id => Assert.StartsWith("here_", id));
        Assert.All(deck.Skip(3), id => Assert.StartsWith("gone_", id));
    }

    /// <summary>
    /// 兩條線各驗一次：6 天前算一週內、8 天前不算；29 天前算一個月內、31 天前不算。
    /// 排在後面的那個人都刻意給比較高的分數，順序對了才代表是層級在作用。
    /// </summary>
    [Theory]
    [InlineData(6, 8)]
    [InlineData(29, 31)]
    public void TheWeekAndMonthLinesBothCount(int insideDaysAgo, int outsideDaysAgo)
    {
        var deck = Deck($"{nameof(TheWeekAndMonthLinesBothCount)}_{insideDaysAgo}",
            Person("outside", seenDaysAgo: outsideDaysAgo, interests: MyInterests),
            Person("inside", seenDaysAgo: insideDaysAgo));

        Assert.Equal(["inside", "outside"], deck);
    }

    /// <summary>
    /// 一個月內來過的人，排在從來沒有紀錄的人前面。
    /// </summary>
    [Fact]
    public void SeenThisMonthComesBeforeNeverSeen()
    {
        var deck = Deck(nameof(SeenThisMonthComesBeforeNeverSeen),
            Person("never", seenDaysAgo: null, interests: MyInterests),
            Person("month", seenDaysAgo: 20));

        Assert.Equal(["month", "never"], deck);
    }

    /// <summary>
    /// 沒有活躍紀錄、但前兩天寫過今日的人，算最近有來。
    ///
    /// 開始記錄活躍時間之前的帳號，last_active_at 全部是空的；少了這一條，
    /// 上線當天所有人都會落在最後一層，真的有在用的人反而沒有被排到前面。
    /// </summary>
    [Fact]
    public void WritingTodayCountsAsBeingHereEvenWithoutActivityRecord()
    {
        var deck = Deck(nameof(WritingTodayCountsAsBeingHereEvenWithoutActivityRecord),
            Person("idle", seenDaysAgo: 20, interests: MyInterests),
            Person("writer", seenDaysAgo: null, wroteDaysAgo: 2));

        Assert.Equal(["writer", "idle"], deck);
    }

    /// <summary>
    /// 很久以前寫的今日不算。兩個訊號取比較新的那個，而不是「有寫過就算」。
    /// </summary>
    [Fact]
    public void AnOldEntryDoesNotMakeSomeoneRecent()
    {
        var deck = Deck(nameof(AnOldEntryDoesNotMakeSomeoneRecent),
            Person("wrote_long_ago", seenDaysAgo: null, wroteDaysAgo: 120, interests: MyInterests),
            Person("here", seenDaysAgo: 3));

        Assert.Equal(["here", "wrote_long_ago"], deck);
    }

    /// <summary>
    /// 同一層裡照分數排，跟以前一樣。
    /// </summary>
    [Fact]
    public void SameTierStillOrdersByScore()
    {
        var deck = Deck(nameof(SameTierStillOrdersByScore),
            Person("far", seenDaysAgo: 1),
            Person("close", seenDaysAgo: 5, interests: MyInterests),
            Person("middle", seenDaysAgo: 2, interests: ["MUSIC"]));

        Assert.Equal(["close", "middle", "far"], deck);
    }

    /// <summary>
    /// 誰都沒有紀錄時，順序就是以前的照分數排。
    ///
    /// 這是上線當下的真實狀況：欄位才剛開始有人寫，絕大多數帳號都是空的。
    /// 這一條綠著，代表新規則在沒有資料可用的時候不會把牌堆弄亂。
    /// </summary>
    [Fact]
    public void WhenNobodyHasARecordTheOrderIsTheOldScoreOrder()
    {
        var deck = Deck(nameof(WhenNobodyHasARecordTheOrderIsTheOldScoreOrder),
            Person("one_tag", seenDaysAgo: null, interests: ["FOOD"]),
            Person("three_tags", seenDaysAgo: null, interests: MyInterests),
            Person("no_tags", seenDaysAgo: null),
            Person("two_tags", seenDaysAgo: null, interests: ["FOOD", "TRAVEL"]));

        Assert.Equal(["three_tags", "two_tags", "one_tag", "no_tags"], deck);
    }

    /// <summary>
    /// 情緒吃力時的保留席（見 MatchServiceMoodBalanceTests）最後也照同一個順序排回去。
    ///
    /// 那條路自己重排過一次，原本是只照分數。沒跟著改的話，低落的使用者拿到的牌堆
    /// 會是另一種順序：久沒出現、但同樣低落所以分數很高的人又回到最前面。
    /// </summary>
    [Fact]
    public void LowMoodDeckKeepsTheSameOrder()
    {
        var people = Enumerable.Range(0, 11)
            .Select(i => Person($"gone_low_{i}", seenDaysAgo: null, wroteDaysAgo: 60, entry: Heavy))
            .Concat(Enumerable.Range(0, 3)
                .Select(i => Person($"here_steady_{i}", seenDaysAgo: null, wroteDaysAgo: 0, entry: Steady)))
            .ToArray();

        var deck = Deck(nameof(LowMoodDeckKeepsTheSameOrder), Heavy, people);

        Assert.Equal(10, deck.Count);
        Assert.All(deck.Take(3), id => Assert.StartsWith("here_steady_", id));
        Assert.All(deck.Skip(3), id => Assert.StartsWith("gone_low_", id));
    }

    // ── 腳手架 ──

    private sealed record Mood(EventType Event, EmotionTag[] Emotions, ResponseMode Response);

    /// <summary>今天很吃力，而且自己也在要安慰。</summary>
    private static readonly Mood Heavy = new(
        EventType.WORK_STRESS, [EmotionTag.TIRED, EmotionTag.WRONGED], ResponseMode.COMFORT_ME);

    /// <summary>今天平穩、沒有在要什麼。</summary>
    private static readonly Mood Steady = new(
        EventType.SMALL_HAPPINESS, [EmotionTag.CALM], ResponseMode.DISTRACT_ME);

    /// <summary>跟誰都不重疊：事件認不出來、沒有情緒標籤。分數只會來自興趣。</summary>
    private static readonly Mood Blank = new(EventType.RANDOM, [], ResponseMode.DISTRACT_ME);

    private sealed record Someone(
        string Id, int? SeenDaysAgo, int? WroteDaysAgo, string[] Interests, Mood Entry);

    private static Someone Person(
        string id, int? seenDaysAgo, int? wroteDaysAgo = null, string[]? interests = null, Mood? entry = null)
        => new(id, seenDaysAgo, wroteDaysAgo, interests ?? [], entry ?? Blank);

    private static List<string> Deck(string databaseName, params Someone[] people)
        => Deck(databaseName, Blank, people);

    private static List<string> Deck(string databaseName, Mood mine, params Someone[] people)
    {
        var now = DateTimeOffset.UtcNow;
        var db = TestWorld.Db(databaseName);

        db.Users.Add(new UserRecord { Id = Me, Nickname = Me, Status = AccountStatus.ACTIVE.ToString() });
        db.TodayEntries.Add(EntryOf(Me, mine, MyInterests, now));

        foreach (var person in people)
        {
            db.Users.Add(new UserRecord
            {
                Id = person.Id,
                Nickname = person.Id,
                Status = AccountStatus.ACTIVE.ToString(),
                InterestTags = person.Interests,
                LastActiveAt = person.SeenDaysAgo is { } seen ? now.AddDays(-seen) : null,
            });

            if (person.WroteDaysAgo is { } wrote)
            {
                // 有寫今日的人，興趣要寫在今日上：有今日時算分讀的是今日的標籤，不是個人資料的。
                db.TodayEntries.Add(EntryOf(person.Id, person.Entry, person.Interests, now.AddDays(-wrote)));
            }
        }

        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        var service = new MatchService(TestWorld.Storage(), services.BuildServiceProvider());

        return service.GetTodayMatches(Me).Select(x => x.MatchedUserId).ToList();
    }

    private static TodayEntryRecord EntryOf(string userId, Mood mood, string[] interests, DateTimeOffset at)
        => new()
        {
            Id = $"entry_{userId}",
            UserId = userId,
            Content = "測試用",
            EventType = mood.Event.ToString(),
            EmotionTags = mood.Emotions.Select(x => x.ToString()).ToArray(),
            ValueTags = [],
            InterestTags = interests,
            ResponseMode = mood.Response.ToString(),
            Visibility = Visibility.MATCH_ONLY.ToString(),
            CreatedAt = at,
        };
}
