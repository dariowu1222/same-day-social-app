using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 收回一則訊息之後，引用它的回覆不能還留著原文。
///
/// 引用回覆會把被引用的那段話複製一份存在自己身上。以前收回只清掉本尊，
/// 畫面上寫著「訊息已收回」，那段話卻還完整留在對方（或自己）的回覆裡，等於沒收回。
/// </summary>
public sealed class ChatRecallQuoteTests
{
    private const string RoomId = "room_recall";
    private const string Secret = "這句話我想收回";

    [Fact]
    public void RecallingAMessageAlsoBlanksTheCopyInsideRepliesThatQuoteIt()
    {
        var (service, db) = Build(nameof(RecallingAMessageAlsoBlanksTheCopyInsideRepliesThatQuoteIt));
        var original = service.SendMessage(RoomId, "user_a", Secret);
        var fromPeer = service.SendMessage(RoomId, "user_b", "對方的回覆", original.Id);
        var fromSelf = service.SendMessage(RoomId, "user_a", "自己補一句", original.Id);
        Assert.Equal(Secret, fromPeer.QuotedContent);

        var recalled = service.RecallMessage(original.Id, "user_a");

        Assert.NotNull(recalled);
        Assert.True(recalled!.IsRecalled);
        foreach (var id in new[] { fromPeer.Id, fromSelf.Id })
        {
            var reply = db.ChatMessages.Single(x => x.Id == id);
            Assert.Equal(ChatService.RecalledQuoteText, reply.QuotedContent);
            // 還是一則回覆：指向哪一則、當時是誰說的都留著，回覆自己的內容也不動
            Assert.Equal(original.Id, reply.QuotedMessageId);
            Assert.Equal("user_a", reply.QuotedSenderName);
            Assert.False(reply.IsRecalled);
        }
        Assert.Equal("對方的回覆", db.ChatMessages.Single(x => x.Id == fromPeer.Id).Content);
    }

    /// <summary>從使用者的角度看：重新載入這間房，哪裡都找不到那句話。</summary>
    [Fact]
    public void AfterARecallTheOriginalTextIsNowhereInTheRoom()
    {
        var (service, _) = Build(nameof(AfterARecallTheOriginalTextIsNowhereInTheRoom));
        var original = service.SendMessage(RoomId, "user_a", Secret);
        service.SendMessage(RoomId, "user_b", "對方的回覆", original.Id);

        service.RecallMessage(original.Id, "user_a");

        var messages = service.GetMessages(RoomId);
        Assert.Equal(2, messages.Count);
        Assert.DoesNotContain(messages, m => m.Content.Contains(Secret));
        Assert.DoesNotContain(messages, m => (m.QuotedContent ?? "").Contains(Secret));
    }

    [Fact]
    public void RepliesQuotingOtherMessagesAreLeftAlone()
    {
        var (service, db) = Build(nameof(RepliesQuotingOtherMessagesAreLeftAlone));
        var kept = service.SendMessage(RoomId, "user_b", "這句沒有收回");
        var original = service.SendMessage(RoomId, "user_a", Secret);
        var other = service.SendMessage(RoomId, "user_a", "回另一句", kept.Id);
        var plain = service.SendMessage(RoomId, "user_b", "沒有引用");

        service.RecallMessage(original.Id, "user_a");

        Assert.Equal("這句沒有收回", db.ChatMessages.Single(x => x.Id == other.Id).QuotedContent);
        Assert.Null(db.ChatMessages.Single(x => x.Id == plain.Id).QuotedContent);
    }

    /// <summary>收回被拒絕（不是本人，或超過兩分鐘）時，引用也不能被動到。</summary>
    [Fact]
    public void ARefusedRecallChangesNothing()
    {
        var (service, db) = Build(nameof(ARefusedRecallChangesNothing));
        var original = service.SendMessage(RoomId, "user_a", Secret);
        var reply = service.SendMessage(RoomId, "user_b", "對方的回覆", original.Id);

        Assert.Null(service.RecallMessage(original.Id, "user_b"));

        var old = db.ChatMessages.Single(x => x.Id == original.Id);
        old.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-3);
        db.SaveChanges();
        Assert.Null(service.RecallMessage(original.Id, "user_a"));

        Assert.Equal(Secret, db.ChatMessages.Single(x => x.Id == reply.Id).QuotedContent);
        Assert.False(db.ChatMessages.Single(x => x.Id == original.Id).IsRecalled);
    }

    /// <summary>先收回、後來才被引用，跟先被引用、後來才收回，存下來的字要一樣。</summary>
    [Fact]
    public void QuotingBeforeOrAfterTheRecallEndsUpWithTheSameText()
    {
        var (service, db) = Build(nameof(QuotingBeforeOrAfterTheRecallEndsUpWithTheSameText));
        var original = service.SendMessage(RoomId, "user_a", Secret);
        var before = service.SendMessage(RoomId, "user_b", "收回前回的", original.Id);

        service.RecallMessage(original.Id, "user_a");
        var after = service.SendMessage(RoomId, "user_b", "收回後回的", original.Id);

        Assert.Equal(after.QuotedContent, db.ChatMessages.Single(x => x.Id == before.Id).QuotedContent);
        Assert.Equal(ChatService.RecalledQuoteText, after.QuotedContent);
    }

    /// <summary>沒有資料庫的本機模式走另一段程式，結果要一樣。</summary>
    [Fact]
    public void TheNoDatabaseModeBehavesTheSame()
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        var service = new ChatService(TestWorld.Storage(), new AppSettingsService(provider), provider);
        var original = service.SendMessage(RoomId, "user_a", Secret);
        var reply = service.SendMessage(RoomId, "user_b", "對方的回覆", original.Id);
        var other = service.SendMessage(RoomId, "user_b", "回自己", reply.Id);

        var recalled = service.RecallMessage(original.Id, "user_a");

        Assert.NotNull(recalled);
        Assert.True(recalled!.IsRecalled);
        var messages = service.GetMessages(RoomId);
        Assert.Equal(ChatService.RecalledQuoteText, messages.Single(m => m.Id == reply.Id).QuotedContent);
        Assert.Equal("對方的回覆", messages.Single(m => m.Id == other.Id).QuotedContent);
        Assert.DoesNotContain(messages, m => m.Content.Contains(Secret) || (m.QuotedContent ?? "").Contains(Secret));
    }

    private static (ChatService Service, AppDbContext Db) Build(string databaseName)
    {
        var db = TestWorld.Db(databaseName);
        db.Users.Add(TestWorld.User("user_a"));
        db.Users.Add(TestWorld.User("user_b"));
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();
        return (new ChatService(TestWorld.Storage(), new AppSettingsService(provider), provider), db);
    }
}
