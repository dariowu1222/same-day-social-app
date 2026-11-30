using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 外觀商店與樹洞分身造型（UI 規格 S17、S18、4.5）。
/// 價格：主題每款 NT$60、分身造型整批 NT$90 不拆賣。單次購買永久有效、不受訂閱影響、同一款不能重複買。
/// </summary>
public sealed class StoreTests
{
    private const string Me = "user_me";
    private const string Other = "user_other";

    [Fact]
    public void FreeItemsComeFirstAndEveryoneOwnsThem()
    {
        var world = World.Create(nameof(FreeItemsComeFirstAndEveryoneOwnsThem));

        var themes = world.Appearance.Items(Me, AppearanceTypes.Theme)!;

        Assert.Equal("theme_default", themes.First().Id);
        Assert.All(themes.Where(x => x.Price == null), x => Assert.True(x.Owned));
        Assert.All(themes.Where(x => x.Price != null), x =>
        {
            Assert.False(x.Owned);
            Assert.Equal(60, x.Price);
        });
        Assert.True(themes.Single(x => x.Id == "theme_default").Equipped); // 沒選過＝第一個免費款
    }

    /// <summary>基本的 4 款免費，加上第一批同時上架的 2 款免費（PM 定案：每批都要加 2 款免費款）。</summary>
    [Fact]
    public void FreeAvatarStylesGrowWithEachBatchAndPaidOnesSellAsABatch()
    {
        var world = World.Create(nameof(FreeAvatarStylesGrowWithEachBatchAndPaidOnesSellAsABatch));

        var styles = world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!;

        // 素面＋起始 4 款＋第一批同時上架的 2 款（直紋、角月）
        Assert.Equal(7, styles.Count(x => x.Price == null));
        Assert.Equal(4, styles.Count(x => x.Price == 90)); // 波紋、葉脈、格紋、半月
        var batch = styles.Where(x => x.ProductId == AppearanceCatalog.AvatarBatch1).ToList();
        Assert.InRange(batch.Count, 4, 6);
        Assert.All(batch, x => Assert.Equal(90, x.Price)); // 整批的價格，不是每款
        Assert.Equal(90, BillingCatalog.Default.Find(AppearanceCatalog.AvatarBatch1)!.PriceTwd);
    }

    [Fact]
    public async Task BuyingABatchUnlocksEveryStyleInItAndItCannotBeBoughtTwice()
    {
        var world = World.Create(nameof(BuyingABatchUnlocksEveryStyleInItAndItCannotBeBoughtTwice));

        Assert.True((await world.Billing.RedeemAsync(Me, AppearanceCatalog.AvatarBatch1, "fake:success:1")).Ok);
        var again = await world.Billing.RedeemAsync(Me, AppearanceCatalog.AvatarBatch1, "fake:success:2");

        Assert.Equal(RedeemError.AlreadyOwned, again.Error);
        Assert.All(world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!, x => Assert.True(x.Owned));
        Assert.False(world.Entitlements.For(Me).PlusActive); // 單次購買跟訂閱無關
    }

    [Fact]
    public async Task YouCanOnlyEquipWhatYouOwn()
    {
        var world = World.Create(nameof(YouCanOnlyEquipWhatYouOwn));

        Assert.Equal(EquipError.NotOwned, world.Appearance.Equip(Me, AppearanceTypes.Theme, "theme_dusk"));
        Assert.Equal(EquipError.UnknownItem, world.Appearance.Equip(Me, AppearanceTypes.Theme, "theme_nope"));
        Assert.Equal(EquipError.UnknownItem, world.Appearance.Equip(Me, AppearanceTypes.Firefly, "theme_default")); // 類別不符

        await world.Billing.RedeemAsync(Me, "theme_dusk", "fake:success:1");
        Assert.Equal(EquipError.None, world.Appearance.Equip(Me, AppearanceTypes.Theme, "theme_dusk"));
        Assert.True(world.Appearance.Items(Me, AppearanceTypes.Theme)!.Single(x => x.Id == "theme_dusk").Equipped);
    }

    /// <summary>退款之後，套用中的付費款退回預設款——讀的時候檢查，不靠排程。</summary>
    [Fact]
    public async Task ARefundFallsBackToTheDefault()
    {
        var world = World.Create(nameof(ARefundFallsBackToTheDefault));
        await world.Billing.RedeemAsync(Me, AppearanceCatalog.AvatarBatch1, "fake:success:1");
        world.Appearance.Equip(Me, AppearanceTypes.AvatarStyle, "avatar_b1_wave");
        Assert.Equal("avatar_b1_wave", world.Appearance.AvatarStylesOf([Me])[Me]);

        world.Billing.MarkRefunded("fake:success:1");

        Assert.Empty(world.Appearance.AvatarStylesOf([Me]));
        Assert.True(world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!.Single(x => x.Id == "avatar_plain").Equipped);
    }

    /// <summary>樹洞上顯示的造型：一次查一批作者；用預設款的人不帶欄位。</summary>
    [Fact]
    public void PostsAndRepliesCarryTheirAuthorsStyle()
    {
        var world = World.Create(nameof(PostsAndRepliesCarryTheirAuthorsStyle));
        world.Appearance.Equip(Other, AppearanceTypes.AvatarStyle, "avatar_dots"); // 免費款也算有選
        var post = new RantPost
        {
            Id = "rant_1",
            UserId = Me,
            Replies = [new RantReply { Id = "reply_1", UserId = Other }],
        };

        RantAppearanceResultFilter.Apply([post], world.Appearance);

        Assert.Null(post.AvatarStyle); // 我用預設款
        Assert.Equal("avatar_dots", post.Replies[0].AvatarStyle);
    }

    [Fact]
    public void AnUnknownTypeIsRejected()
    {
        var world = World.Create(nameof(AnUnknownTypeIsRejected));

        Assert.Null(world.Appearance.Items(Me, "wallpaper"));
    }

    /// <summary>訂閱的購買端點不收外觀商品：外觀要走商店。</summary>
    [Fact]
    public async Task ThePlusPurchaseEndpointRefusesAppearanceItems()
    {
        var world = World.Create(nameof(ThePlusPurchaseEndpointRefusesAppearanceItems));
        var controller = new PlusController(BillingCatalog.Default, world.Billing, world.Entitlements)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Me)], "test")),
                },
            },
        };

        var result = await controller.Purchase(new PlusPurchaseRequest("theme_dusk", "fake:success:1"), default);

        Assert.IsType<NotFoundObjectResult>(result.Result);
        Assert.Empty(world.Db.Purchases);
    }

    [Fact]
    public void EveryPaidItemHasAProductAndNoProductIsOrphaned()
    {
        var productIds = AppearanceCatalog.Items.Where(x => x.ProductId != null).Select(x => x.ProductId!).Distinct();
        Assert.All(productIds, id => Assert.Equal(ProductKind.OneTime, BillingCatalog.Default.Find(id)!.Kind));
        Assert.All(AppearanceTypes.All, type =>
            Assert.Contains(AppearanceCatalog.Items, x => x.Type == type && x.ProductId == null)); // 每類都有免費款
        Assert.Equal(AppearanceCatalog.Items.Count, AppearanceCatalog.Items.Select(x => x.Id).Distinct().Count());
    }

    // ── 分身造型付費批的時間表（PM 定案）──

    /// <summary>還沒開賣：付費批與同時上架的免費款都還看不到，也買不到。</summary>
    [Fact]
    public void BeforeLaunchTheBatchIsNotThere()
    {
        var world = World.Create(nameof(BeforeLaunchTheBatchIsNotThere), launched: false);

        var styles = world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!;

        // 開賣前只有素面＋起始 4 款（圓點、斜紋、同心圓、雙圓）
        Assert.Equal(["avatar_plain", "avatar_dots", "avatar_diagonal", "avatar_rings", "avatar_twin"], styles.Select(x => x.Id));
        Assert.False(world.Appearance.IsOnSale(AppearanceCatalog.AvatarBatch1));
    }

    /// <summary>購買前要看得到具體的轉免費日期。</summary>
    [Fact]
    public void ThePaidBatchShowsTheDayItBecomesFree()
    {
        var world = World.Create(nameof(ThePaidBatchShowsTheDayItBecomesFree));

        var wave = world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!.Single(x => x.Id == "avatar_b1_wave");

        Assert.True(wave.OnSale);
        Assert.Equal(Launch.AddMonths(3), wave.FreeFrom);
        Assert.Equal(Launch.AddMonths(3).AddDays(-14), wave.SaleEndsAt);
    }

    /// <summary>
    /// 同一批上架的免費款也帶批次代號，前端拿來標「新」——新不等於付費（UI 規格 S18）。
    /// 那一批轉免費之後就不再是新款，批次代號拿掉。
    /// </summary>
    [Fact]
    public void TheBatchsFreeStylesAreMarkedNewUntilTheBatchTurnsFree()
    {
        var world = World.Create(nameof(TheBatchsFreeStylesAreMarkedNewUntilTheBatchTurnsFree));
        string?[] BatchOf(params string[] ids)
            => ids.Select(id => world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!.Single(x => x.Id == id).Batch).ToArray();

        Assert.All(BatchOf("avatar_b1_free_vline", "avatar_b1_free_corner", "avatar_b1_wave"),
            batch => Assert.Equal(AppearanceCatalog.AvatarBatch1, batch));
        Assert.All(BatchOf("avatar_dots", "avatar_plain"), Assert.Null);

        world.Clock.Set(Launch.AddMonths(3));
        Assert.All(BatchOf("avatar_b1_free_vline", "avatar_b1_wave"), Assert.Null);
    }

    /// <summary>轉免費前 14 天停售：還是付費款，但買不到了。</summary>
    [Fact]
    public void SalesStopFourteenDaysBeforeItBecomesFree()
    {
        var world = World.Create(nameof(SalesStopFourteenDaysBeforeItBecomesFree));

        world.Clock.Set(Launch.AddMonths(3).AddDays(-15));
        Assert.True(world.Appearance.IsOnSale(AppearanceCatalog.AvatarBatch1));

        world.Clock.Set(Launch.AddMonths(3).AddDays(-14));
        Assert.False(world.Appearance.IsOnSale(AppearanceCatalog.AvatarBatch1));
        var wave = world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!.Single(x => x.Id == "avatar_b1_wave");
        Assert.Equal(90, wave.Price);
        Assert.False(wave.OnSale);
        Assert.False(wave.Owned);
    }

    /// <summary>上架滿 3 個月：整批變成免費款，人人都能用，不再有價格。</summary>
    [Fact]
    public void AfterThreeMonthsTheBatchIsFreeForEveryone()
    {
        var world = World.Create(nameof(AfterThreeMonthsTheBatchIsFreeForEveryone));

        world.Clock.Set(Launch.AddMonths(3));

        var styles = world.Appearance.Items(Me, AppearanceTypes.AvatarStyle)!;
        Assert.All(styles, x =>
        {
            Assert.Null(x.Price);
            Assert.True(x.Owned);
            Assert.Null(x.FreeFrom);
        });
        Assert.False(world.Appearance.IsOnSale(AppearanceCatalog.AvatarBatch1));
        Assert.Equal(EquipError.None, world.Appearance.Equip(Me, AppearanceTypes.AvatarStyle, "avatar_b1_wave"));
    }

    private static readonly DateTimeOffset Launch = new(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));

    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public void Set(DateTimeOffset at) => now = at;
    }

    private sealed class World
    {
        public required AppDbContext Db { get; init; }
        public required BillingService Billing { get; init; }
        public required EntitlementService Entitlements { get; init; }
        public required AppearanceService Appearance { get; init; }
        public required MovableClock Clock { get; init; }

        public static World Create(string databaseName, bool launched = true)
        {
            var db = TestWorld.Db($"{databaseName}_{Guid.NewGuid():N}");
            db.Users.AddRange(TestWorld.User(Me), TestWorld.User(Other));
            db.SaveChanges();

            var services = new ServiceCollection();
            services.AddSingleton(db);
            var provider = services.BuildServiceProvider();
            var storage = TestWorld.Storage();
            // launched = false＝還沒開賣（開賣日沒設）
            DateTimeOffset? launch = launched ? Launch : null;
            var clock = new MovableClock(Launch.AddDays(1));
            var options = Options.Create(new PaidOptionsOptions { Enabled = true, LaunchedAt = launch });
            var billing = new BillingService(provider, storage, new FakePurchaseVerifier(), BillingCatalog.Default, clock, options);
            var entitlements = new EntitlementService(provider, storage, billing, BillingCatalog.Default, clock);

            return new World
            {
                Db = db,
                Billing = billing,
                Entitlements = entitlements,
                Clock = clock,
                Appearance = new AppearanceService(provider, storage, entitlements, BillingCatalog.Default, clock, options),
            };
        }
    }
}
