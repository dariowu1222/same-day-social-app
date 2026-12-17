using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Entities;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// PUT /api/profile/{userId} 的身高體重。
///
/// 以前範圍只寫在輸入框的 min／max 上（100–250、30–300），那只是提示，
/// 存檔時前後端都沒有人真的擋，所以填 1231 也存得進去，而且照樣顯示在配對卡上。
/// 另外留白存檔送的是 null，在這支端點是「這次不改」，所以填過一次就永遠清不掉。
///
/// 現在的約定跟距離一樣：0 是清掉、null 是不改、其餘要在範圍內。
/// </summary>
public sealed class ProfileHeightWeightTests
{
    private const string Me = "user_me";

    [Theory]
    [InlineData(100)]
    [InlineData(172)]
    [InlineData(250)]
    public async Task AHeightInRangeIsSaved(int height)
    {
        var name = nameof(AHeightInRangeIsSaved) + height;
        var result = await Update(name, height: height);

        Assert.Equal(height, Payload(result).Height);
        using var reloaded = TestWorld.Db(name);
        Assert.Equal(height, reloaded.Users.Single(x => x.Id == Me).Height);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(251)]
    [InlineData(1231)]
    [InlineData(-170)]
    [InlineData(1)]
    public async Task AHeightOutOfRangeIsRejectedAndNothingIsSaved(int height)
    {
        var name = nameof(AHeightOutOfRangeIsRejectedAndNothingIsSaved) + height;
        var result = await Update(name, height: height, startHeight: 168);

        AssertRejected(result, "INVALID_HEIGHT");
        using var reloaded = TestWorld.Db(name);
        Assert.Equal(168, reloaded.Users.Single(x => x.Id == Me).Height);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(58)]
    [InlineData(300)]
    public async Task AWeightInRangeIsSaved(int weight)
    {
        var name = nameof(AWeightInRangeIsSaved) + weight;
        var result = await Update(name, weight: weight);

        Assert.Equal(weight, Payload(result).Weight);
        using var reloaded = TestWorld.Db(name);
        Assert.Equal(weight, reloaded.Users.Single(x => x.Id == Me).Weight);
    }

    [Theory]
    [InlineData(29)]
    [InlineData(301)]
    [InlineData(5000)]
    [InlineData(-60)]
    public async Task AWeightOutOfRangeIsRejectedAndNothingIsSaved(int weight)
    {
        var name = nameof(AWeightOutOfRangeIsRejectedAndNothingIsSaved) + weight;
        var result = await Update(name, weight: weight, startWeight: 60);

        AssertRejected(result, "INVALID_WEIGHT");
        using var reloaded = TestWorld.Db(name);
        Assert.Equal(60, reloaded.Users.Single(x => x.Id == Me).Weight);
    }

    /// <summary>留白存檔：前端送 0，存進去的是「沒填」，不是 0 公分。</summary>
    [Fact]
    public async Task ZeroClearsWhatWasThere()
    {
        const string name = nameof(ZeroClearsWhatWasThere);
        var result = await Update(name, height: 0, weight: 0, startHeight: 168, startWeight: 60);

        Assert.Null(Payload(result).Height);
        Assert.Null(Payload(result).Weight);
        using var reloaded = TestWorld.Db(name);
        var me = reloaded.Users.Single(x => x.Id == Me);
        Assert.Null(me.Height);
        Assert.Null(me.Weight);
    }

    /// <summary>
    /// 以前就存了超出範圍的值的人，要能靠留白把它清掉，
    /// 不然他會卡在「改不掉、也存不了別的欄位」。
    /// </summary>
    [Fact]
    public async Task ZeroAlsoClearsAnOutOfRangeValueLeftFromBefore()
    {
        const string name = nameof(ZeroAlsoClearsAnOutOfRangeValueLeftFromBefore);
        var result = await Update(name, height: 0, startHeight: 1231);

        Assert.Null(Payload(result).Height);
        using var reloaded = TestWorld.Db(name);
        Assert.Null(reloaded.Users.Single(x => x.Id == Me).Height);
    }

    /// <summary>
    /// 沒送就是不改。已上架的 App 留白時送的是 null，其他只送部分欄位的畫面
    /// （新手引導、配對偏好）根本不帶這兩欄，都不能因此被清掉或被擋。
    /// </summary>
    [Fact]
    public async Task NotSendingThemLeavesThemAloneEvenWhenTheStoredValueIsOutOfRange()
    {
        const string name = nameof(NotSendingThemLeavesThemAloneEvenWhenTheStoredValueIsOutOfRange);
        var result = await Update(name, startHeight: 1231, startWeight: 60);

        Assert.Equal(1231, Payload(result).Height);
        Assert.Equal(60, Payload(result).Weight);
    }

    /// <summary>一欄不合規時整包都不存，另一欄不會偷偷寫進去。</summary>
    [Fact]
    public async Task ABadWeightDoesNotLetAGoodHeightThrough()
    {
        const string name = nameof(ABadWeightDoesNotLetAGoodHeightThrough);
        var result = await Update(name, height: 180, weight: 999, startHeight: 168, startWeight: 60);

        AssertRejected(result, "INVALID_WEIGHT");
        using var reloaded = TestWorld.Db(name);
        var me = reloaded.Users.Single(x => x.Id == Me);
        Assert.Equal(168, me.Height);
        Assert.Equal(60, me.Weight);
    }

    /// <summary>錯誤訊息會原樣顯示在 App 的提示上：要說得出範圍，結尾不放句號。</summary>
    [Fact]
    public async Task TheMessageSaysTheRange()
    {
        var bad = Assert.IsType<BadRequestObjectResult>((await Update(nameof(TheMessageSaysTheRange), height: 1231)).Result);
        var body = Assert.IsType<ApiResponse<User>>(bad.Value);

        Assert.Equal("身高請填 100 到 250 公分", body.Message);
    }

    // ── 測試資料 ──

    private static void AssertRejected(ActionResult<ApiResponse<User>> result, string code)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<User>>(bad.Value);
        Assert.Equal(code, body.Code);
    }

    private static User Payload(ActionResult<ApiResponse<User>> result)
    {
        var response = Assert.IsType<ApiResponse<User>>(result.Value);
        Assert.NotNull(response.Data);
        return response.Data!;
    }

    private static Task<ActionResult<ApiResponse<User>>> Update(
        string databaseName, int? height = null, int? weight = null, int? startHeight = null, int? startWeight = null)
    {
        var db = TestWorld.Db(databaseName);
        var me = TestWorld.User(Me);
        me.Height = startHeight;
        me.Weight = startWeight;
        db.Users.Add(me);
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);

        var controller = new ProfileController(TestWorld.Storage(), TestWorld.MediaUrls(), services.BuildServiceProvider())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Me)], "test"))
                }
            }
        };

        // 其餘欄位全部 null：「沒送就不要動」正是這支的語意
        return controller.Update(
            Me,
            new UpdateProfileRequest(null, null, null, null, Height: height, Weight: weight),
            CancellationToken.None);
    }
}
