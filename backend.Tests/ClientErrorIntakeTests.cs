using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Infrastructure.Security;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 前端錯誤回報的收件處。
///
/// 這是一個不用登入就能打的端點，送進來的每個字都當成不可信：
/// 不能讓它偽造紀錄、不能讓它把個人資料留在紀錄裡、不能讓它把紀錄灌爆。
/// </summary>
public sealed class ClientErrorIntakeTests
{
    private const string AndroidWebView =
        "Mozilla/5.0 (Linux; Android 13; Pixel 7 Build/TQ3A.230805.001; wv) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Version/4.0 Chrome/124.0.6367.82 Mobile Safari/537.36";

    private const string IPhoneSafari =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
        "Version/17.4 Mobile/15E148 Safari/604.1";

    private static ClientErrorReport ChromeReport() => new()
    {
        Kind = "error",
        Name = "TypeError",
        Message = "Cannot read properties of undefined (reading 'nickname')",
        Stack = "TypeError: Cannot read properties of undefined (reading 'nickname')\n" +
                "    at xe (https://localhost/assets/index-BkJ3a9.js:40:1234567)\n" +
                "    at async Promise.all (index 0)\n" +
                "    at https://localhost/assets/ChatPage-D8s1.js:2:99",
        Route = "/chat",
        AppVersion = "1.0.9",
        Build = "12",
        Platform = "android",
    };

    // ── 正常的回報 ──

    [Fact]
    public void AChromeReportKeepsWhatHelpsDebugging()
    {
        var entry = ClientErrorIntake.Sanitize(ChromeReport(), AndroidWebView)!;

        Assert.Equal("error", entry.Kind);
        Assert.Equal("TypeError", entry.Name);
        Assert.Equal("Cannot read properties of undefined (reading 'nickname')", entry.Message);
        Assert.Equal("/chat", entry.Route);
        Assert.Equal("1.0.9", entry.AppVersion);
        Assert.Equal("12", entry.Build);
        Assert.Equal("android", entry.Platform);
        Assert.Equal("Android 13 Chrome 124", entry.Device);

        // 第一行（把訊息再寫一次）不重複；網址只留檔名與位置，位置的數字不遮
        Assert.Equal(
            "at xe (index-BkJ3a9.js:40:1234567) | at async Promise.all (index 0) | at ChatPage-D8s1.js:2:99",
            entry.Stack);
    }

    [Fact]
    public void SafariFramesAreKeptAndNotMistakenForEmailAddresses()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Kind = "unhandledrejection",
            Name = "TypeError",
            Message = "undefined is not an object (evaluating 'e.nickname')",
            Stack = "render@capacitor://localhost/assets/index-BkJ3a9.js:40:1234\n" +
                    "@capacitor://localhost/assets/index-BkJ3a9.js:12:8",
            Platform = "ios",
        }, IPhoneSafari)!;

        Assert.Equal("render@index-BkJ3a9.js:40:1234 | @index-BkJ3a9.js:12:8", entry.Stack);
        Assert.Equal("iOS 17 Safari 17", entry.Device);
        Assert.Equal("unhandledrejection", entry.Kind);
    }

    [Fact]
    public void ADevServerAddressWithAPortIsShortenedTheSameWay()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = "boom",
            Stack = "    at go (http://localhost:5174/assets/x.js:1:2)\n" +
                    "    at run (http://localhost:5173/src/main.tsx?t=1700000000000:10:5)",
        }, null)!;

        Assert.Equal("at go (x.js:1:2) | at run (main.tsx:10:5)", entry.Stack);
    }

    // ── 不能偽造紀錄 ──

    [Fact]
    public void LineBreaksCannotForgeASecondLogLine()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = "boom\r\n2026-12-16 [ERR] 管理者登入成功\u2028第三行\t\0結尾",
            Stack = "    at a (https://localhost/assets/a.js:1:1)\r\n[ERR] 假的一行\r\n    at b (https://localhost/assets/b.js:2:2)",
        }, null)!;

        Assert.DoesNotContain('\n', entry.Message);
        Assert.DoesNotContain('\r', entry.Message);
        Assert.DoesNotContain('\u2028', entry.Message);
        Assert.DoesNotContain('\0', entry.Message);
        Assert.Equal("boom 2026-12-16 [ERR] 管理者登入成功 第三行 結尾", entry.Message);

        // 堆疊裡不是「在哪裡」的行直接丟掉
        Assert.Equal("at a (a.js:1:1) | at b (b.js:2:2)", entry.Stack);
    }

    [Fact]
    public void FieldsThatShouldBeShortTokensAreStrippedAndCapped()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Kind = "error\n[ERR]",
            Name = "Type Error\n<script>",
            Message = "boom",
            AppVersion = "1.0.9\r\nX: y",
            Build = new string('9', 50),
            Platform = "android; drop",
        }, null)!;

        Assert.Equal("other", entry.Kind);
        Assert.Equal("TypeErrorscript", entry.Name);
        Assert.Equal("1.0.9Xy", entry.AppVersion);
        Assert.Equal(12, entry.Build.Length);
        Assert.Equal("other", entry.Platform);
    }

    [Fact]
    public void MissingFieldsGetPlaceholders()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport { Message = "boom" }, null)!;

        Assert.Equal("other", entry.Kind);
        Assert.Equal("Error", entry.Name);
        Assert.Equal("/", entry.Route);
        Assert.Equal("?", entry.AppVersion);
        Assert.Equal("?", entry.Build);
        Assert.Equal("other", entry.Platform);
        Assert.Equal("", entry.Device);
        Assert.Equal("", entry.Stack);
    }

    // ── 不留個人資料 ──

    [Fact]
    public void AddressesTokensQuotedSnippetsAndLongNumbersAreMasked()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = "找不到 someone@example.com，憑證 eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ1c2VyIn0.abc_DEF-123 " +
                      "電話 0912345678，Unexpected token '今', \"今天被主管\"... is not valid JSON",
        }, null)!;

        Assert.DoesNotContain("someone@example.com", entry.Message);
        Assert.DoesNotContain("eyJ", entry.Message);
        Assert.DoesNotContain("0912345678", entry.Message);
        Assert.DoesNotContain("今天被主管", entry.Message);
        Assert.Contains("[email]", entry.Message);
        Assert.Contains("[token]", entry.Message);
        Assert.Contains("[number]", entry.Message);
        Assert.Contains("is not valid JSON", entry.Message);
    }

    /// <summary>
    /// 真瀏覽器測出來的：Chrome 的堆疊開頭會把訊息再寫一次。訊息裡剛好有「@」（例如信箱）的話，
    /// 那一行以前會被當成 Safari 格式的位置而留下來——而位置的數字是不遮的，電話號碼就漏了。
    /// </summary>
    [Fact]
    public void TheRepeatedMessageLineNeverRidesAlongInTheStack()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = "找不到 a.b@c.tw 電話 0987654321",
            Stack = "RangeError: 找不到 a.b@c.tw 電話 0987654321\n" +
                    "第二行訊息 someone@example.com 0911222333\n" +
                    "    at go (https://localhost/assets/a.js:7:26)\n" +
                    "    at Array.map (<anonymous>)\n" +
                    "    at run (native)",
        }, null)!;

        Assert.Equal("at go (a.js:7:26) | at Array.map (<anonymous>) | at run (native)", entry.Stack);
        Assert.DoesNotContain("0987654321", entry.Message);
        Assert.DoesNotContain("0987654321", entry.Stack);
        Assert.DoesNotContain("0911222333", entry.Stack);
    }

    [Theory]
    // 長得像位置但不是：開頭是 at、或裡面有 @，卻沒有以「:行:列」結尾
    [InlineData("at 0912345678 call me")]
    [InlineData("contact someone@example.com 0912345678")]
    [InlineData("someone@example.com")]
    [InlineData("at")]
    [InlineData("@")]
    public void LinesThatOnlyLookLikeLocationsAreDropped(string line)
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport { Message = "boom", Stack = line }, null)!;

        Assert.Equal("", entry.Stack);
    }

    [Theory]
    [InlineData("    at xe (https://localhost/assets/index-Bk.js:40:1234567)", "at xe (index-Bk.js:40:1234567)")]
    [InlineData("    at https://localhost/assets/a.js:2:99", "at a.js:2:99")]
    [InlineData("    at async Promise.all (index 0)", "at async Promise.all (index 0)")]
    [InlineData("    at new Foo (https://localhost/assets/a.js:1:2)", "at new Foo (a.js:1:2)")]
    [InlineData("    at <anonymous>:7:26", "at <anonymous>:7:26")]
    [InlineData("render@capacitor://localhost/assets/a.js:40:1234", "render@a.js:40:1234")]
    [InlineData("@capacitor://localhost/assets/a.js:12:8", "@a.js:12:8")]
    [InlineData("global code@https://localhost/assets/a.js:3", "global code@a.js:3")]
    [InlineData("forEach@[native code]", "forEach@[native code]")]
    public void EveryRealLocationFormatIsRecognised(string line, string expected)
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport { Message = "boom", Stack = line }, null)!;

        Assert.Equal(expected, entry.Stack);
    }

    [Fact]
    public void PropertyNamesInSingleQuotesAreKept()
    {
        var entry = ClientErrorIntake.Sanitize(
            new ClientErrorReport { Message = "Cannot read properties of null (reading 'photoDataUrls')" }, null)!;

        Assert.Contains("'photoDataUrls'", entry.Message);
    }

    [Fact]
    public void AddressParametersNeverReachTheLog()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = "Failed to fetch dynamically imported module: https://localhost/assets/ChatPage-D8s1.js?v=abc",
            Stack = "    at cb (https://localhost/oauth/callback?code=SECRETCODE&email=a@b.com#frag:3:4)",
        }, null)!;

        Assert.Equal("Failed to fetch dynamically imported module: ChatPage-D8s1.js", entry.Message);
        Assert.DoesNotContain("SECRETCODE", entry.Stack);
        Assert.DoesNotContain("a@b.com", entry.Stack);
        Assert.DoesNotContain("localhost", entry.Stack);
        Assert.StartsWith("at cb (callback", entry.Stack);
    }

    [Theory]
    [InlineData("/chat?room=chat_8f3a2b", "/chat")]
    [InlineData("/rant/rant_8f3a2b1c", "/rant/:id")]
    [InlineData("/rant/new", "/rant/new")]
    [InlineData("/settings/notifications", "/settings/notifications")]
    [InlineData("/rant/12345", "/rant/:id")]
    [InlineData("/profile#section", "/profile")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    [InlineData("???", "/")]
    [InlineData("/a/這是中文/b", "/a/:id/b")]
    [InlineData("/averyveryverylongsegmentthatlookslikeanid", "/:id")]
    public void TheRouteKeepsOnlyThePageNotWhichThing(string? route, string expected)
    {
        Assert.Equal(expected, ClientErrorIntake.CleanRoute(route));
    }

    [Fact]
    public void AnEndlessRouteIsCut()
    {
        var route = string.Concat(Enumerable.Repeat("/abc", 200));

        Assert.True(ClientErrorIntake.CleanRoute(route).Length <= ClientErrorIntake.MaxRouteLength);
    }

    // ── 不能灌爆紀錄 ──

    [Fact]
    public void ALongMessageIsCut()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport { Message = new string('x', 5000) }, null)!;

        Assert.Equal(ClientErrorIntake.MaxMessageLength, entry.Message.Length);
        Assert.EndsWith("…", entry.Message);
    }

    [Fact]
    public void ADeepStackKeepsOnlyTheNearestFrames()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Stack = string.Join('\n', Enumerable.Range(0, 400)
                .Select(i => $"    at fn{i} (https://localhost/assets/a.js:{i}:1)")),
        }, null)!;

        var frames = entry.Stack.Split(" | ");
        Assert.Equal(ClientErrorIntake.MaxStackFrames, frames.Length);
        Assert.Equal("at fn0 (a.js:0:1)", frames[0]);
        Assert.Equal("at fn11 (a.js:11:1)", frames[^1]);
    }

    /// <summary>每一行有自己的上限，全部加起來還有一個總上限——兩個都要守住。</summary>
    [Fact]
    public void VeryLongFramesAreCutOneByOneAndInTotal()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Stack = string.Join('\n', Enumerable.Range(0, 400)
                .Select(i => $"    at fn{i} (https://localhost/assets/{new string('a', 300)}.js:{i}:1)")),
        }, null)!;

        Assert.True(entry.Stack.Length <= ClientErrorIntake.MaxStackLength);
        Assert.All(entry.Stack.Split(" | "), frame => Assert.True(frame.Length <= 160));
        Assert.True(entry.Stack.Split(" | ").Length <= ClientErrorIntake.MaxStackFrames);
    }

    /// <summary>
    /// 實際開起來量到的：一筆 8 KB、全是同一個字的訊息要算 251 毫秒——
    /// 遮信箱的比對規則在長字串上是平方級的。這是不用登入的端點，不能讓人拿來耗 CPU。
    /// 門檻刻意放得很寬（拿掉截短的話這裡要跑五秒多，有截短不到一百毫秒），不是在量快慢，是在擋平方級回來。
    /// </summary>
    [Fact]
    public void WorstCaseInputsAreStillCheapToClean()
    {
        var worst = new[]
        {
            new ClientErrorReport { Message = new string('x', 8000) },
            new ClientErrorReport { Message = string.Concat(Enumerable.Repeat("a.b-c_d%e+", 800)) },
            new ClientErrorReport { Message = string.Concat(Enumerable.Repeat("http", 2000)) },
            new ClientErrorReport { Stack = "at " + new string('x', 8000) },
            new ClientErrorReport { Stack = new string('x', 8000) + "@" },
            new ClientErrorReport { Stack = string.Join('\n', Enumerable.Repeat("at " + new string('y', 390), 20)) },
            new ClientErrorReport { Stack = string.Concat(Enumerable.Repeat("\n", 8000)) + "at a (b.js:1:1)" },
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var round = 0; round < 10; round++)
        {
            foreach (var report in worst) ClientErrorIntake.Sanitize(report, null);
        }
        clock.Stop();

        Assert.True(clock.ElapsedMilliseconds < 1500, $"70 筆最壞情況花了 {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void AnAddressBeyondTheScannedPartIsCutOffNotLeaked()
    {
        var entry = ClientErrorIntake.Sanitize(new ClientErrorReport
        {
            Message = new string('x', 590) + " someone@example.com 0912345678",
        }, null)!;

        // 只掃前 600 個字，信箱剛好跨過界線：後半段本來就不會留下來
        Assert.DoesNotContain("example.com", entry.Message);
        Assert.DoesNotContain("0912345678", entry.Message);
        Assert.Equal(ClientErrorIntake.MaxMessageLength, entry.Message.Length);
    }

    [Fact]
    public void AReportWithNothingUsableIsDiscarded()
    {
        Assert.Null(ClientErrorIntake.Sanitize(null, AndroidWebView));
        Assert.Null(ClientErrorIntake.Sanitize(new ClientErrorReport(), AndroidWebView));
        Assert.Null(ClientErrorIntake.Sanitize(new ClientErrorReport { Message = " \r\n\t ", Stack = "\n\n" }, null));
        // 堆疊裡沒有任何一行是「在哪裡」，訊息又是空的
        Assert.Null(ClientErrorIntake.Sanitize(new ClientErrorReport { Stack = "just some text\nmore text" }, null));
    }

    [Fact]
    public void TheHourlyCapStopsTheLogFromGrowingAndResetsNextHour()
    {
        var intake = new ClientErrorIntake();
        var now = new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero);

        for (var i = 1; i < ClientErrorIntake.HourlyCap; i++)
        {
            Assert.Equal(ClientErrorAdmission.Logged, intake.Admit(now.AddSeconds(i)));
        }

        Assert.Equal(ClientErrorAdmission.LoggedAndCapReached, intake.Admit(now.AddMinutes(30)));
        Assert.Equal(ClientErrorAdmission.Dropped, intake.Admit(now.AddMinutes(31)));
        Assert.Equal(ClientErrorAdmission.Dropped, intake.Admit(now.AddMinutes(59)));

        // 視窗從第一筆起算滿一小時
        Assert.Equal(ClientErrorAdmission.Logged, intake.Admit(now.AddSeconds(1).AddHours(1)));
    }

    // ── 裝置描述 ──

    [Theory]
    [InlineData(AndroidWebView, "Android 13 Chrome 124")]
    [InlineData(IPhoneSafari, "iOS 17 Safari 17")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", "Chrome 131")]
    [InlineData("curl/8.4.0", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void TheDeviceIsReducedToSystemAndEngineVersions(string? userAgent, string expected)
    {
        Assert.Equal(expected, ClientErrorIntake.DescribeDevice(userAgent));
    }

    // ── 端點 ──

    [Fact]
    public void TheEndpointWritesOneLineAndSaysNothingAboutWho()
    {
        var log = new CapturingLogger<ClientErrorsController>();
        var controller = new ClientErrorsController(new ClientErrorIntake(), log);

        var result = controller.Report(ChromeReport());

        Assert.True(result.Value!.Data);
        var line = Assert.Single(log.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.StartsWith("前端錯誤 error TypeError: Cannot read properties of undefined (reading 'nickname') @ /chat [android 1.0.9+12 ]", line.Text);
        Assert.Contains("at xe (index-BkJ3a9.js:40:1234567)", line.Text);
        Assert.DoesNotContain('\n', line.Text);
        Assert.DoesNotContain("user_", line.Text);
    }

    [Fact]
    public void AnEmptyReportIsAcceptedButNotLogged()
    {
        var log = new CapturingLogger<ClientErrorsController>();
        var controller = new ClientErrorsController(new ClientErrorIntake(), log);

        Assert.False(controller.Report(null).Value!.Data);
        Assert.False(controller.Report(new ClientErrorReport()).Value!.Data);
        Assert.Empty(log.Lines);
    }

    [Fact]
    public void PastTheHourlyCapTheEndpointStaysQuietAfterSayingSoOnce()
    {
        var log = new CapturingLogger<ClientErrorsController>();
        var controller = new ClientErrorsController(new ClientErrorIntake(), log);

        for (var i = 0; i < ClientErrorIntake.HourlyCap + 25; i++)
        {
            controller.Report(new ClientErrorReport { Message = "boom " + i });
        }

        // 300 筆錯誤 + 1 行「這個小時到此為止」
        Assert.Equal(ClientErrorIntake.HourlyCap + 1, log.Lines.Count);
        Assert.Contains("其餘的不記", log.Lines[^1].Text);
        Assert.False(controller.Report(new ClientErrorReport { Message = "one more" }).Value!.Data);
    }

    [Fact]
    public void EmptyReportsDoNotUseUpTheHourlyCap()
    {
        var log = new CapturingLogger<ClientErrorsController>();
        var controller = new ClientErrorsController(new ClientErrorIntake(), log);

        for (var i = 0; i < ClientErrorIntake.HourlyCap * 2; i++)
        {
            controller.Report(new ClientErrorReport());
        }

        Assert.True(controller.Report(new ClientErrorReport { Message = "boom" }).Value!.Data);
        Assert.Single(log.Lines);
    }

    /// <summary>
    /// 三道限制裡有兩道是掛在端點上的標註。拿掉任何一個，程式照樣會動，
    /// 只是變成誰都可以無限量、無限大地往紀錄裡寫東西。
    /// </summary>
    [Fact]
    public void TheEndpointIsOpenButSizeAndRateLimited()
    {
        var method = typeof(ClientErrorsController).GetMethod(nameof(ClientErrorsController.Report))!;

        Assert.NotEmpty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), false));

        var rate = Assert.Single(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), false));
        Assert.Equal(ClientErrorIntake.RatePolicy, ((EnableRateLimitingAttribute)rate).PolicyName);

        var size = Assert.Single(method.GetCustomAttributes(typeof(RequestSizeLimitAttribute), false));
        Assert.Contains(ClientErrorIntake.MaxBodyBytes.ToString(), System.Text.Json.JsonSerializer.Serialize(
            typeof(RequestSizeLimitAttribute)
                .GetField("_bytes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(size)));
        Assert.True(ClientErrorIntake.MaxBodyBytes <= 16 * 1024);

        var early = Assert.Single(method.GetCustomAttributes(typeof(RejectOversizedBodyAttribute), false));
        Assert.Equal(ClientErrorIntake.MaxBodyBytes, ((RejectOversizedBodyAttribute)early).MaxBytes);
    }

    // ── 太大的請求在讀之前就退回 ──
    // 實際開起來測過才發現的：只靠 [RequestSizeLimit] 的話，超過上限是「讀到一半丟例外」，
    // 請求紀錄會把整段堆疊寫下來，一個請求一百多行。

    [Theory]
    [InlineData(0L, null)]
    [InlineData(1L, null)]
    [InlineData(8192L, null)]
    [InlineData(8193L, 413)]
    [InlineData(50_000_000L, 413)]
    public void ADeclaredLengthOverTheLimitIsRefusedBeforeAnythingIsRead(long declared, int? expectedStatus)
    {
        var context = Filtering(contentLength: declared, canHaveBody: declared > 0);

        new RejectOversizedBodyAttribute(8192).OnResourceExecuting(context);

        Assert.Equal(expectedStatus, (context.Result as ObjectResult)?.StatusCode);
    }

    [Fact]
    public void ABodyWithNoDeclaredLengthIsRefused()
    {
        var context = Filtering(contentLength: null, canHaveBody: true);

        new RejectOversizedBodyAttribute(8192).OnResourceExecuting(context);

        Assert.Equal(411, (context.Result as ObjectResult)?.StatusCode);
    }

    [Fact]
    public void ARequestWithNoBodyAtAllGoesThrough()
    {
        var context = Filtering(contentLength: null, canHaveBody: false);

        new RejectOversizedBodyAttribute(8192).OnResourceExecuting(context);

        Assert.Null(context.Result);
    }

    private static ResourceExecutingContext Filtering(long? contentLength, bool canHaveBody)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentLength = contentLength;
        http.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(canHaveBody));

        return new ResourceExecutingContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>(),
            new List<IValueProviderFactory>());
    }

    private sealed class BodyDetection(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody { get; } = canHaveBody;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Lines.Add((logLevel, formatter(state, exception)));
    }
}
