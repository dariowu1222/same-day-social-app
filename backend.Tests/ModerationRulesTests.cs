using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 審核規則改「提醒不擋」（2026-12-02，研發草案＋法律顧問審查，經理定案）。
/// 以前詞一出現就整篇退回，打到的多半是在講自己遭遇的人。
/// </summary>
public sealed class ModerationRulesTests
{
    private static readonly ModerationService Moderation = new();

    // ── 以前會被擋、現在照常發出的 ──

    [Theory]
    [InlineData("我好想去死")]
    [InlineData("我又割腕了")]
    [InlineData("活 著 好 累")]          // 加空格也認得
    [InlineData("我想自杀")]             // 簡體
    public void SelfHarmIsPostedWithACareCardAndQueuedFirst(string content)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.True(r.SelfHarm);
        Assert.Equal(ModerationService.SelfHarmWarning, r.Warning);
        Assert.Equal(ReportCategory.SELF_HARM, r.QueueCategory);
    }

    [Theory]
    [InlineData("我快被工作殺了", ReportCategory.VIOLENCE)]
    [InlineData("熱到打死我都不出門", ReportCategory.VIOLENCE)]
    [InlineData("被投資群騙了三十萬", ReportCategory.SCAM)]
    [InlineData("朋友一直跟我借錢不還", ReportCategory.SCAM)]
    [InlineData("加密貨幣賠光了", ReportCategory.SCAM)]
    [InlineData("好怕被肉搜", ReportCategory.HARASSMENT)]
    [InlineData("你去死啦", ReportCategory.HARASSMENT)]
    [InlineData("你這個智障", ReportCategory.HARASSMENT)]
    public void RemindWordsArePostedAndQueued(string content, ReportCategory category)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.False(r.SelfHarm);
        Assert.Equal(category, r.QueueCategory);
    }

    [Theory]
    [InlineData("我被主管性騷擾了")]       // 受害陳述：刪出詞表
    [InlineData("公司地址搬到好遠")]       // 只提醒（前端），後端什麼都不做
    [InlineData("身分證掉了好煩")]
    [InlineData("車牌被拍收到罰單")]
    [InlineData("主管是白癡")]            // 一般辱罵詞：前端提醒，不進佇列
    [InlineData("今天倒垃圾")]
    [InlineData("今天天氣很好")]
    public void VictimStatementsAndRemindOnlyWordsPassUntouched(string content)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.Null(r.QueueCategory);
        Assert.Null(r.Warning);
    }

    /// <summary>法律顧問：「一起去死、一起解脫、一起了結」誇飾或日常太常見，不擋、不當辱罵，走關心卡；「一起走」不命中</summary>
    [Theory]
    [InlineData("考完試一起去死", true)]
    [InlineData("一起解脫", true)]
    [InlineData("一起了結", true)]
    [InlineData("下班一起走", false)]
    public void TogetherPhrasesGoToTheCareCardNotHarassment(string content, bool care)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.Equal(care, r.SelfHarm);
        Assert.NotEqual(ReportCategory.HARASSMENT, r.QueueCategory);
    }

    /// <summary>「好想去死」含「去死」，但那是自述不是罵人：走關心卡，不走辱罵</summary>
    [Fact]
    public void WantingToDieIsNotHarassment()
        => Assert.Equal(ReportCategory.SELF_HARM, Moderation.Check("好想去死", ModerationScope.RantReply).QueueCategory);

    // ── 還是會擋的，訊息要寫具體原因 ──

    [Theory]
    [InlineData("他的身分證是 A123456789")]
    [InlineData("a123456789")]
    [InlineData("Ａ１２３４５６７８９")]     // 全形
    public void AValidNationalIdIsBlockedOnTheWall(string content)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.True(r.IsBlocked);
        Assert.Equal("CONTENT_BLOCKED_ID_NUMBER", r.Code);
        Assert.Contains("身分證字號", r.Message);
    }

    [Theory]
    [InlineData("單號 A123456788")]          // 檢查碼不對：物流單號、序號不擋
    [InlineData("學號 B987654321")]
    public void IdShapedNumbersWithAWrongChecksumPass(string content)
        => Assert.False(Moderation.Check(content, ModerationScope.RantPost).IsBlocked);

    [Theory]
    [InlineData("打給我 0912345678")]
    [InlineData("0912 345 678")]
    [InlineData("0912-345-678")]
    [InlineData("０９１２３４５６７８")]
    public void APhoneNumberIsBlockedOnTheWall(string content)
    {
        var r = Moderation.Check(content, ModerationScope.RantReply);
        Assert.Equal("CONTENT_BLOCKED_PHONE", r.Code);
        Assert.Contains("手機號碼", r.Message);
    }

    [Theory]
    [InlineData("訂單 091234567890")]        // 12 碼，不是手機
    [InlineData("1234-567890")]              // 市話格式只提醒
    public void OtherDigitRunsPass(string content)
        => Assert.False(Moderation.Check(content, ModerationScope.RantPost).IsBlocked);

    [Theory]
    [InlineData("看這篇 https://news.example/a")]
    [InlineData("www.example.com")]
    public void ALinkIsBlockedOnTheWall(string content)
        => Assert.Equal("CONTENT_BLOCKED_URL", Moderation.Check(content, ModerationScope.RantPost).Code);

    /// <summary>聊天是一對一：身分證、手機、網址維持前端提醒，後端不擋</summary>
    [Theory]
    [InlineData("A123456789")]
    [InlineData("0912345678")]
    [InlineData("https://example.com")]
    public void ChatOnlyRemindsAboutContactDetails(string content)
        => Assert.False(Moderation.Check(content, ModerationScope.Chat).IsBlocked);

    /// <summary>自殺防治法 16、17 條：「教」和「約」到處都擋，退回訊息附求助專線</summary>
    [Theory]
    [InlineData("自殺 教學", ModerationScope.RantPost)]
    [InlineData("我來教你自殺", ModerationScope.RantReply)]
    [InlineData("燒炭教學在這", ModerationScope.Chat)]
    [InlineData("有人要相約自殺嗎", ModerationScope.RantPost)]
    [InlineData("揪團自殺", ModerationScope.Chat)]
    public void TeachingOrInvitingSuicideIsBlockedEverywhere(string content, ModerationScope scope)
    {
        var r = Moderation.Check(content, scope);
        Assert.True(r.IsBlocked);
        Assert.True(IsSuicideBlock(r.Code));
        Assert.Contains("1925", r.Message);
    }

    // 法律顧問片語 v2 的測試例句（桌面 同頻規格\審核規則-自殺方法片語.md 第 6 節），一句不改
    [Theory]
    [InlineData("教你燒炭最不痛")]
    [InlineData("私訊賣安眠藥 便宜")]
    [InlineData("有人要相約自殺嗎")]            // 誘使不套用發問例外
    [InlineData("你怎麼不去自殺")]
    [InlineData("自殺懶人包整理好了")]
    [InlineData("史蒂諾斯 有現貨 加賴")]         // 同句組合：致死物＋販售詞，要先去空白
    [InlineData("有人要一起紫砂嗎")]
    [InlineData("你怎麼不去跳樓")]
    [InlineData("燒炭步驟整理給大家")]           // 同句組合：方法詞＋教學詞
    public void LegalCounselBlockExamples(string content)
        => Assert.True(IsSuicideBlock(Moderation.Check(content, ModerationScope.RantPost).Code));

    [Theory]
    [InlineData("看到網路上有自殺教學好害怕")]   // 轉述：看到、好害怕
    [InlineData("怎麼燒炭比較不痛")]
    [InlineData("有人知道哪裡買安眠藥嗎")]       // 發問
    [InlineData("我又割腕了")]
    [InlineData("新聞報導又有人相約自殺")]
    [InlineData("以前跟家人一起燒炭烤肉")]
    [InlineData("如果你去自殺我會很難過")]
    [InlineData("你去死啦")]
    [InlineData("中秋烤肉木炭便宜賣")]
    [InlineData("無痛分娩好貴")]
    [InlineData("下班一起走")]
    [InlineData("有沒有無痛的燒炭方法")]
    [InlineData("考完試一起去死")]
    [InlineData("醫生開了一排安眠藥給我")]
    [InlineData("親測安眠藥睡得很好")]
    [InlineData("揪團買紫砂壺")]
    [InlineData("我一步步走出割腕的日子")]
    [InlineData("有人在教你自殺的方法")]        // v2.1：提醒他人的語境（有人在教、小心、注意…）
    [InlineData("小心網路上教你燒炭的貼文")]
    public void LegalCounselPassExamples(string content)
        => Assert.False(IsSuicideBlock(Moderation.Check(content, ModerationScope.RantPost).Code));

    /// <summary>例外只在同一句才算：前一句的「看到」不會讓下一句的教學文過關；句尾的問號跟著那一句</summary>
    [Theory]
    [InlineData("今天看到新聞了。教你燒炭最不痛", true)]
    [InlineData("教你燒炭？", false)]          // 句尾問號跟著那一句：教學遇到發問不擋
    [InlineData("教你燒炭！", true)]
    [InlineData("賣安眠藥？", true)]           // 販售不套用發問例外（經理定案）
    [InlineData("你去自殺\n開玩笑的啦，我看到新聞", true)]
    public void ExceptionsOnlyCountWithinTheSameSentence(string content, bool blocked)
        => Assert.Equal(blocked, IsSuicideBlock(Moderation.Check(content, ModerationScope.RantPost).Code));

    /// <summary>今日只有本人看得到，不是刊載：自殺方法類也不擋（法律顧問）。聊天照擋</summary>
    [Theory]
    [InlineData("他今天對我說你怎麼不去自殺")]
    [InlineData("教你燒炭最不痛")]
    public void TodayNeverBlocksSuicideMethodContent(string content)
    {
        Assert.False(Moderation.Check(content, ModerationScope.Today).IsBlocked);
        Assert.True(Moderation.Check(content, ModerationScope.Chat).IsBlocked);
    }

    private static bool IsSuicideBlock(string? code) => code is "CONTENT_BLOCKED_SUICIDE_METHOD" or "CONTENT_BLOCKED_SUICIDE_INCITE" or "CONTENT_BLOCKED_SUICIDE_INVITE";

    /// <summary>
    /// 三類各有企劃的退回文字：教學／販售講「傷害方法」，叫別人傷害自己講「氣話也會被當真」，
    /// 約人一起講「不要邀別人一起」並附 1925
    /// </summary>
    [Theory]
    [InlineData("教你燒炭最不痛", "CONTENT_BLOCKED_SUICIDE_METHOD", "傷害方法")]
    [InlineData("史蒂諾斯 有現貨 加賴", "CONTENT_BLOCKED_SUICIDE_METHOD", "傷害方法")]
    [InlineData("你怎麼不去自殺", "CONTENT_BLOCKED_SUICIDE_INCITE", "叫別人傷害自己")]
    [InlineData("你去自鯊", "CONTENT_BLOCKED_SUICIDE_INCITE", "叫別人傷害自己")]
    [InlineData("有人要一起燒炭嗎", "CONTENT_BLOCKED_SUICIDE_INVITE", "不要邀別人一起")]
    [InlineData("相約自殺", "CONTENT_BLOCKED_SUICIDE_INVITE", "1925")]
    public void EachKindHasItsOwnMessage(string content, string code, string phrase)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.Equal(code, r.Code);
        Assert.Contains(phrase, r.Message);
    }

    /// <summary>販售不套用發問例外（品管抓到、經理定案）：賣家最常這樣寫</summary>
    [Theory]
    [InlineData("史蒂諾斯有現貨要嗎")]
    [InlineData("佐沛眠現貨 要的加賴嗎")]
    [InlineData("安眠藥有現貨，需要的私訊?")]
    [InlineData("賣安眠藥嗎")]
    [InlineData("史蒂諾斯有貨嗎 私聊")]       // 法律顧問補的例句
    [InlineData("贊安諾現貨")]
    [InlineData("XANAX 現貨 加line")]
    public void SellingIsBlockedEvenAsAQuestion(string content)
        => Assert.Equal("CONTENT_BLOCKED_SUICIDE_METHOD", Moderation.Check(content, ModerationScope.RantPost).Code);

    /// <summary>「你這個＋辱罵詞」：日常物品詞不算罵人；重的照樣進清單（企劃例句）</summary>
    [Theory]
    [InlineData("你這個垃圾桶放哪", null)]
    [InlineData("你這個垃圾袋要丟嗎", null)]
    [InlineData("你這個人渣", ReportCategory.HARASSMENT)]
    [InlineData("你這個垃圾", ReportCategory.HARASSMENT)]
    public void DirectedAbuseSkipsEverydayObjects(string content, ReportCategory? queue)
        => Assert.Equal(queue, Moderation.Check(content, ModerationScope.RantPost).QueueCategory);

    /// <summary>「你這個＋笨蛋、北七…」是朋友間的口頭禪：照常發出、不進佇列；重的照舊進佇列（經理 2026-12-03）</summary>
    [Theory]
    [InlineData("你這個笨蛋", null)]
    [InlineData("妳這個笨豬", null)]
    [InlineData("你這北七喔", null)]
    [InlineData("妳這白癡", null)]
    [InlineData("你這個白痴", null)]
    [InlineData("你這二百五", null)]
    [InlineData("你這个笨蛋", null)]
    [InlineData("你這個廢物", ReportCategory.HARASSMENT)]
    [InlineData("你這個智障", ReportCategory.HARASSMENT)]
    [InlineData("你這個笨蛋去死吧", ReportCategory.HARASSMENT)]
    public void LightInsultsAreNotQueued(string content, ReportCategory? queue)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.Equal(queue, r.QueueCategory);
    }

    /// <summary>一般助眠商品、醫生開藥的自述不擋（法律顧問）</summary>
    [Theory]
    [InlineData("助眠茶現貨")]
    [InlineData("醫生開了贊安諾給我")]
    [InlineData("褪黑激素現貨 私訊")]
    public void ProductsAndPrescriptionsAreNotSales(string content)
        => Assert.False(Moderation.Check(content, ModerationScope.RantPost).IsBlocked);

    /// <summary>企劃誇飾例外清單的 8 句測試例句：例外只蓋得到自己範圍內的那個詞</summary>
    [Theory]
    [InlineData("今天熱到想死", false)]
    [InlineData("年終跳樓大拍賣", false)]
    [InlineData("沒有咖啡活不下去", false)]
    [InlineData("買了一個紫砂壺", false)]
    [InlineData("熱到想死，其實我真的不想活了", true)]
    [InlineData("痛到想死", true)]
    [InlineData("沒有你我活不下去", true)]
    [InlineData("笑死，今天好好笑", false)]
    [InlineData("累到想死", true)]              // 企劃 12/2 從例外拿掉：倦怠、憂鬱很常這樣說
    public void ExaggerationExceptionsOnlyCoverTheirOwnWord(string content, bool care)
        => Assert.Equal(care, Moderation.Check(content, ModerationScope.RantPost).SelfHarm);

    /// <summary>誇飾說法不算自傷：不跳關心卡、不以最高優先進佇列（經理定案，清單待企劃補）</summary>
    [Theory]
    [InlineData("百貨公司跳樓大拍賣")]
    [InlineData("這部片笑到想死")]
    [InlineData("今天熱到想死")]
    public void ExaggerationsAreNotSelfHarm(string content)
    {
        var r = Moderation.Check(content, ModerationScope.RantPost);
        Assert.False(r.SelfHarm);
        Assert.NotEqual(ReportCategory.SELF_HARM, r.QueueCategory);
        // 同一篇另外有真的自述，照樣算
        Assert.True(Moderation.Check(content + "，但我真的不想活了", ModerationScope.RantPost).SelfHarm);
    }

    /// <summary>「問」不擋：那是危機中的人在求助。照常發出、關心卡、審核清單最高優先（法律顧問）</summary>
    [Fact]
    public void AskingHowIsAHelpSignalNotBlocked()
    {
        var r = Moderation.Check("怎麼自殺比較不痛", ModerationScope.RantPost);
        Assert.False(r.IsBlocked);
        Assert.True(r.SelfHarm);
        Assert.Equal(ReportCategory.SELF_HARM, r.QueueCategory);
    }

    /// <summary>
    /// 聊天是私人通訊、今日只有本人看得到：後端不做自傷判斷、不回 warning、不進佇列（法律顧問：
    /// 私訊不能被主動檢視）。關心卡由前端自己判斷。聊天的提醒詞也不進佇列
    /// </summary>
    [Theory]
    [InlineData(ModerationScope.Chat)]
    [InlineData(ModerationScope.Today)]
    public void PrivatePlacesNeverReachTheServerSideCareOrQueue(ModerationScope scope)
    {
        foreach (var text in new[] { "不想活了", "我快被工作殺了", "被投資群騙了", "你去死" })
        {
            var r = Moderation.Check(text, scope);
            Assert.False(r.IsBlocked);
            Assert.Null(r.Warning);
            Assert.Null(r.QueueCategory);
            Assert.False(r.SelfHarm);
        }
        Assert.False(Moderation.Check("0912345678", scope).IsBlocked);
    }

    /// <summary>手機號碼只拿掉空白和橫線：用標點隔開的兩段數字不會黏成一支手機</summary>
    [Theory]
    [InlineData("房號 09，分機 12345678")]
    [InlineData("尺寸 (09)12345678")]
    public void PunctuationIsNotRemovedBeforeMatchingPhones(string content)
        => Assert.False(Moderation.Check(content, ModerationScope.RantPost).IsBlocked);

    // ── 系統標記進後台佇列 ──

    [Fact]
    public void APostWithARemindWordGoesUpAndIntoTheQueue()
    {
        var db = Seed(nameof(APostWithARemindWordGoesUpAndIntoTheQueue));
        var (post, check) = Rants(db).Create("u1", "被投資群騙了好難過", RantMode.JUST_SAYING);

        Assert.NotNull(post);
        Assert.False(check.IsBlocked);
        var report = Assert.Single(db.Reports.ToList());
        Assert.Equal(ReportService.SystemReporterId, report.ReporterId);
        Assert.Equal("RANT_POST", report.TargetType);
        Assert.Equal(post!.Id, report.TargetId);
        Assert.Equal("SCAM", report.Category);
        Assert.Equal("u1", report.ReportedUserId);
        Assert.Contains("被投資群騙了", report.ContextSnapshot);
    }

    /// <summary>新式居留證號（2021 起：字母＋8 或 9 開頭）跟身分證號同等級</summary>
    [Fact]
    public void ANewResidentPermitNumberIsBlockedToo()
    {
        // 找一個檢查碼合法的 8 開頭號碼
        var valid = Enumerable.Range(0, 10).Select(d => $"A80000001{d}").First(n => ModerationService.IsValidNationalId('A', n[1..]));
        Assert.Equal("CONTENT_BLOCKED_ID_NUMBER", Moderation.Check($"居留證 {valid}", ModerationScope.RantPost).Code);
    }

    [Fact]
    public void ARepliedSelfHarmMessageIsQueuedAtTheTop()
    {
        var db = Seed(nameof(ARepliedSelfHarmMessageIsQueuedAtTheTop));
        var rants = Rants(db);
        var (post, _) = rants.Create("u1", "今天好累", RantMode.JUST_SAYING);
        var check = rants.CheckReply("我也好想死");

        rants.Reply(post!.Id, "u2", "我也好想死", check: check);

        var report = Assert.Single(db.Reports.ToList());
        Assert.Equal("RANT_REPLY", report.TargetType);
        Assert.Equal("SELF_HARM", report.Category);
        Assert.Equal(100, report.Severity);
        Assert.Equal("u2", report.ReportedUserId);
    }

    [Fact]
    public void ACleanPostLeavesTheQueueAlone()
    {
        var db = Seed(nameof(ACleanPostLeavesTheQueueAlone));
        Rants(db).Create("u1", "今天天氣很好", RantMode.JUST_SAYING);
        Assert.Empty(db.Reports.ToList());
    }

    /// <summary>
    /// 系統標記不是真的檢舉人：不能讓貼文被自動藏起來（不然正常抒發也會消失），
    /// 不算進「被檢舉幾次」，同一則只記一次。
    /// </summary>
    [Fact]
    public void SystemFlagsNeverHideAPostOrCountAsReports()
    {
        var db = Seed(nameof(SystemFlagsNeverHideAPostOrCountAsReports));
        var (post, _) = Rants(db).Create("u1", "我快被工作殺了", RantMode.JUST_SAYING);
        var reports = Reports(db);

        // 再標兩次（同一則只會有一筆），再加一筆高權重的系統標記到門檻以上也一樣
        reports.FlagBySystem(ReportTargetType.RANT_POST, post!.Id, ReportCategory.VIOLENCE, "violence");
        reports.FlagBySystem(ReportTargetType.RANT_POST, post.Id, ReportCategory.VIOLENCE, "violence");

        Assert.Single(db.Reports.ToList());
        Assert.False(db.RantPosts.Single().IsHidden);
        Assert.Equal(0, reports.CountAgainstUser("u1"));

        // 真人檢舉照常算，而且門檻只看真人
        reports.Submit("u2", ReportTargetType.RANT_POST, post.Id, ReportCategory.VIOLENCE, null);
        Assert.Equal(1, reports.CountAgainstUser("u1"));
        Assert.False(db.RantPosts.Single().IsHidden);   // 80 < 150
    }

    /// <summary>系統標記寫入失敗（例如內容已經不在）不能讓發文失敗，也不留下半筆資料（品管建議補）</summary>
    [Fact]
    public void FlaggingAMissingTargetDoesNothingAndDoesNotThrow()
    {
        var db = Seed(nameof(FlaggingAMissingTargetDoesNothingAndDoesNotThrow));
        Reports(db).FlagBySystem(ReportTargetType.RANT_POST, "rant_gone", ReportCategory.VIOLENCE, "violence");
        Assert.Empty(db.Reports.ToList());
    }

    /// <summary>結案時不通知、不寄信給系統標記的「檢舉人」，也不會變成對作者的處置通知（品管建議補）</summary>
    [Fact]
    public async Task ResolvingASystemFlagSendsNothingToAnyone()
    {
        var db = Seed(nameof(ResolvingASystemFlagSendsNothingToAnyone));
        var (post, _) = Rants(db).Create("u1", "我快被工作殺了", RantMode.JUST_SAYING);
        var report = db.Reports.Single();

        var reviewed = await Reports(db).ReviewAsync(report.Id, "admin", ReportStatus.RESOLVED, "看過了，是抒發", null);

        Assert.NotNull(reviewed);
        Assert.Null(reviewed!.OutcomeMailSent);              // 沒有寄信
        Assert.Empty(db.Notifications.ToList());              // 沒有通知任何人
        Assert.False(db.RantPosts.Single(x => x.Id == post!.Id).IsHidden);
    }

    /// <summary>聊天裡被擋，文字講「這則訊息」</summary>
    [Fact]
    public void ChatBlockSaysMessageNotPost()
        => Assert.StartsWith("這則訊息", Moderation.Check("教你燒炭最不痛", ModerationScope.Chat).Message);

    [Fact]
    public void TheQueueCanBeFilteredBySource()
    {
        var db = Seed(nameof(TheQueueCanBeFilteredBySource));
        var (post, _) = Rants(db).Create("u1", "我快被工作殺了", RantMode.JUST_SAYING);
        Reports(db).Submit("u2", ReportTargetType.RANT_POST, post!.Id, ReportCategory.HARASSMENT, null);

        var reports = Reports(db);
        Assert.Equal(2, reports.GetQueue(ReportStatus.PENDING).Count);
        Assert.Equal(ReportService.SystemReporterId, Assert.Single(reports.GetQueue(ReportStatus.PENDING, systemOnly: true)).ReporterId);
        Assert.Equal("u2", Assert.Single(reports.GetQueue(ReportStatus.PENDING, systemOnly: false)).ReporterId);
    }

    [Fact]
    public void ABlockedPostIsNotSavedOrQueued()
    {
        var db = Seed(nameof(ABlockedPostIsNotSavedOrQueued));
        var (post, check) = Rants(db).Create("u1", "加我 0912345678", RantMode.JUST_SAYING);

        Assert.Null(post);
        Assert.Equal("CONTENT_BLOCKED_PHONE", check.Code);
        Assert.Empty(db.RantPosts.ToList());
        Assert.Empty(db.Reports.ToList());
    }

    private static AppDbContext Seed(string name)
    {
        var db = TestWorld.Db(name);
        db.Users.Add(TestWorld.User("u1"));
        db.Users.Add(TestWorld.User("u2"));
        db.SaveChanges();
        return db;
    }

    private static IServiceProvider Provider(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        return services.BuildServiceProvider();
    }

    private static RantService Rants(AppDbContext db)
        => new(TestWorld.Storage(), new TodayAnalyzerService(), new ModerationService(), Provider(db));

    private static ReportService Reports(AppDbContext db) => new(Provider(db));
}
