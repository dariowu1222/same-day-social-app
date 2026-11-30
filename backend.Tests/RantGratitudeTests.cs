using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 樹洞的感謝、收藏、接住數、「這篇有 N 個人回應了你」（UI 規格 S19–S23）。
///
/// 規則：只有發文者能謝、能收藏，對象只能是別人還看得到的回應；數字只有本人看得到；
/// 「接住」只算發文者謝過或收藏過的。
/// </summary>
public sealed class RantGratitudeTests
{
    private const string Author = "user_author";
    private const string Replier = "user_replier";
    private const string Second = "user_second";
    private const string Bystander = "user_bystander";
    private const string PostId = "rant_1";

    // ── 謝謝這則回應 ──

    [Fact]
    public void ThePosterCanThankAReplyOnceAndTheReplierIsToldWithoutLearningWho()
    {
        var world = World.Create(nameof(ThePosterCanThankAReplyOnceAndTheReplierIsToldWithoutLearningWho));
        world.AddReply("reply_1", Replier);

        Assert.Equal(GratitudeError.None, world.Gratitude.Thank(PostId, "reply_1", Author, "caught"));
        Assert.Equal(GratitudeError.AlreadyThanked, world.Gratitude.Thank(PostId, "reply_1", Author, "better"));

        var notice = Assert.Single(world.Db.Notifications);
        Assert.Equal(Replier, notice.RecipientId);
        Assert.Equal("你在〈今天真的很累，一直在想是…〉的回應，讓對方覺得被接住了", notice.Body);
        Assert.DoesNotContain(Author, notice.Body + notice.Title);
    }

    [Theory]
    [InlineData(Bystander, "reply_1")] // 不是發文者
    [InlineData(Replier, "reply_1")]   // 回應的人謝自己
    [InlineData(Author, "reply_mine")] // 發文者謝自己的回應
    [InlineData(Author, "reply_nope")] // 不存在
    public void OnlyThePosterCanThankSomebodyElsesReply(string who, string replyId)
    {
        var world = World.Create(nameof(OnlyThePosterCanThankSomebodyElsesReply) + who + replyId);
        world.AddReply("reply_1", Replier);
        world.AddReply("reply_mine", Author);

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Thank(PostId, replyId, who, "caught"));
        Assert.Empty(world.Db.RantReplyThanks);
    }

    /// <summary>
    /// 封鎖關係（不論誰封鎖誰）下不能謝（品管 2026-11-29）：感謝會送通知給回應者，
    /// A 封鎖了 B、A 去回應 B 的樹洞，B 謝謝 A，A 不能因此收到 B 的訊號。
    /// 回「找不到」不透露原因；選單上的「謝謝」也不出現（thankedByMe 不給）。收藏只影響自己，照常。
    /// </summary>
    [Theory]
    [InlineData(true)]  // 回應者封鎖了發文者
    [InlineData(false)] // 發文者封鎖了回應者
    public void NoThanksAcrossABlock(bool replierBlockedAuthor)
    {
        var world = World.Create(nameof(NoThanksAcrossABlock) + replierBlockedAuthor);
        world.AddReply("reply_1", Replier);
        world.AddReply("reply_2", Second);
        world.Db.UserBlocks.Add(new UserBlockRecord
        {
            Id = "block_1",
            BlockerId = replierBlockedAuthor ? Replier : Author,
            BlockedId = replierBlockedAuthor ? Author : Replier,
        });
        world.Db.SaveChanges();

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Thank(PostId, "reply_1", Author, "caught"));
        Assert.Empty(world.Db.RantReplyThanks);
        Assert.Empty(world.Db.Notifications);

        var mine = world.Detail(Author);
        Assert.Null(Reply(mine, "reply_1").ThankedByMe);
        Assert.False(Reply(mine, "reply_2").ThankedByMe); // 沒封鎖的人照常可以謝
        Assert.Equal(GratitudeError.None, world.Gratitude.Bookmark(PostId, "reply_1", Author));
    }

    [Fact]
    public void AHiddenReplyCannotBeThanked()
    {
        var world = World.Create(nameof(AHiddenReplyCannotBeThanked));
        world.AddReply("reply_1", Replier);
        world.Rants.SetReplyHidden(PostId, "reply_1", Author, hidden: true);

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Thank(PostId, "reply_1", Author, "caught"));
    }

    [Fact]
    public void AWithdrawnReplyCannotBeThanked()
    {
        var world = World.Create(nameof(AWithdrawnReplyCannotBeThanked));
        world.AddReply("reply_1", Replier);
        world.Rants.DeleteReply(PostId, "reply_1", Replier);

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Thank(PostId, "reply_1", Author, "caught"));
    }

    [Fact]
    public void NothingCanBeThankedOnADeletedPost()
    {
        var world = World.Create(nameof(NothingCanBeThankedOnADeletedPost));
        world.AddReply("reply_1", Replier);
        world.Rants.Delete(PostId, Author);

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Thank(PostId, "reply_1", Author, "caught"));
    }

    /// <summary>只能選預設的句子：送任何自由文字都不收。</summary>
    [Theory]
    [InlineData("加我 LINE：abc123")]
    [InlineData("")]
    [InlineData(null)]
    public void OnlyAPresetIsAccepted(string? presetId)
    {
        var world = World.Create(nameof(OnlyAPresetIsAccepted) + presetId);
        world.AddReply("reply_1", Replier);

        Assert.Equal(GratitudeError.UnknownPreset, world.Gratitude.Thank(PostId, "reply_1", Author, presetId));
    }

    [Fact]
    public void ThePresetsPutTheBestFitFirstButKeepAllTen()
    {
        var world = World.Create(nameof(ThePresetsPutTheBestFitFirstButKeepAllTen));

        var advice = world.Gratitude.PresetsFor(RantMode.GIVE_ADVICE);
        var distract = world.Gratitude.PresetsFor(RantMode.DISTRACT_ME);

        Assert.Equal("advice", advice[0].Id);
        Assert.Equal("laugh", distract[0].Id);
        Assert.Equal(10, advice.Count);
        Assert.Equal(RantGratitudeService.Presets.Select(x => x.Id).Order(), advice.Select(x => x.Id).Order());
        Assert.DoesNotContain(RantGratitudeService.Presets, x => x.Text == "謝謝你願意陪我");
    }

    // ── 收藏 ──

    [Fact]
    public void ABookmarkKeepsOnlyAReferenceAndShowsGoneWhenTheReplyIsWithdrawn()
    {
        var world = World.Create(nameof(ABookmarkKeepsOnlyAReferenceAndShowsGoneWhenTheReplyIsWithdrawn));
        world.AddReply("reply_1", Replier);

        Assert.Equal(GratitudeError.None, world.Gratitude.Bookmark(PostId, "reply_1", Author));
        Assert.Equal("reply_1", world.Gratitude.BookmarksOf(Author).Single().ReplyContent);

        world.Rants.DeleteReply(PostId, "reply_1", Replier);

        var gone = world.Gratitude.BookmarksOf(Author).Single();
        Assert.True(gone.Gone);
        Assert.Equal("", gone.ReplyContent);
        Assert.Equal("", gone.PostExcerpt);

        // 看不到的那一則也要能從清單拿掉
        world.Gratitude.Unbookmark("reply_1", Author);
        Assert.Empty(world.Gratitude.BookmarksOf(Author));
    }

    [Fact]
    public void BookmarkingTwiceIsStillOneBookmark()
    {
        var world = World.Create(nameof(BookmarkingTwiceIsStillOneBookmark));
        world.AddReply("reply_1", Replier);

        world.Gratitude.Bookmark(PostId, "reply_1", Author);
        world.Gratitude.Bookmark(PostId, "reply_1", Author);

        Assert.Single(world.Db.RantReplyBookmarks);
    }

    [Theory]
    [InlineData(Bystander, "reply_1")]
    [InlineData(Author, "reply_mine")]
    public void OnlyThePosterCanBookmarkSomebodyElsesReply(string who, string replyId)
    {
        var world = World.Create(nameof(OnlyThePosterCanBookmarkSomebodyElsesReply) + who + replyId);
        world.AddReply("reply_1", Replier);
        world.AddReply("reply_mine", Author);

        Assert.Equal(GratitudeError.NotFound, world.Gratitude.Bookmark(PostId, replyId, who));
    }

    // ── 收到的感謝、接住數 ──

    [Fact]
    public void TheReplierSeesTheThanksTheyReceived()
    {
        var world = World.Create(nameof(TheReplierSeesTheThanksTheyReceived));
        world.AddReply("reply_1", Replier);
        world.Gratitude.Thank(PostId, "reply_1", Author, "remember");

        var item = Assert.Single(world.Gratitude.ThanksReceivedBy(Replier));

        Assert.Equal("我會記得這句話", item.PresetText);
        Assert.Equal("今天真的很累，一直在想是…", item.PostExcerpt);
        Assert.False(item.PostDeleted);
        Assert.Empty(world.Gratitude.ThanksReceivedBy(Author));
    }

    /// <summary>貼文被作者刪了：感謝照樣留著，只是沒有貼文摘要。</summary>
    [Fact]
    public void ThanksSurviveThePostBeingDeletedWithoutItsText()
    {
        var world = World.Create(nameof(ThanksSurviveThePostBeingDeletedWithoutItsText));
        world.AddReply("reply_1", Replier);
        world.Gratitude.Thank(PostId, "reply_1", Author, "caught");
        world.Rants.Delete(PostId, Author);

        var item = Assert.Single(world.Gratitude.ThanksReceivedBy(Replier));

        Assert.True(item.PostDeleted);
        Assert.Equal("", item.PostExcerpt);
    }

    /// <summary>
    /// 接住數＝謝過或收藏過你回應的「不同發文者」。同一個發文者又謝又收藏只算一個；
    /// 收回的回應連同它換來的感謝一起不算。
    /// </summary>
    [Fact]
    public void TheCaughtCountIsDistinctPostersWhoThankedOrKept()
    {
        var world = World.Create(nameof(TheCaughtCountIsDistinctPostersWhoThankedOrKept));
        world.AddReply("reply_1", Replier);
        world.AddReply("reply_2", Replier);
        world.Gratitude.Thank(PostId, "reply_1", Author, "caught");
        world.Gratitude.Bookmark(PostId, "reply_2", Author);
        Assert.Equal(1, world.Gratitude.CaughtCountOf(Replier));

        world.AddPost("rant_2", Second);
        world.AddReply("reply_3", Replier, "rant_2");
        world.Gratitude.Bookmark("rant_2", "reply_3", Second);
        Assert.Equal(2, world.Gratitude.CaughtCountOf(Replier));

        world.Rants.DeleteReply("rant_2", "reply_3", Replier);
        Assert.Equal(1, world.Gratitude.CaughtCountOf(Replier));
    }

    /// <summary>單純有人回應不算「接住」。</summary>
    [Fact]
    public void ReplyingAloneDoesNotCountAsCatching()
    {
        var world = World.Create(nameof(ReplyingAloneDoesNotCountAsCatching));
        world.AddReply("reply_1", Replier);

        Assert.Equal(0, world.Gratitude.CaughtCountOf(Replier));
    }

    // ── 詳情頁欄位與 24 小時卡 ──

    [Fact]
    public void OnlyThePosterGetsTheCountsAndTheirOwnMarks()
    {
        var world = World.Create(nameof(OnlyThePosterGetsTheCountsAndTheirOwnMarks), postAgeHours: 30);
        world.AddReply("reply_1", Replier);
        world.AddReply("reply_2", Replier);
        world.AddReply("reply_3", Second);
        world.Gratitude.Thank(PostId, "reply_1", Author, "caught");
        world.Gratitude.Bookmark(PostId, "reply_3", Author);

        var mine = world.Detail(Author);
        Assert.Equal(2, mine.CaughtByCount); // 兩個人，不是三則
        Assert.True(mine.ShowCaughtCard);
        Assert.True(Reply(mine, "reply_1").ThankedByMe);
        Assert.False(Reply(mine, "reply_2").ThankedByMe);
        Assert.True(Reply(mine, "reply_3").BookmarkedByMe);

        var theirs = world.Detail(Bystander);
        Assert.Null(theirs.CaughtByCount);
        Assert.Null(theirs.ShowCaughtCard);
        Assert.All(RantGratitudeService.Flatten(theirs.Replies), x => Assert.Null(x.ThankedByMe));
    }

    [Theory]
    [InlineData(23, true, false)]  // 還沒滿 24 小時
    [InlineData(25, false, false)] // 沒有人回應
    [InlineData(25, true, true)]
    public void TheCaughtCardWaitsTwentyFourHoursAndNeedsAResponder(int ageHours, bool withReply, bool expected)
    {
        var world = World.Create(nameof(TheCaughtCardWaitsTwentyFourHoursAndNeedsAResponder) + ageHours + withReply,
            postAgeHours: ageHours);
        if (withReply) world.AddReply("reply_1", Replier);

        Assert.Equal(expected, world.Detail(Author).ShowCaughtCard);
    }

    [Fact]
    public void TheCaughtCardStaysHiddenAfterItIsDismissed()
    {
        var world = World.Create(nameof(TheCaughtCardStaysHiddenAfterItIsDismissed), postAgeHours: 30);
        world.AddReply("reply_1", Replier);

        Assert.True(world.Gratitude.DismissCaughtCard(PostId, Author));
        Assert.False(world.Gratitude.DismissCaughtCard(PostId, Bystander));

        Assert.False(world.Detail(Author).ShowCaughtCard);
    }

    /// <summary>內文提到可能跟自傷有關的字詞：那時候需要的不是「去謝謝大家」的提示。</summary>
    [Fact]
    public void NoCaughtCardWhenThePostMentionsSelfHarm()
    {
        var world = World.Create(nameof(NoCaughtCardWhenThePostMentionsSelfHarm), postAgeHours: 30,
            content: "最近真的撐不下去了");
        world.AddReply("reply_1", Replier);

        Assert.False(world.Detail(Author).ShowCaughtCard);
    }

    /// <summary>
    /// 比對前先正規化（企劃審稿）：中間插空白或符號、簡體、英文大小寫都要抓到；
    /// 一般句子不能被誤判。只用來決定「要不要顯示道謝卡」，誤判的代價只是少一張卡。
    /// </summary>
    [Theory]
    [InlineData("最近真的想 死", true)]
    [InlineData("想.死", true)]
    [InlineData("我想去死", true)]
    [InlineData("昨天差點想不開", true)]
    [InlineData("活著好累喔", true)]
    [InlineData("最近一直想自杀", true)]
    [InlineData("i just want to KMS", true)]
    [InlineData("I want to kill  myself", true)]
    [InlineData("紫砂了算了", true)]
    [InlineData("想　死", true)]          // 全形空白
    [InlineData("ｉ　ｗａｎｔ　ｔｏ　ＫＭＳ", true)] // 全形英文
    [InlineData("好想自殺。", true)]
    [InlineData("活着没意义", true)]   // 簡體：照企劃的對照表逐字轉繁體再比
    [InlineData("真的撑不住了", true)]
    [InlineData("想解脱", true)]
    [InlineData("若干年后", false)]   // 干→乾 只影響比對，不會因此誤判
    [InlineData("想4點出門", false)]
    [InlineData("今天加班到九點，好累", false)]
    [InlineData("想去散步", false)]
    public void SelfHarmWordsAreFoundAfterNormalizing(string text, bool expected)
    {
        Assert.Equal(expected, SafetyLexicon.MentionsSelfHarm(text));
    }

    [Theory]
    [InlineData(ReportCategory.SELF_HARM, ReportStatus.PENDING)]   // 有人擔心他，不論審沒審
    [InlineData(ReportCategory.HARASSMENT, ReportStatus.RESOLVED)] // 檢舉成立
    public void NoCaughtCardWhenThePostWasReportedThatWay(ReportCategory category, ReportStatus status)
    {
        var world = World.Create(nameof(NoCaughtCardWhenThePostWasReportedThatWay) + category + status, postAgeHours: 30);
        world.AddReply("reply_1", Replier);
        world.Db.Reports.Add(new ReportRecord
        {
            Id = "report_1",
            TargetType = ReportTargetType.RANT_POST.ToString(),
            TargetId = PostId,
            ReporterId = Bystander,
            ReportedUserId = Author,
            Category = category.ToString(),
            Status = status.ToString(),
        });
        world.Db.SaveChanges();

        Assert.False(world.Detail(Author).ShowCaughtCard);
    }

    [Fact]
    public void ADismissedOrPendingReportOfAnotherKindDoesNotHideTheCard()
    {
        var world = World.Create(nameof(ADismissedOrPendingReportOfAnotherKindDoesNotHideTheCard), postAgeHours: 30);
        world.AddReply("reply_1", Replier);
        world.Db.Reports.Add(new ReportRecord
        {
            Id = "report_1",
            TargetType = ReportTargetType.RANT_POST.ToString(),
            TargetId = PostId,
            ReporterId = Bystander,
            ReportedUserId = Author,
            Category = ReportCategory.HARASSMENT.ToString(),
            Status = ReportStatus.DISMISSED.ToString(),
        });
        world.Db.SaveChanges();

        Assert.True(world.Detail(Author).ShowCaughtCard);
    }

    // ── 開關關閉時，詳情頁回應跟 main 一模一樣 ──

    [Fact]
    public void WithThePaidFeatureOffTheDetailHasNoNewFields()
    {
        var world = World.Create(nameof(WithThePaidFeatureOffTheDetailHasNoNewFields), postAgeHours: 30);
        world.AddReply("reply_1", Replier);

        var off = world.DetailJson(Author, paidOptionsEnabled: false);
        var on = world.DetailJson(Author, paidOptionsEnabled: true);

        foreach (var field in new[] { "caughtByCount", "showCaughtCard", "thankedByMe", "bookmarkedByMe" })
        {
            Assert.DoesNotContain(field, off, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(field, on, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ── 摘要 ──

    [Theory]
    [InlineData("短短的", 12, "短短的")]
    [InlineData("一二三四五六七八九十甲乙丙", 12, "一二三四五六七八九十甲乙…")]
    [InlineData("😀😀😀", 2, "😀😀…")]
    [InlineData("第一行\n第二行", 12, "第一行 第二行")]
    public void ExcerptsCutByCharactersAndNeverSplitAnEmoji(string text, int length, string expected)
    {
        Assert.Equal(expected, RantGratitudeService.Excerpt(text, length));
    }

    // ── 測試資料 ──

    private static RantReply Reply(RantPost post, string id)
        => RantGratitudeService.Flatten(post.Replies).Single(x => x.Id == id);

    private sealed class World
    {
        public required AppDbContext Db { get; init; }
        public required RantService Rants { get; init; }
        public required RantGratitudeService Gratitude { get; init; }
        public required IServiceProvider Services { get; init; }
        private int tick;

        public static World Create(string databaseName, int postAgeHours = 1, string content = "今天真的很累，一直在想是不是自己做錯了什麼")
        {
            var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
            db.Users.AddRange(TestWorld.User(Author), TestWorld.User(Replier), TestWorld.User(Second), TestWorld.User(Bystander));
            db.RantPosts.Add(new RantPostRecord
            {
                Id = PostId,
                UserId = Author,
                Nickname = Author,
                Content = content,
                Mode = RantMode.GIVE_ADVICE.ToString(),
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-postAgeHours),
            });
            db.SaveChanges();

            var collection = new ServiceCollection();
            collection.AddSingleton(db);
            var provider = collection.BuildServiceProvider();

            var storage = TestWorld.Storage();
            var rants = new RantService(storage, new TodayAnalyzerService(), new ModerationService(), provider);
            var notifications = new NotificationService(storage, provider);
            var gratitude = new RantGratitudeService(provider, storage, rants, notifications, TimeProvider.System);

            return new World { Db = db, Rants = rants, Gratitude = gratitude, Services = provider };
        }

        public void AddPost(string id, string userId)
        {
            Db.RantPosts.Add(new RantPostRecord
            {
                Id = id, UserId = userId, Nickname = userId, Content = "另一篇", CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
            });
            Db.SaveChanges();
        }

        public void AddReply(string id, string userId, string postId = PostId)
        {
            Db.RantReplies.Add(new RantReplyRecord
            {
                Id = id,
                RantPostId = postId,
                UserId = userId,
                Nickname = userId,
                Content = id,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-50 + ++tick),
            });
            Db.SaveChanges();
        }

        /// <summary>照 RantsController.GetOne 的順序：拿貼文 → 標 IsMine → 補欄位。</summary>
        public RantPost Detail(string viewerId)
        {
            var result = Controller(viewerId, paidOptionsEnabled: true).GetOne(PostId);
            return Assert.IsType<ApiResponse<RantPost>>(result.Value).Data!;
        }

        public string DetailJson(string viewerId, bool paidOptionsEnabled)
        {
            var result = Controller(viewerId, paidOptionsEnabled).GetOne(PostId);
            return JsonSerializer.Serialize(
                Assert.IsType<ApiResponse<RantPost>>(result.Value),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        private RantsController Controller(string viewerId, bool paidOptionsEnabled)
        {
            var requestServices = new ServiceCollection();
            requestServices.AddSingleton(Options.Create(new PaidOptionsOptions { Enabled = paidOptionsEnabled }));
            requestServices.AddSingleton(Gratitude);

            return new RantsController(Rants, TestWorld.MediaUrls())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = requestServices.BuildServiceProvider(),
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, viewerId)], "test")),
                    },
                },
            };
        }
    }
}
