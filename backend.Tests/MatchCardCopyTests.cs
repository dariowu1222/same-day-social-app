using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using Xunit;
// System.IO 也有一個 MatchType（隱含 using 帶進來的），這裡要的是配對類型。
using MatchType = SameDaySocialApp.Domain.Enums.MatchType;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 配對卡上「為什麼是這個人」和破冰問題的文字。
///
/// 2026-12-17 實測時，一批 9 張卡裡有 7 張寫著「要不要先一起完成一個小任務？」。
/// 任務功能早就下架了，App 裡沒有任何入口——卡片在邀使用者做一件做不到的事。
/// 那句話是兩個 switch 的預設分支，所以沒有自己句子的組合全部會掉進去。
///
/// 這裡不釘死每一句的內容（文案會再改），只守住兩件事：
/// 每一種組合都有話可說，而且沒有一句提到已經不存在的功能。
/// </summary>
public sealed class MatchCardCopyTests
{
    public static TheoryData<MatchType, EventType?> EveryCombination()
    {
        var data = new TheoryData<MatchType, EventType?>();
        foreach (var type in Enum.GetValues<MatchType>())
        {
            // null：自己今天還沒發今日（SAME_EVENT 以外的類型都可能發生）
            data.Add(type, null);
            foreach (var eventType in Enum.GetValues<EventType>()) data.Add(type, eventType);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public void TheReasonNeverMentionsTheRemovedTasksFeature(MatchType type, EventType? eventType)
    {
        var reason = MatchService.BuildReason(EntryWith(eventType), type);

        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.DoesNotContain("任務", reason);
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public void TheIcebreakerNeverMentionsTheRemovedTasksFeature(MatchType type, EventType? eventType)
    {
        var icebreaker = MatchService.BuildIcebreaker(EntryWith(eventType), type);

        Assert.False(string.IsNullOrWhiteSpace(icebreaker));
        Assert.DoesNotContain("任務", icebreaker);
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public void NeitherLineEndsWithAFullStop(MatchType type, EventType? eventType)
    {
        // 畫面文字每行結尾不放句號（問號可以）。
        var entry = EntryWith(eventType);

        Assert.False(MatchService.BuildReason(entry, type).EndsWith('。'));
        Assert.False(MatchService.BuildIcebreaker(entry, type).EndsWith('。'));
    }

    [Fact]
    public void WhenNothingLinesUpTheReasonSaysSo()
    {
        // TASK_COMPATIBLE 是「事件、興趣、回應方式、情緒都沒對上」的那一類。
        // 理由要照實說，不能套一句聽起來很合的話。
        var reason = MatchService.BuildReason(EntryWith(EventType.FAMILY), MatchType.TASK_COMPATIBLE);

        Assert.Contains("不太一樣", reason);
    }

    private static TodayEntry? EntryWith(EventType? eventType) =>
        eventType == null ? null : new TodayEntry { Id = "entry_1", UserId = "user_1", EventType = eventType.Value };
}
