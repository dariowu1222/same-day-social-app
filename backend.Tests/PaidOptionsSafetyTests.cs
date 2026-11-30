using Microsoft.Extensions.Configuration;
using SameDaySocialApp.Application.Billing;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 假金流不可以碰到正式資料庫。
///
/// 背景：正式連線字串存在開發機的 User Secrets，同一個 repo 的每一個 worktree 都讀得到。
/// 這組測試證明兩件事：
///  1. 付費功能開著又用假金流時，連線字串指向遠端就拒絕啟動
///  2. paid-local 啟動設定用的那個命令列參數，真的蓋得過 User Secrets
/// </summary>
public sealed class PaidOptionsSafetyTests
{
    // 長得像正式環境的連線字串。主機名稱是假的，測試不會連線。
    private const string Remote =
        "Host=aws-0-ap-northeast-1.pooler.supabase.com;Port=5432;Database=postgres;Username=nobody;Password=x";

    private static PaidOptionsOptions FakeOn() => new() { Enabled = true, Provider = "Fake" };

    [Fact]
    public void FakePaymentsPointedAtARemoteDatabaseRefuseToStart()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => PaidOptionsSafety.EnsureFakePaymentsStayLocal(FakeOn(), Remote));

        Assert.Contains("假金流", error.Message);
        // 主機名稱不能出現在錯誤訊息裡：這段會進 log
        Assert.DoesNotContain("supabase", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void FileStorageModeIsFine(string? connectionString)
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(FakeOn(), connectionString);
    }

    [Theory]
    [InlineData("Host=localhost;Database=dev")]
    [InlineData("Host=127.0.0.1;Port=5433;Database=dev")]
    [InlineData("Host=::1;Database=dev")]
    [InlineData("Host=localhost:5432;Database=dev")]
    [InlineData("Host=LOCALHOST;Database=dev")]
    public void ALocalDatabaseIsFine(string connectionString)
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(FakeOn(), connectionString);
    }

    /// <summary>多台主機只要有一台在外面就擋：那一台就是會被寫進去的地方。</summary>
    [Fact]
    public void OneRemoteHostAmongSeveralIsEnoughToRefuse()
    {
        Assert.Throws<InvalidOperationException>(() => PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            FakeOn(), "Host=localhost,db.example.com;Database=dev"));
    }

    /// <summary>看不懂的連線字串不放行。</summary>
    [Fact]
    public void AnUnreadableConnectionStringIsTreatedAsRemote()
    {
        Assert.Throws<InvalidOperationException>(
            () => PaidOptionsSafety.EnsureFakePaymentsStayLocal(FakeOn(), "this is not a connection string"));
    }

    /// <summary>付費功能關著：跟 main 一樣，不做任何檢查。正式環境就是這個狀態。</summary>
    [Fact]
    public void WithThePaidFeatureOffNothingIsChecked()
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(new PaidOptionsOptions { Enabled = false }, Remote);
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(new ConfigurationBuilder().Build(), Remote);
    }

    /// <summary>之後接真的 Google Play 時，連正式資料庫是對的。</summary>
    [Fact]
    public void ARealPaymentProviderMayUseTheRealDatabase()
    {
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            new PaidOptionsOptions { Enabled = true, Provider = "GooglePlay" }, Remote);
    }

    [Fact]
    public void TheSettingsAreReadFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PaidOptions:Enabled"] = "true",
                ["PaidOptions:Provider"] = "fake",
            })
            .Build();

        Assert.Throws<InvalidOperationException>(
            () => PaidOptionsSafety.EnsureFakePaymentsStayLocal(configuration, Remote));
    }

    /// <summary>
    /// paid-local 啟動設定靠的是這一招：命令列上寫一個空的連線字串，
    /// 蓋掉 User Secrets 裡的正式連線字串。.NET 的設定來源越後面加的越優先，
    /// 而 WebApplication 的順序是 appsettings → User Secrets → 環境變數 → 命令列。
    /// 這裡照同樣順序組一次，確認空值真的會蓋過去、而不是被當成「沒寫」略過。
    /// </summary>
    [Fact]
    public void AnEmptyCommandLineValueOverridesTheUserSecretsConnectionString()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> // appsettings.Development.json
            {
                ["ConnectionStrings:DefaultConnection"] = "",
            })
            .AddInMemoryCollection(new Dictionary<string, string?> // User Secrets
            {
                ["ConnectionStrings:DefaultConnection"] = Remote,
            })
            .AddCommandLine(["--ConnectionStrings:DefaultConnection=", "--PaidOptions:Enabled=true"])
            .Build();

        Assert.Equal("", configuration.GetConnectionString("DefaultConnection"));
        PaidOptionsSafety.EnsureFakePaymentsStayLocal(configuration, configuration.GetConnectionString("DefaultConnection"));
    }

    /// <summary>反過來：忘了加那個參數，就會讀到正式連線字串——防護要在這時候擋下來。</summary>
    [Fact]
    public void ForgettingTheOverrideIsCaughtAtStartup()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = "" })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = Remote })
            .AddCommandLine(["--PaidOptions:Enabled=true"])
            .Build();

        Assert.Throws<InvalidOperationException>(() => PaidOptionsSafety.EnsureFakePaymentsStayLocal(
            configuration, configuration.GetConnectionString("DefaultConnection")));
    }
}
