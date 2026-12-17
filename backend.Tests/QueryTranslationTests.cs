using Microsoft.EntityFrameworkCore;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 把查詢交給真的 PostgreSQL 驅動翻成 SQL，確認翻得出來。
///
/// 為什麼需要：其他測試用的是記憶體資料庫，它什麼 LINQ 都跑得動——
/// 群組之後再 join、子查詢裡的 Any、陣列欄位的投影，在那邊全部會過。
/// 真的資料庫不一定：翻不出來的查詢要到線上第一次被打到才會丟例外，
/// 而配對牌堆是開 App 之後的第一個請求。
///
/// 這裡不連線。ToQueryString 只做「LINQ → SQL」這一步，連線字串是假的也沒關係。
/// 所以它驗的是翻不翻得出來、翻成什麼樣子，不是跑起來快不快。
/// </summary>
public sealed class QueryTranslationTests
{
    private static AppDbContext Postgres()
        => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_only;Username=nobody")
            .Options);

    /// <summary>
    /// 候選池：暫停、已表態、封鎖都要是資料庫裡的 NOT EXISTS，而且只拿算分用的欄位——
    /// 照片網址陣列與自我介紹不能出現在這句裡，那正是這次要省掉的東西。
    /// </summary>
    [Fact]
    public void TheCandidatePoolIsFilteredAndTrimmedByTheDatabase()
    {
        using var db = Postgres();

        var sql = MatchService.CandidateQuery(db, "user_me", "女", DateTimeOffset.UtcNow.AddDays(-30))
            .ToQueryString();

        Assert.Equal(3, Count(sql, "NOT EXISTS"));
        Assert.Contains("user_settings", sql);
        Assert.Contains("matches", sql);
        Assert.Contains("user_blocks", sql);
        Assert.Contains("gender", sql);
        Assert.DoesNotContain("photo_data_urls", sql);
        Assert.DoesNotContain("bio", sql);
        Assert.DoesNotContain("nickname", sql);
    }

    /// <summary>沒指定性別時不該多一個性別條件。</summary>
    [Fact]
    public void TheCandidatePoolHasNoGenderFilterWhenNoneWasStated()
    {
        using var db = Postgres();

        var sql = MatchService.CandidateQuery(db, "user_me", null, DateTimeOffset.UtcNow.AddDays(-30))
            .ToQueryString();

        Assert.DoesNotContain("gender\" =", sql);
        Assert.Equal(3, Count(sql, "NOT EXISTS"));
    }

    /// <summary>每個人最新的一筆今日：挑哪一筆要由資料庫做（GROUP BY ＋ max），不是整張表讀回來。</summary>
    [Fact]
    public void TheLatestEntryPerPersonIsPickedByTheDatabase()
    {
        using var db = Postgres();

        var sql = MatchService.LatestEntriesQuery(db).ToQueryString();

        Assert.Contains("GROUP BY", sql);
        Assert.Contains("max(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("JOIN", sql);
        Assert.Contains("PRIVATE", sql);
    }

    /// <summary>
    /// 樹洞列表的摘要模式：回應的內文、圖片、語音都不該出現在這句 SQL 裡——
    /// 省掉的就是它們。完整模式則要照舊全部拿。
    /// </summary>
    [Fact]
    public void TheWallSummaryDoesNotFetchReplyContent()
    {
        using var db = Postgres();

        var summary = RantService.WallRepliesQuery(db, ["rant_a", "rant_b"], summaryOnly: true).ToQueryString();
        var full = RantService.WallRepliesQuery(db, ["rant_a", "rant_b"], summaryOnly: false).ToQueryString();

        Assert.DoesNotContain("content", summary);
        Assert.DoesNotContain("image_data_url", summary);
        Assert.DoesNotContain("audio_data_url", summary);
        Assert.Contains("parent_reply_id", summary);
        Assert.Contains("hidden_at", summary);
        Assert.Contains("deleted_at", summary);
        Assert.Contains("content", full);
    }

    /// <summary>
    /// 互動端點開頭的守門：貼文與作者的帳號狀態要是同一句（LEFT JOIN），
    /// 不是先讀貼文、再拿作者去問第二趟。
    /// </summary>
    [Fact]
    public void ThePostGateIsOneQuery()
    {
        using var db = Postgres();

        var sql = RantService.PostAccessQuery(db, "rant_a").ToQueryString();

        Assert.Contains("LEFT JOIN", sql);
        Assert.Contains("rant_posts", sql);
        Assert.Contains("users", sql);
        Assert.Contains("suspended_until", sql);
        Assert.DoesNotContain("content", sql);
    }

    /// <summary>
    /// 送訊息前的那幾關要是「一句」SQL：成員連同帳號狀態、房間到期、檢舉成立，
    /// 一起回來。翻成兩句以上就白併了——後端到資料庫一趟 50–75 毫秒。
    /// </summary>
    [Fact]
    public void TheSendGateIsASingleStatement()
    {
        using var db = Postgres();

        var sql = ChatService.SendGateQuery(db, "chat_ours", "user_me").ToQueryString();

        Assert.Equal(1, Count(sql, "FROM chat_room_users"));
        Assert.Contains("LEFT JOIN users", sql);
        Assert.Contains("chat_rooms", sql);
        Assert.Contains("expired_at", sql);
        Assert.Contains("reports", sql);
        Assert.Contains("SELF_HARM", sql);
        Assert.Contains("RESOLVED", sql);
        Assert.Equal(2, Count(sql, "EXISTS"));
        // 只拿判斷用的欄位：帳號那一側是狀態與停權期限，不是整列使用者資料
        Assert.DoesNotContain("photo_data_urls", sql);
        Assert.DoesNotContain("nickname", sql);
    }

    /// <summary>引用：訊息與發話者現在的名字同一句拿，而且限定在這間房。</summary>
    [Fact]
    public void TheQuotedMessageAndItsSenderNameComeTogether()
    {
        using var db = Postgres();

        var sql = ChatService.QuoteQuery(db, "chat_ours", "message_peer").ToQueryString();

        Assert.Contains("FROM chat_messages", sql);
        Assert.Contains("LEFT JOIN users", sql);
        Assert.Contains("chat_room_id", sql);
        Assert.Contains("nickname", sql);
        Assert.DoesNotContain("photo_data_urls", sql);
    }

    /// <summary>
    /// 即時推播決定要不要送之前問的那幾句（見 InstantPush.cs）。
    ///
    /// 這條路在推播接通之前沒有任何真實流量，翻不出來的話要到第一則訊息才會知道，
    /// 而且是在背景工作裡悄悄失敗。每一句都只該碰自己那張表、只拿判斷用的欄位。
    /// </summary>
    [Fact]
    public void TheInstantPushChecksAllTranslateAndStayNarrow()
    {
        using var db = Postgres();

        var tokens = InstantPushDispatcher.TokensQuery(db, "user_bob").ToQueryString();
        Assert.Contains("SELECT DISTINCT", tokens);
        Assert.Contains("device_tokens", tokens);

        var switches = InstantPushDispatcher.SwitchesQuery(db, "user_bob").ToQueryString();
        Assert.Contains("user_settings", switches);
        Assert.Contains("notify_message", switches);
        Assert.Contains("notify_match", switches);

        var marker = InstantPushDispatcher.ReadMarkerQuery(db, "chat_ours", "user_bob").ToQueryString();
        Assert.Contains("chat_room_users", marker);
        Assert.Contains("last_read_at", marker);

        var preference = InstantPushDispatcher.RoomPreferenceQuery(db, "chat_ours", "user_bob").ToQueryString();
        Assert.Contains("chat_member_settings", preference);
        Assert.Contains("muted", preference);

        var report = InstantPushDispatcher.UpheldReportQuery(db, "user_bob", "user_ann").ToQueryString();
        Assert.Contains("reports", report);
        Assert.Contains("reporter_id", report);
        Assert.Contains("reported_user_id", report);

        // 為了一個暱稱不該把整列使用者資料搬過來
        var nickname = InstantPushDispatcher.NicknameQuery(db, "user_ann").ToQueryString();
        Assert.Contains("nickname", nickname);
        Assert.DoesNotContain("photo_data_urls", nickname);
        Assert.DoesNotContain("bio", nickname);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal);
             at >= 0;
             at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
