using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 電腦版樹洞右欄「等一個回應」：只挑別人的、沒封鎖的、還沒人接住的貼文。
/// 牆上是匿名的，前端拿不到作者 id，所以這些過濾只能靠這支服務。
/// </summary>
public sealed class RantAwaitingReplyTests
{
    private const string Viewer = "user_viewer";
    private const string Other = "user_other";
    private const string IBlocked = "user_i_blocked";
    private const string BlockedMe = "user_blocked_me";

    [Fact]
    public void OnlyOthersUnansweredPostsFromPeopleWithoutABlockShowUp()
    {
        var name = nameof(OnlyOthersUnansweredPostsFromPeopleWithoutABlockShowUp);
        var db = TestWorld.Db(name);
        foreach (var id in new[] { Viewer, Other, IBlocked, BlockedMe }) db.Users.Add(TestWorld.User(id));

        db.RantPosts.AddRange(
            Post("p_other_open", Other),
            Post("p_mine", Viewer),
            Post("p_i_blocked", IBlocked),
            Post("p_blocked_me", BlockedMe),
            Post("p_answered", Other),
            Post("p_reply_taken_back", Other),
            Post("p_reply_hidden", Other),
            Post("p_hidden", Other, hidden: true),
            Post("p_deleted", Other, deleted: true),
            Post("p_too_old", Other, createdAt: DateTimeOffset.UtcNow.AddDays(-31)));

        db.RantReplies.AddRange(
            Reply("r1", "p_answered"),
            Reply("r2", "p_reply_taken_back", deletedAt: DateTimeOffset.UtcNow),
            Reply("r3", "p_reply_hidden", hiddenAt: DateTimeOffset.UtcNow));

        db.UserBlocks.AddRange(
            new UserBlockRecord { Id = "b1", BlockerId = Viewer, BlockedId = IBlocked },
            new UserBlockRecord { Id = "b2", BlockerId = BlockedMe, BlockedId = Viewer });
        db.SaveChanges();

        var ids = Service(db).GetAwaitingReply(Viewer).Select(x => x.Id).OrderBy(x => x).ToList();

        // 收回的、被藏的回應不算「有人接住」，那兩篇還是在等
        Assert.Equal(new[] { "p_other_open", "p_reply_hidden", "p_reply_taken_back" }, ids);
    }

    [Fact]
    public void NewestComesFirstAndNoReplyTextIsSent()
    {
        var name = nameof(NewestComesFirstAndNoReplyTextIsSent);
        var db = TestWorld.Db(name);
        db.Users.Add(TestWorld.User(Viewer));
        db.Users.Add(TestWorld.User(Other));
        db.RantPosts.AddRange(
            Post("p_old", Other, createdAt: DateTimeOffset.UtcNow.AddDays(-2)),
            Post("p_new", Other, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));
        db.SaveChanges();

        var posts = Service(db).GetAwaitingReply(Viewer);

        Assert.Equal(new[] { "p_new", "p_old" }, posts.Select(x => x.Id));
        Assert.All(posts, p => Assert.Equal(0, p.ReplyCount));
        Assert.All(posts, p => Assert.False(p.IsMine));
    }

    [Fact]
    public void AnEmptyViewerGetsNothing()
    {
        var db = TestWorld.Db(nameof(AnEmptyViewerGetsNothing));
        db.Users.Add(TestWorld.User(Other));
        db.RantPosts.Add(Post("p", Other));
        db.SaveChanges();

        Assert.Empty(Service(db).GetAwaitingReply(""));
    }

    private static RantPostRecord Post(string id, string userId, bool hidden = false, bool deleted = false, DateTimeOffset? createdAt = null)
        => new()
        {
            Id = id,
            UserId = userId,
            Nickname = userId,
            Content = "今天有點累",
            IsHidden = hidden,
            DeletedAt = deleted ? DateTimeOffset.UtcNow : null,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow.AddHours(-3)
        };

    private static RantReplyRecord Reply(string id, string postId, DateTimeOffset? deletedAt = null, DateTimeOffset? hiddenAt = null)
        => new()
        {
            Id = id,
            RantPostId = postId,
            UserId = Viewer,
            Nickname = Viewer,
            Content = "我懂",
            DeletedAt = deletedAt,
            HiddenAt = hiddenAt
        };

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
