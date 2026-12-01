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
using Domain = SameDaySocialApp.Domain;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 你們今天的共同點（S16）與樹洞寫作引導（S15）。
///
/// 共同點的硬限制：只能用卡片上已經顯示的資料與 sharedTags。這組測試特別證明
/// 對方的自我介紹、今日原文這類卡上的自由文字不會被拿去推論。
/// </summary>
public sealed class SharedPointsAndPromptsTests
{
    private static readonly User Me = new()
    {
        Id = "user_me",
        InterestTags = ["MOVIE", "爬山"],
        PersonalityTags = ["慢熟", "愛笑"],
        LocationArea = "台北市",
    };

    private static MatchResponse Card(
        List<string>? sharedTags = null,
        List<string>? interests = null,
        List<string>? personality = null,
        string? city = null,
        string bio = "",
        string summary = "",
        Domain.Enums.MatchType type = Domain.Enums.MatchType.TASK_COMPATIBLE)
        => new("match_1", "user_them", "對方", 80, type, sharedTags ?? [], "理由", "破冰", summary,
            Age: 28, City: city, Bio: bio, Interests: interests ?? [], Photos: [], PersonalityTags: personality ?? []);

    // ── 共同點 ──

    [Fact]
    public void SharedTagsAndCardFieldsBecomePlainSentences()
    {
        var card = Card(
            sharedTags: [nameof(EventType.WORK_STRESS), nameof(EmotionTag.TIRED), "RESPONSE_COMPATIBLE"],
            interests: ["MOVIE"]);

        var points = SharedPointsService.For(card, Me);

        Assert.Equal(
        [
            "你們今天都提到工作壓力的事",
            "今天都有點累",
            "你們想被回應的方式剛好接得上",
            "都喜歡影視",
        ], points.Select(x => x.Text));
        Assert.All(points, x => Assert.DoesNotContain("%", x.Text));
    }

    /// <summary>
    /// 卡片上方那句配對理由已經講的主題，清單不再重複（PM 2026-12-01）：
    /// 同事件的卡不列「都提到工作壓力的事」，同情緒的不列「都有點累」，以此類推；其他點照常、仍最多 4 點。
    /// </summary>
    [Theory]
    [InlineData(Domain.Enums.MatchType.SAME_EVENT, "event")]
    [InlineData(Domain.Enums.MatchType.SAME_EMOTION, "emotion")]
    [InlineData(Domain.Enums.MatchType.COMPLEMENTARY, "response")]
    [InlineData(Domain.Enums.MatchType.SAME_INTEREST, "interest")]
    public void ThePointTheReasonAlreadySaysIsNotRepeated(Domain.Enums.MatchType type, string kind)
    {
        var card = Card(
            sharedTags: [nameof(EventType.WORK_STRESS), nameof(EmotionTag.TIRED), "RESPONSE_COMPATIBLE"],
            interests: ["MOVIE"],
            city: "台北市",
            type: type);

        var points = SharedPointsService.For(card, Me);

        Assert.DoesNotContain(points, x => x.Kind == kind);
        Assert.Equal(4, points.Count);
    }

    [Fact]
    public void AtMostFourPoints()
    {
        var card = Card(
            sharedTags: [nameof(EventType.FAMILY), nameof(EmotionTag.SAD), "RESPONSE_COMPATIBLE", "FAIRNESS"],
            interests: ["MOVIE"],
            personality: ["慢熟"],
            city: "台北市");

        Assert.Equal(SharedPointsService.MaxPoints, SharedPointsService.For(card, Me).Count);
    }

    /// <summary>
    /// 卡上的自由文字（自我介紹、今日摘要）裡就算寫著跟我一樣的興趣，也不會變成共同點：
    /// 那是從文字推論，不是卡片上兩邊都勾的東西。
    /// </summary>
    [Fact]
    public void FreeTextOnTheCardIsNeverMinedForPoints()
    {
        var card = Card(bio: "我也超愛爬山跟看電影，個性慢熟愛笑，住台北市", summary: "今天工作好累");

        Assert.Empty(SharedPointsService.For(card, Me));
    }

    /// <summary>「說不上來」不是一件共同的事。</summary>
    [Fact]
    public void ARandomEventIsNotAPoint()
    {
        Assert.Empty(SharedPointsService.For(Card(sharedTags: [nameof(EventType.RANDOM)]), Me));
    }

    [Fact]
    public void CardInterestsPersonalityAndCityAreComparedWithMine()
    {
        var points = SharedPointsService.For(Card(interests: ["爬山", "MOVIE"], personality: ["愛笑"], city: "台北市"), Me);

        Assert.Contains(points, x => x is { Kind: "interest", Text: "都喜歡爬山、影視" });
        Assert.Contains(points, x => x is { Kind: "personality", Text: "個性上都愛笑" });
        Assert.Contains(points, x => x is { Kind: "city", Text: "都在台北市" });
    }

    [Fact]
    public void ADifferentCityOrNoOverlapGivesNothing()
    {
        Assert.Empty(SharedPointsService.For(Card(interests: ["釣魚"], personality: ["外向"], city: "高雄市"), Me));
    }

    /// <summary>沒帶共同點（免費、開關關閉）時，欄位不會出現在 JSON：不是靠前端藏。</summary>
    [Fact]
    public void WithoutPlusTheFieldIsAbsentFromTheJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var free = JsonSerializer.Serialize(Card(), options);
        var plus = JsonSerializer.Serialize(Card() with { SharedPoints = [new("city", "都在台北市")] }, options);

        Assert.DoesNotContain("sharedPoints", free);
        Assert.Contains("sharedPoints", plus);
    }

    // ── 寫作引導 ──

    [Fact]
    public async Task PlusGetsThePromptsAndFreeGetsAnEmptyListNotAnError()
    {
        var (controller, billing) = PromptsController(nameof(PlusGetsThePromptsAndFreeGetsAnEmptyListNotAnError));

        var free = Assert.IsType<ApiResponse<IReadOnlyList<WritingPrompts.Prompt>>>(controller.Get().Value);
        Assert.Empty(free.Data!);

        await billing.RedeemAsync("user_me", BillingCatalog.PlusMonthly, "fake:success:1");
        var plus = Assert.IsType<ApiResponse<IReadOnlyList<WritingPrompts.Prompt>>>(controller.Get().Value);
        Assert.Equal(WritingPrompts.All.Count, plus.Data!.Count);
    }

    [Fact]
    public void PromptsAreOpeningsNotFinishedSentences()
    {
        Assert.All(WritingPrompts.All, prompt =>
        {
            Assert.False(prompt.Text.EndsWith('。'));
            Assert.True(prompt.Text.Length <= 20);
        });
        Assert.Equal(WritingPrompts.All.Count, WritingPrompts.All.Select(x => x.Id).Distinct().Count());
        Assert.Contains(WritingPrompts.All, x => x.Text == "這週最累的一刻");
        Assert.Contains(WritingPrompts.All, x => x.Text == "想對誰說但說不出口的話");
        Assert.Equal(11, WritingPrompts.All.Count); // 企劃 2026-11-29 定稿
        Assert.Equal(5, WritingPrompts.All.Select(x => x.Group).Distinct().Count());
        Assert.DoesNotContain(WritingPrompts.All, x => x.Text.Contains("重播"));
    }

    private static (WritingPromptsController Controller, BillingService Billing) PromptsController(string databaseName)
    {
        var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
        db.Users.Add(TestWorld.User("user_me"));
        db.SaveChanges();
        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();
        var storage = TestWorld.Storage();
        var billing = new BillingService(provider, storage, new FakePurchaseVerifier(), BillingCatalog.Default,
            TimeProvider.System, Options.Create(new PaidOptionsOptions { Enabled = true }));
        var entitlements = new EntitlementService(provider, storage, billing, BillingCatalog.Default, TimeProvider.System);

        var controller = new WritingPromptsController(entitlements)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user_me")], "test")),
                },
            },
        };
        return (controller, billing);
    }
}
