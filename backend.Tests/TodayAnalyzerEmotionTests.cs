using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 關鍵字分析器的情緒標籤。
///
/// 這是線上實際在用的那條路（AI 分析沒設金鑰時就只有它），配對拿這些標籤算共鳴、
/// 也拿它判斷一個人今天是不是心情低落。以前是「字有出現就算」，有兩種錯會把意思整個反過來：
/// 否定句照樣算（「今天不累」是累），以及單一個「氣」字就算生氣（「今天天氣很好」是生氣）。
/// </summary>
public sealed class TodayAnalyzerEmotionTests
{
    private readonly TodayAnalyzerService analyzer = new();

    private List<EmotionTag> Tags(string text)
        => analyzer.Analyze(text, ResponseMode.JUST_LISTEN).EmotionTags;

    private EventType EventOf(string text)
        => analyzer.Analyze(text, ResponseMode.JUST_LISTEN).EventType;

    // ── 否定句 ──

    [Theory]
    [InlineData("今天不累", EmotionTag.TIRED)]
    [InlineData("其實沒有很累", EmotionTag.TIRED)]
    [InlineData("今天不用加班", EmotionTag.TIRED)]
    [InlineData("沒有生氣，只是有點意外", EmotionTag.ANGRY)]
    [InlineData("我沒在氣他", EmotionTag.ANGRY)]
    [InlineData("已經不難過了", EmotionTag.SAD)]
    [InlineData("這次沒哭", EmotionTag.SAD)]
    [InlineData("一點都不緊張", EmotionTag.ANXIOUS)]
    [InlineData("醫生叫我不用擔心", EmotionTag.ANXIOUS)]
    [InlineData("不太開心", EmotionTag.HAPPY)]
    [InlineData("對明天沒什麼期待", EmotionTag.EXCITED)]
    [InlineData("後來發現沒有誤會", EmotionTag.WRONGED)]
    [InlineData("今天並不孤單", EmotionTag.LONELY)]
    public void SayingYouDoNotFeelItIsNotFeelingIt(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    [Theory]
    [InlineData("今天特別累", EmotionTag.TIRED)]            // 「別」不是否定
    [InlineData("不只累，還很想睡", EmotionTag.TIRED)]        // 中間隔了字就不猜
    [InlineData("不得不加班", EmotionTag.TIRED)]             // 否定的否定
    [InlineData("這種事很難不生氣", EmotionTag.ANGRY)]
    [InlineData("也沒有不開心啦", EmotionTag.HAPPY)]
    [InlineData("說不累是騙人的，累死了", EmotionTag.TIRED)]   // 只要有一次是真的就算
    [InlineData("忍不住哭了", EmotionTag.SAD)]
    public void ThingsThatOnlyLookLikeDenialStillCount(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Theory]
    [InlineData("今天很不開心")]
    [InlineData("最近不太快樂")]
    [InlineData("他好像不高興")]
    [InlineData("沒有很開心")]
    public void DenyingHappinessMeansLowMoodNotCalm(string text)
    {
        var tags = Tags(text);

        Assert.Contains(EmotionTag.SAD, tags);
        Assert.DoesNotContain(EmotionTag.HAPPY, tags);
        Assert.DoesNotContain(EmotionTag.CALM, tags);
    }

    [Fact]
    public void NotUnhappyIsNotSad()
    {
        var tags = Tags("也沒有不開心啦");

        Assert.DoesNotContain(EmotionTag.SAD, tags);
    }

    /// <summary>工作上「受挫的訊號」也一樣要真的有說。</summary>
    [Theory]
    [InlineData("今天上班不累，還蠻順的")]
    [InlineData("今天不用加班，準時下班")]
    [InlineData("工作上累積了不少經驗")]
    public void WorkWithoutARealStressSignalIsJustWork(string text)
    {
        Assert.Equal(EventType.WORK, EventOf(text));
    }

    [Theory]
    [InlineData("主管臨時交代，不得不加班")]
    [InlineData("上班累死")]
    public void RealStressSignalsStillMakeItWorkStress(string text)
    {
        Assert.Equal(EventType.WORK_STRESS, EventOf(text));
    }

    // ── 「氣」 ──

    [Theory]
    [InlineData("今天天氣很好，出門散步")]
    [InlineData("山上空氣很好")]
    [InlineData("今天運氣不錯")]
    [InlineData("店員很客氣")]
    [InlineData("聚餐的氣氛很好")]
    [InlineData("終於鼓起勇氣去報名")]
    [InlineData("搬完家沒力氣了")]
    [InlineData("鬆了一口氣")]
    [InlineData("新同事很帥氣")]
    [InlineData("那間餐廳很氣派")]
    [InlineData("她今天好氣色")]
    [InlineData("他真的好氣質")]
    [InlineData("考完有點氣餒")]
    [InlineData("生氣勃勃的早晨")]
    [InlineData("今天氣溫很低")]
    [InlineData("辦公室冷氣太強")]
    public void WordsThatMerelyContainTheCharacterAreNotAnger(string text)
    {
        Assert.DoesNotContain(EmotionTag.ANGRY, Tags(text));
    }

    [Theory]
    [InlineData("氣死我了")]
    [InlineData("真的很氣")]
    [InlineData("好氣喔")]
    [InlineData("越想越氣")]
    [InlineData("被主管氣到說不出話")]
    [InlineData("我還在氣他")]
    [InlineData("今天氣炸")]
    [InlineData("今天氣死了")]            // 裡面有「天氣」兩個字，但講的是氣死
    [InlineData("整個人火大")]
    [InlineData("超不爽")]
    [InlineData("一個人生悶氣")]
    [InlineData("我很生氣")]
    [InlineData("覺得很憤怒")]
    public void RealWaysOfSayingAngryAreStillAnger(string text)
    {
        Assert.Contains(EmotionTag.ANGRY, Tags(text));
    }

    /// <summary>
    /// 這一條是整件事的重點：心情好的人不能因為提到天氣，就被當成心情低落的人去配對。
    /// </summary>
    [Fact]
    public void ANiceWeatherPostIsNotTreatedAsAHeavyDay()
    {
        var analysis = analyzer.Analyze("今天天氣很好，散步的時候很開心", ResponseMode.JUST_LISTEN);

        Assert.Equal([EmotionTag.HAPPY], analysis.EmotionTags);
        Assert.Equal(EventType.SMALL_HAPPINESS, analysis.EventType);
    }

    // ── 其他只是剛好同字的詞 ──

    [Theory]
    [InlineData("這幾年累積了很多經驗", EmotionTag.TIRED)]
    [InlineData("日積月累下來的成果", EmotionTag.TIRED)]
    [InlineData("不想連累家人", EmotionTag.TIRED)]
    [InlineData("看到成績心花怒放", EmotionTag.ANGRY)]
    public void UnrelatedWordsSharingACharacterDoNotCount(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    // ── 原本就會的不能壞掉 ──

    [Theory]
    [InlineData("今天好累", EmotionTag.TIRED)]
    [InlineData("最近很疲倦", EmotionTag.TIRED)]
    [InlineData("加班到十點", EmotionTag.TIRED)]
    [InlineData("有點難過", EmotionTag.SAD)]
    [InlineData("一個人吃晚餐，覺得孤單", EmotionTag.LONELY)]
    [InlineData("明天要面試，好緊張", EmotionTag.ANXIOUS)]
    [InlineData("今天很開心", EmotionTag.HAPPY)]
    [InlineData("很期待週末", EmotionTag.EXCITED)]
    [InlineData("覺得很委屈", EmotionTag.WRONGED)]
    [InlineData("這真的不公平", EmotionTag.WRONGED)]
    [InlineData("心裡很不安", EmotionTag.ANXIOUS)]
    [InlineData("今天還好，慢慢來", EmotionTag.CALM)]
    public void PlainStatementsKeepTheirTags(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Theory]
    [InlineData("今天很快樂", EmotionTag.HAPPY)]
    [InlineData("收到禮物好高興", EmotionTag.HAPPY)]
    [InlineData("晚上有點寂寞", EmotionTag.LONELY)]
    [InlineData("好像沒有人懂我", EmotionTag.LONELY)]
    [InlineData("今天心情不好", EmotionTag.SAD)]
    [InlineData("被拒絕之後很沮喪", EmotionTag.SAD)]
    public void CommonWordsThatUsedToBeMissedAreNowRecognised(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Theory]
    [InlineData("今天吃了拉麵")]
    [InlineData("今天不累")]
    [InlineData("")]
    public void NothingRecognisedFallsBackToCalm(string text)
    {
        Assert.Equal([EmotionTag.CALM], Tags(text));
    }

    [Fact]
    public void ATagIsNeverListedTwice()
    {
        var tags = Tags("好累好累，加班加到很疲倦，累死");

        Assert.Equal(tags.Distinct().Count(), tags.Count);
    }

    // ── 否定的寫法不只一種 ──

    [Theory]
    [InlineData("其實不是很氣", EmotionTag.ANGRY)]           // 「很氣」前面的否定
    [InlineData("我不是在生氣", EmotionTag.ANGRY)]
    [InlineData("不是累，是煩", EmotionTag.TIRED)]
    [InlineData("也沒有太難過", EmotionTag.SAD)]
    [InlineData("今天身體不舒服", EmotionTag.HAPPY)]         // 以前會被標成開心
    [InlineData("怎麼樣都開心不起來", EmotionTag.HAPPY)]
    public void OtherWaysOfSayingNoAreUnderstoodToo(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    [Fact]
    public void CannotCheerUpCountsAsLowMood()
    {
        Assert.Contains(EmotionTag.SAD, Tags("怎麼樣都開心不起來"));
    }

    /// <summary>
    /// 「不要哭」「不要難過」是在勸，被勸的人正在哭、正在難過。
    /// 把它當成否定，會把最需要被接住的那種貼文標成平靜。
    /// </summary>
    [Theory]
    [InlineData("告訴自己不要哭", EmotionTag.SAD)]
    [InlineData("朋友叫我不要難過", EmotionTag.SAD)]
    [InlineData("一直跟自己說不要緊張", EmotionTag.ANXIOUS)]
    [InlineData("別難過了", EmotionTag.SAD)]
    public void BeingToldNotToFeelItMeansYouDo(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    /// <summary>看起來像「不是」，其實是在說有這回事。</summary>
    [Theory]
    [InlineData("要不是加班，早就到家了", EmotionTag.TIRED)]
    [InlineData("還不是加班害的", EmotionTag.TIRED)]
    [InlineData("我是不是累了", EmotionTag.TIRED)]
    [InlineData("我不是不累", EmotionTag.TIRED)]
    public void PhrasesBuiltOnNotThatStillMeanYes(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Fact]
    public void NotGettingScoldedAtWorkIsNotWorkStress()
    {
        Assert.Equal(EventType.WORK, EventOf("今天上班沒被罵"));
    }

    // ── 「氣」後面接人 ──

    [Theory]
    [InlineData("今天天氣我很喜歡")]
    [InlineData("他的才氣我很佩服")]
    [InlineData("這家店的人氣他也知道")]
    [InlineData("這種運氣她從來沒有")]
    public void ANounEndingInTheCharacterFollowedByAPersonIsNotAnger(string text)
    {
        Assert.DoesNotContain(EmotionTag.ANGRY, Tags(text));
    }

    [Theory]
    [InlineData("我氣他不回訊息")]
    [InlineData("他氣我沒先說")]
    [InlineData("我只氣自己")]
    [InlineData("氣他什麼都不講")]
    public void BeingAngryAtSomeoneIsStillAnger(string text)
    {
        Assert.Contains(EmotionTag.ANGRY, Tags(text));
    }

    // ── 事件類型裡同一類的錯 ──

    /// <summary>
    /// 事件類型相同是配對裡加最多分的一項（+30）。
    /// 「今天很不開心」以前因為裡面有「開心」兩個字被歸成小確幸，然後拿去跟分享小確幸的人配。
    /// </summary>
    [Theory]
    [InlineData("今天很不開心")]
    [InlineData("最近都沒有很開心")]
    public void BeingUnhappyIsNotASmallHappiness(string text)
    {
        Assert.NotEqual(EventType.SMALL_HAPPINESS, EventOf(text));
    }

    [Theory]
    [InlineData("跟男朋友吵架了")]
    [InlineData("女朋友送我一份禮物")]
    [InlineData("好像喜歡上他了")]
    [InlineData("有一個喜歡的人")]
    [InlineData("他說他喜歡我")]
    [InlineData("最近在曖昧")]
    public void RomanticPartnersAndCrushesAreRelationship(string text)
    {
        Assert.Equal(EventType.RELATIONSHIP, EventOf(text));
    }

    /// <summary>「喜歡」是很日常的詞，喜歡一樣東西不是感情事件。</summary>
    [Theory]
    [InlineData("我喜歡今天的晚霞", EventType.RANDOM)]
    [InlineData("好喜歡這首歌", EventType.RANDOM)]
    [InlineData("喜歡喝咖啡的下午", EventType.SMALL_HAPPINESS)]
    public void LikingAThingIsNotARelationshipEvent(string text, EventType expected)
    {
        Assert.Equal(expected, EventOf(text));
    }

    [Theory]
    [InlineData("跟朋友去吃飯")]
    [InlineData("和閨蜜聊了很久")]
    [InlineData("老朋友突然打來")]
    public void FriendsAreStillFriendship(string text)
    {
        Assert.Equal(EventType.FRIENDSHIP, EventOf(text));
    }

    // ── 否定又被推翻、或其實是忍著 ──

    [Theory]
    [InlineData("朋友忘記我們約好的事，說不生氣是騙人的", EmotionTag.ANGRY)]
    [InlineData("說不難過是假的", EmotionTag.SAD)]
    [InlineData("不累才怪", EmotionTag.TIRED)]
    [InlineData("沒辦法不擔心", EmotionTag.ANXIOUS)]
    [InlineData("忍住沒哭", EmotionTag.SAD)]
    [InlineData("一路忍著不哭", EmotionTag.SAD)]
    [InlineData("我是不是太累了", EmotionTag.TIRED)]
    [InlineData("要不是很累，我就去了", EmotionTag.TIRED)]
    public void ADenialThatIsTakenBackOrHeldInStillCounts(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Theory]
    [InlineData("還不是很累", EmotionTag.TIRED)]          // 「還沒有很累」的意思，是真的否定
    [InlineData("壓力不大", EmotionTag.ANXIOUS)]
    public void RealDenialsThatLookLikeTheExceptionsStayDenials(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    // ── 常見但以前認不出來的吃力說法 ──
    //
    // 配對會把「情緒裡沒有吃力的那幾種」當成有餘裕聽別人說話。
    // 這些句子以前全部標成平靜，等於把正在撐的人排去聽別人訴苦。

    [Theory]
    [InlineData("最近壓力有點大，晚上常常突然醒來", EmotionTag.ANXIOUS)]
    [InlineData("被交辦的事情壓得有點喘不過氣", EmotionTag.ANXIOUS)]
    [InlineData("等回音等得很煎熬", EmotionTag.ANXIOUS)]
    [InlineData("最近好煩惱", EmotionTag.ANXIOUS)]
    [InlineData("今天失眠到天亮", EmotionTag.TIRED)]
    [InlineData("最近睡不好，白天很鈍", EmotionTag.TIRED)]
    [InlineData("被誤會了但懶得解釋，有點無力", EmotionTag.TIRED)]
    [InlineData("跟朋友聊完反而更空虛", EmotionTag.LONELY)]
    [InlineData("想找人說說話，但又不知道要說什麼", EmotionTag.LONELY)]
    [InlineData("講了那句話之後很後悔", EmotionTag.SAD)]
    [InlineData("對自己有點失望", EmotionTag.SAD)]
    [InlineData("跟家人講電話又不歡而散", EmotionTag.SAD)]
    [InlineData("考完很氣餒", EmotionTag.SAD)]
    [InlineData("今天真的好煩", EmotionTag.ANGRY)]
    [InlineData("整個人很煩躁", EmotionTag.ANGRY)]
    public void CommonWaysOfSayingItIsHeavyAreRecognised(string text, EmotionTag expected)
    {
        Assert.Contains(expected, Tags(text));
    }

    [Theory]
    [InlineData("完全沒有壓力", EmotionTag.ANXIOUS)]
    [InlineData("我不後悔", EmotionTag.SAD)]
    [InlineData("昨晚沒有失眠", EmotionTag.TIRED)]
    [InlineData("最近好煩惱", EmotionTag.ANGRY)]             // 煩惱是擔心，不是生氣
    [InlineData("考完很氣餒", EmotionTag.ANGRY)]
    [InlineData("興奮到睡不著", EmotionTag.TIRED)]           // 睡不著不一定是累
    public void TheNewWordsFollowTheSameRules(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    [Theory]
    [InlineData("笑到哭出來")]
    [InlineData("今天真的哭笑不得")]
    public void LaughingUntilYouCryIsNotSadness(string text)
    {
        Assert.DoesNotContain(EmotionTag.SAD, Tags(text));
    }

    [Theory]
    [InlineData("好想哭")]
    [InlineData("想好好哭一場")]
    public void WantingToCryIsSadness(string text)
    {
        Assert.Contains(EmotionTag.SAD, Tags(text));
    }

    [Theory]
    [InlineData("工作堆太多，根本做不完")]
    [InlineData("上班被交辦的事壓得喘不過氣")]
    public void MoreWaysWorkCanBeTooMuch(string text)
    {
        Assert.Equal(EventType.WORK_STRESS, EventOf(text));
    }

    [Theory]
    [InlineData("這家店沒有讓我失望", EmotionTag.SAD)]
    [InlineData("他從來不讓人擔心", EmotionTag.ANXIOUS)]
    [InlineData("想想也沒什麼好擔心的", EmotionTag.ANXIOUS)]
    [InlineData("終於不用再加班了", EmotionTag.TIRED)]
    [InlineData("用壓力鍋燉了一鍋牛肉", EmotionTag.ANXIOUS)]
    [InlineData("看影片笑到崩潰", EmotionTag.ANXIOUS)]
    public void DenialsAcrossAFewWordsAndLookAlikeWords(string text, EmotionTag notThis)
    {
        Assert.DoesNotContain(notThis, Tags(text));
    }

    // ── 逐句檢查時抓到的 ──

    /// <summary>
    /// 「氣壞、氣到、氣死」前面如果是另一個以「氣」結尾的名詞，講的是那個東西。
    /// 「冷氣壞了」在台灣的夏天是很常見的一句話。
    /// </summary>
    [Theory]
    [InlineData("冷氣壞了，熱到睡不著")]
    [InlineData("這幾天天氣壞透了")]
    [InlineData("他脾氣壞是出了名的")]
    [InlineData("天氣到了冬天就變冷")]
    [InlineData("他小氣到不行")]
    public void SomethingElseBreakingOrArrivingIsNotAnger(string text)
    {
        Assert.DoesNotContain(EmotionTag.ANGRY, Tags(text));
    }

    [Theory]
    [InlineData("今天氣死了")]
    [InlineData("昨天氣到睡不著")]
    [InlineData("整天氣呼呼的")]
    [InlineData("真的被他氣壞了")]
    public void ADayWordBeforeItDoesNotHideTheAnger(string text)
    {
        Assert.Contains(EmotionTag.ANGRY, Tags(text));
    }

    [Theory]
    [InlineData("一個人在家很自在")]
    [InlineData("一個人旅行，很享受")]
    [InlineData("我喜歡一個人看電影")]
    public void EnjoyingBeingAloneIsNotLoneliness(string text)
    {
        Assert.DoesNotContain(EmotionTag.LONELY, Tags(text));
    }

    [Theory]
    [InlineData("一個人吃晚餐")]
    [InlineData("又是一個人過節")]
    public void BeingAloneWithoutSayingItIsFineStillCounts(string text)
    {
        Assert.Contains(EmotionTag.LONELY, Tags(text));
    }

    [Fact]
    public void LikingBeingAloneIsNotARelationshipEvent()
    {
        Assert.NotEqual(EventType.RELATIONSHIP, EventOf("我喜歡一個人旅行"));
    }

    [Theory]
    [InlineData("最近都睡不著", true)]
    [InlineData("想事情想到睡不著", true)]
    [InlineData("興奮到睡不著", false)]
    [InlineData("太期待了，根本睡不著", false)]
    public void NotSleepingIsTiringUnlessItIsExcitement(string text, bool tired)
    {
        Assert.Equal(tired, Tags(text).Contains(EmotionTag.TIRED));
    }

    [Theory]
    [InlineData("覺得不被尊重")]
    [InlineData("明明不是我做的，被冤枉了")]
    public void BeingDisrespectedOrBlamedIsFeelingWronged(string text)
    {
        Assert.Contains(EmotionTag.WRONGED, Tags(text));
    }

    /// <summary>「麻煩同事幫我代班」是客氣話，「加班費」是錢，都不是工作壓力。</summary>
    [Theory]
    [InlineData("麻煩同事幫我代班")]
    [InlineData("麻煩主管幫我簽核")]
    [InlineData("加班費發下來了")]
    public void PoliteRequestsAndOvertimePayAreNotWorkStress(string text)
    {
        Assert.Equal(EventType.WORK, EventOf(text));
    }

    [Theory]
    [InlineData("今天工作好麻煩")]
    [InlineData("這個客戶真的很麻煩")]
    public void WorkThatIsAHassleIsStillWorkStress(string text)
    {
        Assert.Equal(EventType.WORK_STRESS, EventOf(text));
    }

    [Fact]
    public void OvertimePayIsNotTiring()
    {
        Assert.DoesNotContain(EmotionTag.TIRED, Tags("加班費發下來了，開心"));
    }

    [Fact]
    public void NotUnhappyIsNotASmallHappinessEvent()
    {
        Assert.NotEqual(EventType.SMALL_HAPPINESS, EventOf("沒有不開心，只是累"));
    }

    /// <summary>
    /// 「氣」前面是人的時候是那個人讓你生氣，不是另一個詞：
    /// 令人氣憤、被家人氣到、被奧客氣死、剛才氣死我了。
    /// </summary>
    [Theory]
    [InlineData("這種事真的令人氣憤")]
    [InlineData("被家人氣到說不出話")]
    [InlineData("剛才氣死我了")]
    [InlineData("今天被奧客氣死")]
    [InlineData("被一個乘客氣到發抖")]
    [InlineData("被護士氣哭")]
    public void APersonBeforeItIsWhoMadeYouAngry(string text)
    {
        Assert.Contains(EmotionTag.ANGRY, Tags(text));
    }

    [Theory]
    [InlineData("他客氣到我都不好意思了")]
    [InlineData("團隊士氣到了谷底")]
    [InlineData("運氣壞到不行")]
    public void ButTheNounItselfIsStillNotAnger(string text)
    {
        Assert.DoesNotContain(EmotionTag.ANGRY, Tags(text));
    }
}
