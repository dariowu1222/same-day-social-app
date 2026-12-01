using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using SameDaySocialApp.Application.Billing;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 品管 2026-11-29 驗收第 0 步時補的三件事：
///  1. User Secrets 裡不只有資料庫：圖片儲存、寄信、OpenAI、推播的金鑰也都在，假金流模式下有任何一把就拒絕啟動
///  2. 檔案模式的資料夾可以設定，paid-local 寫到不受 git 追蹤的地方
///  3. 金流用白名單：只有明確列出的真實金流才算真的，打錯字一律當假金流
/// </summary>
public sealed class PaidLocalIsolationTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(x => x.Key, x => x.Value))
            .Build();

    private static readonly (string, string?)[] FakeOn =
    [
        ("PaidOptions:Enabled", "true"),
        ("PaidOptions:Provider", "Fake"),
    ];

    // ── 1. 會連到外部服務的金鑰 ──

    [Theory]
    [InlineData("Media:ServiceKey")]
    [InlineData("Smtp:Password")]
    [InlineData("Brevo:ApiKey")]
    [InlineData("Ai:ApiKey")]
    [InlineData("Push:FirebaseServiceAccountJsonBase64")]
    public void AnyOutboundSecretStopsFakePaymentsFromStarting(string key)
    {
        var configuration = Config([.. FakeOn, (key, "a-real-looking-secret-value")]);

        var error = Assert.Throws<InvalidOperationException>(
            () => PaidOptionsSafety.EnsureFakePaymentsStayLocal(configuration, connectionString: ""));

        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("a-real-looking-secret-value", error.Message); // 只印名稱，不印值
    }

    /// <summary>paid-local 腳本的樣子：全部清成空值 → 放行。</summary>
    [Fact]
    public void WithEverySecretClearedFakePaymentsStart()
    {
        var cleared = PaidOptionsSafety.OutboundSecretKeys.Select(key => (key, (string?)"")).ToArray();

        PaidOptionsSafety.EnsureFakePaymentsStayLocal(Config([.. FakeOn, .. cleared]), connectionString: "");
    }

    /// <summary>
    /// 照 WebApplication 的順序組設定：User Secrets 裡有值，命令列上清空 → 蓋得過去。
    /// 這就是 paid-local 腳本靠的那一招，換成金鑰也一樣有效。
    /// </summary>
    [Fact]
    public void TheScriptsEmptyValuesOverrideTheUserSecrets()
    {
        var secrets = PaidOptionsSafety.OutboundSecretKeys.ToDictionary(key => key, _ => (string?)"from-user-secrets");
        var commandLine = PaidOptionsSafety.OutboundSecretKeys.Select(key => $"--{key}=")
            .Concat(["--PaidOptions:Enabled=true", "--ConnectionStrings:DefaultConnection="])
            .ToArray();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(secrets)
            .AddCommandLine(commandLine)
            .Build();

        PaidOptionsSafety.EnsureFakePaymentsStayLocal(configuration, configuration.GetConnectionString("DefaultConnection"));
        Assert.All(PaidOptionsSafety.OutboundSecretKeys, key => Assert.Equal("", configuration[key]));
    }

    [Fact]
    public void WithThePaidFeatureOffTheSecretsAreNotChecked()
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            Config(("PaidOptions:Enabled", "false"), ("Ai:ApiKey", "real")), connectionString: "");
    }

    [Fact]
    public void ARealProviderMayUseTheRealServices()
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            Config(("PaidOptions:Enabled", "true"), ("PaidOptions:Provider", "GooglePlay"), ("Ai:ApiKey", "real")),
            connectionString: "");
    }

    // ── 3. 白名單 ──

    [Theory]
    [InlineData("Fake")]
    [InlineData("Fakee")]   // 打錯字
    [InlineData("fake")]
    [InlineData("")]
    [InlineData("Google Play")] // 不是白名單上的拼法
    public void AnythingNotOnTheRealListIsTreatedAsFake(string provider)
    {
        Assert.True(new PaidOptionsOptions { Provider = provider }.UsesFakePayments);
        Assert.Throws<InvalidOperationException>(() => PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            new PaidOptionsOptions { Enabled = true, Provider = provider },
            "Host=db.example.com;Database=postgres"));
    }

    [Theory]
    [InlineData("GooglePlay")]
    [InlineData("googleplay")]
    public void OnlyTheListedProviderIsReal(string provider)
    {
        Assert.False(new PaidOptionsOptions { Provider = provider }.UsesFakePayments);
    }

    // ── 假金流驗證者只在假金流設定下 ──

    /// <summary>
    /// 設定改成真金流、真的驗證者卻還沒接上時，假憑證不能開通任何東西（PM 定案，合併回 main 前的必修項）。
    /// </summary>
    [Theory]
    [InlineData("GooglePlay")]
    [InlineData("googleplay")]
    public async Task ARealProviderWithoutARealVerifierRejectsEveryPurchase(string provider)
    {
        var verifier = PurchaseVerifiers.For(new PaidOptionsOptions { Enabled = true, Provider = provider });

        var result = await verifier.VerifyAsync(BillingCatalog.PlusMonthly, "fake:success:abc", default);

        Assert.IsType<RejectingPurchaseVerifier>(verifier);
        Assert.Equal(VerificationOutcome.Failed, result.Outcome);
    }

    [Theory]
    [InlineData("Fake")]
    [InlineData("Fakee")] // 打錯字也還是假金流：拿到的是假驗證者，而防護保證它只能寫進本機
    public void FakeSettingsGetTheFakeVerifier(string provider)
    {
        Assert.IsType<FakePurchaseVerifier>(PurchaseVerifiers.For(new PaidOptionsOptions { Provider = provider }));
    }

    // ── 2. 檔案模式的資料夾 ──

    [Fact]
    public void FileStorageDefaultsToTheDataFolder()
    {
        var environment = new Environment();

        var storage = new JsonStorageService(environment);

        Assert.Equal(Path.Combine(environment.ContentRootPath, "Data"), storage.DataPath);
    }

    [Fact]
    public void FileStorageCanBePointedAtAnUntrackedFolder()
    {
        var environment = new Environment();
        var configuration = Config((JsonStorageService.DataPathKey, "Data.paid-local"));

        var storage = new JsonStorageService(environment, configuration);
        storage.InsertOne("purchases", new { Id = "p1" });

        Assert.Equal(Path.Combine(environment.ContentRootPath, "Data.paid-local"), storage.DataPath);
        Assert.True(File.Exists(Path.Combine(environment.ContentRootPath, "Data.paid-local", "purchases.json")));
        Assert.False(Directory.Exists(Path.Combine(environment.ContentRootPath, "Data")));
    }

    /// <summary>
    /// [JsonIgnore] 是「不往 API 送」，檔案模式的存檔要留著：以前樹洞貼文的作者 id 存不進檔案，
    /// 列表把作者不在的貼文濾掉，檔案模式的樹洞牆永遠是空的（2026-12-01 截圖時查到）。
    /// API 的序列化不受影響，作者 id 照樣不往外送。
    /// </summary>
    [Fact]
    public void FileStorageKeepsFieldsTheApiHides()
    {
        var storage = new JsonStorageService(new Environment());
        var post = new SameDaySocialApp.Domain.Entities.RantPost
        {
            Id = "rant_1",
            UserId = "user_author",
            IsHidden = true,
            Replies = [new SameDaySocialApp.Domain.Entities.RantReply { Id = "reply_1", UserId = "user_replier" }],
        };

        storage.InsertOne("rantPosts", post);
        var back = Assert.Single(storage.ReadCollection<SameDaySocialApp.Domain.Entities.RantPost>("rantPosts"));

        Assert.Equal("user_author", back.UserId);
        Assert.True(back.IsHidden);
        Assert.Equal("user_replier", back.Replies[0].UserId);

        var api = System.Text.Json.JsonSerializer.Serialize(post, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.DoesNotContain("user_author", api);
        Assert.DoesNotContain("user_replier", api);
    }

    private sealed class Environment : IWebHostEnvironment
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
