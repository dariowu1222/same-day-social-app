using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;
// System.IO 也有一個 MatchType（隱含 using 帶進來的），這裡要的是配對類型。
using MatchType = SameDaySocialApp.Domain.Enums.MatchType;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 配對卡理由裡「你們今天都提到「加班」」那一句。
///
/// 這句話會出現在陌生人的卡片上，所以這組測試守的不是「找得到詞」，
/// 而是「絕對不會寫出假的或刺人的共同點」：
/// 詞要兩邊都逐字出現、敏感的內容整對不引用、卡片上那段話一定看得到被引用的詞。
/// </summary>
public sealed class SharedWordLexiconTests
{
    private const string Overtime = "加班到九點，走出公司才發現外面在下雨。沒帶傘，但淋著走回家意外地很平靜。";

    // ── 找詞 ──

    [Fact]
    public void AWordCountsOnlyWhenBothEntriesContainIt()
    {
        Assert.Equal(["加班"], SharedWordLexicon.Find(Overtime, "今天又加班，被會議追著跑，晚上想去河堤吹風。"));
        Assert.Empty(SharedWordLexicon.Find(Overtime, "搬家第三天，紙箱還沒拆完，先煮了一碗泡麵。"));
    }

    /// <summary>逐字比對，不做同義詞。「淋著走回家」沒有寫出「淋雨」兩個字，就不算提到淋雨。</summary>
    [Fact]
    public void SynonymsAreNotMatched()
    {
        Assert.Empty(SharedWordLexicon.Find("淋著走回家", "今天淋雨了"));
        Assert.Empty(SharedWordLexicon.Find("留下來趕進度到十點", "今天又加班"));
    }

    /// <summary>
    /// 否定句一樣算——理由寫的是「提到」，不是「都在加班」，所以句子仍然為真。
    /// 這條是刻意的：要分辨否定就得理解語意，那正是這裡不想讓程式去猜的事。
    /// </summary>
    [Fact]
    public void ANegatedMentionStillCountsBecauseTheSentenceSaysMentioned()
    {
        Assert.Equal(["加班"], SharedWordLexicon.Find("今天終於不用加班", "加班到十點"));
        Assert.Equal("你們今天都提到「加班」", SharedWordLexicon.Reason(["加班"]));
    }

    [Fact]
    public void AtMostTwoWordsInTheOrderTheViewerWroteThem()
    {
        var mine = "下雨天還是去跑步，回家路上買了咖啡和宵夜";
        var theirs = "宵夜吃太飽，明天再去跑步。今天下雨所以只喝了咖啡";

        var words = SharedWordLexicon.Find(mine, theirs);

        Assert.Equal(SharedWordLexicon.MaxWords, words.Count);
        Assert.True(mine.IndexOf(words[0], StringComparison.Ordinal) < mine.IndexOf(words[1], StringComparison.Ordinal));
    }

    /// <summary>超過兩個時留比較長的詞：「便利商店」比「上班」具體。</summary>
    [Fact]
    public void LongerWordsWinWhenThereAreTooMany()
    {
        var words = SharedWordLexicon.Find(
            "上班前先去便利商店，下班又去了一次圖書館",
            "下班去圖書館，回家前繞去便利商店，明天還要上班");

        Assert.Equal(["便利商店", "圖書館"], words);
    }

    /// <summary>兩邊都寫「咖啡廳」時只留「咖啡廳」，不會寫成「咖啡廳和咖啡」。</summary>
    [Fact]
    public void AWordInsideALongerSharedWordIsDropped()
    {
        Assert.Equal(["咖啡廳"], SharedWordLexicon.Find("在咖啡廳坐了一下午", "巷口新開的咖啡廳不錯"));
        // 只有一邊寫到咖啡廳的話，「咖啡」兩個字還是兩邊都有。
        Assert.Equal(["咖啡"], SharedWordLexicon.Find("在咖啡廳坐了一下午", "早上喝了咖啡"));
    }

    [Theory]
    [InlineData("主管今天很機車", "騎機車去上課")]          // 不是在講機車
    [InlineData("去動物園看熊貓", "路上遇到一隻貓")]        // 不是在講貓
    [InlineData("跟男朋友吃飯", "跟朋友吃飯")]              // 伴侶不當話題
    [InlineData("我媽從小說到大", "最近在看小說")]          // 「從小說到大」不是小說
    public void AWordInsideAnUnrelatedPhraseDoesNotCount(string mine, string theirs)
    {
        Assert.Empty(SharedWordLexicon.Find(mine, theirs));
        Assert.Empty(SharedWordLexicon.Find(theirs, mine));
    }

    /// <summary>同一則裡先出現不算數的寫法、後面又真的寫到，還是要找得到。</summary>
    [Fact]
    public void ALaterGenuineMentionIsStillFound()
    {
        Assert.Equal(["貓"], SharedWordLexicon.Find("看完熊貓，回家路上遇到一隻貓", "今天摸到鄰居的貓"));
    }

    // ── 不引用的情況 ──

    /// <summary>
    /// 任何一邊的內容提到生病、分手、過世這類事，整對都不引用。
    /// 「媽媽住院了」和「媽媽煮了晚餐」字面上都提到媽媽，但把它標成共同點很刺。
    /// </summary>
    [Theory]
    [InlineData("媽媽住院了，下班趕去醫院", "下班後媽媽煮了晚餐")]
    [InlineData("加班到很晚", "跟他分手之後每天加班")]
    [InlineData("阿嬤上週過世了，今天整理她的房間", "今天去看阿嬤")]
    public void NothingIsQuotedWhenEitherEntryIsAboutSomethingPainful(string mine, string theirs)
    {
        Assert.Empty(SharedWordLexicon.Find(mine, theirs));
        Assert.Empty(SharedWordLexicon.Find(theirs, mine));
    }

    [Theory]
    [InlineData(null, "加班")]
    [InlineData("加班", null)]
    [InlineData("", "加班")]
    [InlineData("   ", "加班")]
    public void NoEntryMeansNoSharedWords(string? mine, string? theirs)
    {
        Assert.Empty(SharedWordLexicon.Find(mine, theirs));
    }

    // ── 卡片上的三段文字 ──

    [Fact]
    public void TheReasonNamesTheWordsInBrackets()
    {
        Assert.Equal("你們今天都提到「加班」", SharedWordLexicon.Reason(["加班"]));
        Assert.Equal("你們今天都提到「加班」和「下雨」", SharedWordLexicon.Reason(["加班", "下雨"]));
    }

    /// <summary>
    /// 前端靠「」認出要標記的詞，所以照類型選的那些固定句一句都不能出現「」。
    /// 哪天有人在固定句裡加了引號，卡片上就會多出一個莫名其妙的標記。
    /// </summary>
    [Fact]
    public void NoFixedSentenceContainsBrackets()
    {
        foreach (var type in Enum.GetValues<MatchType>())
        {
            foreach (var eventType in Enum.GetValues<EventType>())
            {
                var entry = new TodayEntry { EventType = eventType };
                Assert.DoesNotContain("「", MatchService.BuildReason(entry, type));
                Assert.DoesNotContain("「", MatchService.BuildIcebreaker(entry, type));
            }
        }
    }

    [Fact]
    public void SharedWordsTakeOverTheReasonWhateverTheMatchType()
    {
        var entry = new TodayEntry { EventType = EventType.WORK_STRESS };

        foreach (var type in Enum.GetValues<MatchType>())
        {
            Assert.Equal("你們今天都提到「加班」", MatchService.BuildReason(entry, type, ["加班"]));
        }

        // 沒有共同的詞就是原本那一句，一個字都不變。
        Assert.Equal(MatchService.BuildReason(entry, MatchType.SAME_EVENT),
            MatchService.BuildReason(entry, MatchType.SAME_EVENT, []));
    }

    [Fact]
    public void TheIcebreakerAsksAboutTheSharedWordWhenThereIsAQuestionForIt()
    {
        var entry = new TodayEntry { EventType = EventType.WORK_STRESS };

        Assert.Equal("你今天加班到幾點？", MatchService.BuildIcebreaker(entry, MatchType.SAME_EVENT, ["加班"]));

        // 第一個詞沒配問題就用下一個；都沒有就用原本照類型選的那一句。
        Assert.Equal("你今天加班到幾點？", MatchService.BuildIcebreaker(entry, MatchType.SAME_EVENT, ["會議", "加班"]));
        Assert.Equal(MatchService.BuildIcebreaker(entry, MatchType.SAME_EVENT),
            MatchService.BuildIcebreaker(entry, MatchType.SAME_EVENT, ["會議"]));
    }

    /// <summary>
    /// 理由寫了「都提到加班」，卡片上那段話就一定要看得到「加班」。
    /// 原本只取開頭 42 個字，詞在後面的話標記沒有東西可標，看起來像理由是編的。
    /// </summary>
    [Fact]
    public void TheSummaryAlwaysShowsTheQuotedWord()
    {
        var late = "早上被鬧鈴吵醒三次，中午隨便吃了一個御飯糰配無糖綠茶，下午連續處理了四件急事，結果晚上還是加班到十點才離開公司。";
        Assert.True(late.IndexOf("加班", StringComparison.Ordinal) > 42);

        var summary = SharedWordLexicon.Summarize(late, ["加班"]);

        Assert.Contains("加班", summary);
        Assert.StartsWith("…結果晚上還是加班", summary);
    }

    [Fact]
    public void TheSummaryIsUnchangedWhenTheWordIsNearTheStartOrThereIsNone()
    {
        var text = new string('字', 60);
        Assert.Equal(text[..42] + "...", SharedWordLexicon.Summarize(text, []));
        Assert.Equal(text[..42] + "...", SharedWordLexicon.Summarize(text, null));
        Assert.Equal("短短一句", SharedWordLexicon.Summarize("短短一句", ["加班"]));

        var early = "今天又加班，" + new string('字', 60);
        Assert.Equal(early[..42] + "...", SharedWordLexicon.Summarize(early, ["加班"]));
    }

    // ── 詞表本身 ──

    [Fact]
    public void TheLexiconHasNoDuplicatesAndNoPainfulWords()
    {
        var words = SharedWordLexicon.Lexicon.Select(x => x.Word).ToList();

        Assert.Equal(words.Count, words.Distinct().Count());

        foreach (var word in words)
        {
            // 單一個字太容易誤中（「雨」會中「雨衣」「雷雨」），只放行有列出排除寫法的。
            Assert.True(word.Length >= 2 || SharedWordLexicon.Lexicon.Single(x => x.Word == word).NotIn is { Length: > 0 },
                $"「{word}」只有一個字，卻沒有列出不算數的寫法");
            Assert.DoesNotContain(SharedWordLexicon.SensitiveMarkers, marker => word.Contains(marker) || marker.Contains(word));
        }
    }

    /// <summary>排除的寫法一定要包含那個詞本身，不然永遠對不上，等於沒寫。</summary>
    [Fact]
    public void EveryExclusionContainsItsWord()
    {
        foreach (var entry in SharedWordLexicon.Lexicon)
        {
            foreach (var context in entry.NotIn ?? [])
            {
                Assert.Contains(entry.Word, context);
                Assert.NotEqual(entry.Word, context);
            }
        }
    }

    /// <summary>破冰問題是會給使用者看的文案：要是問句、不放句號、不能太長，也不能自己帶「」。</summary>
    [Fact]
    public void EveryQuestionReadsLikeAQuestion()
    {
        foreach (var entry in SharedWordLexicon.Lexicon.Where(x => x.Question != null))
        {
            Assert.EndsWith("？", entry.Question);
            Assert.DoesNotContain("。", entry.Question);
            Assert.DoesNotContain("「", entry.Question);
            Assert.InRange(entry.Question!.Length, 6, 28);
        }
    }

    // ── 從配對服務走一遍 ──

    /// <summary>
    /// 整條線接起來：兩個人的今日有共同的詞，卡片的理由、破冰問題、那段話、sharedWords 四個欄位都對得上；
    /// 沒有共同詞的人照舊。只測前面的方法的話，中間少接一段也不會被發現。
    /// </summary>
    [Fact]
    public void TheDeckCarriesSharedWordsEndToEnd()
    {
        var service = Build(nameof(TheDeckCarriesSharedWordsEndToEnd),
            me: Entry("user_me", Overtime),
            others:
            [
                Entry("shares", "今天又加班，被會議追著跑，晚上想去河堤吹風。"),
                Entry("differs", "搬家第三天，紙箱還沒拆完，先煮了一碗泡麵。"),
            ]);

        var deck = service.GetTodayMatches("user_me");

        var shares = deck.Single(x => x.MatchedUserId == "shares");
        Assert.Equal(["加班"], shares.SharedWords);
        Assert.Equal("你們今天都提到「加班」", shares.Reason);
        Assert.Equal("你今天加班到幾點？", shares.Icebreaker);
        Assert.Contains("加班", shares.TodaySummary);

        var differs = deck.Single(x => x.MatchedUserId == "differs");
        Assert.Empty(differs.SharedWords!);
        Assert.DoesNotContain("「", differs.Reason);
    }

    /// <summary>自己今天還沒寫的時候沒有東西可比，每張卡都是原本的句子。</summary>
    [Fact]
    public void NoSharedWordsWhenTheViewerHasNotWrittenToday()
    {
        var service = Build(nameof(NoSharedWordsWhenTheViewerHasNotWrittenToday),
            me: null,
            others: [Entry("someone", "今天又加班")]);

        var deck = service.GetTodayMatches("user_me");

        Assert.All(deck, card => Assert.Empty(card.SharedWords!));
    }

    private static TodayEntryRecord Entry(string userId, string content)
        => new()
        {
            Id = $"entry_{userId}",
            UserId = userId,
            Content = content,
            EventType = EventType.WORK_STRESS.ToString(),
            EmotionTags = [EmotionTag.TIRED.ToString()],
            ValueTags = [],
            InterestTags = [],
            ResponseMode = ResponseMode.JUST_LISTEN.ToString(),
            Visibility = Visibility.MATCH_ONLY.ToString(),
            CreatedAt = DateTimeOffset.UtcNow
        };

    private static MatchService Build(string databaseName, TodayEntryRecord? me, List<TodayEntryRecord> others)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName).Options);

        db.Users.Add(NewUser("user_me"));
        db.Users.AddRange(others.Select(x => NewUser(x.UserId)));
        if (me != null) db.TodayEntries.Add(me);
        db.TodayEntries.AddRange(others);
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        return new MatchService(new JsonStorageService(new TestEnvironment()), services.BuildServiceProvider());
    }

    private static UserRecord NewUser(string id)
        => new() { Id = id, Nickname = id, Status = AccountStatus.ACTIVE.ToString() };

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
