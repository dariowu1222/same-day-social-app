using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 後台把貼文隱藏之後，要退得回去。
///
/// 真實發生過的事（線上審核軌跡 2026-11-06 13:43）：管理者按「隱藏內容並結案」，
/// 發現判斷錯了，回到「已處理」清單想救回來，按了「駁回檢舉」——貼文仍然是隱藏的。
/// 原因是後台那三顆按鈕送的 hideTarget 只有 true 與 null，而 null 的語意是
/// 「這次不要動隱藏狀態」，所以 SetTargetHidden 根本沒被呼叫。
/// 後端一直做得到，只是沒有人叫得動它。
///
/// 另一半是退回之後站不站得住：自動隱藏的門檻是「三個不同的人檢舉過」，
/// 而那個計數不會因為後台判定不成立就減少。
/// </summary>
public sealed class ModerationRestoreTests
{
    private const string PostId = "rant_under_review";
    private const string Author = "user_author";
    private const string Admin = "user_admin";
    private const string ReportId = "report_under_review";

    [Fact]
    public async Task HidingThroughAReviewStillWorks()
    {
        var (service, db) = Build(nameof(HidingThroughAReviewStillWorks), hidden: false, reportCount: 1);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: true);

        Assert.True(db.RantPosts.Single().IsHidden);
    }

    [Fact]
    public async Task ReviewingWithFalseGivesThePostBack()
    {
        var (service, db) = Build(nameof(ReviewingWithFalseGivesThePostBack), hidden: true, reportCount: 3);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);

        Assert.False(db.RantPosts.Single().IsHidden);
    }

    /// <summary>
    /// 退回之後要站得住。不歸零的話，貼文回去之後只要再多一個人檢舉，
    /// ReportCount 就從 3 變 4、立刻又被自動隱藏——對原作者來說是「它又不見了」，
    /// 而且沒有人動過後台。
    /// </summary>
    [Fact]
    public async Task GivingThePostBackAlsoClearsTheReportCount()
    {
        var (service, db) = Build(nameof(GivingThePostBackAlsoClearsTheReportCount), hidden: true, reportCount: 3);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);

        Assert.Equal(0, db.RantPosts.Single().ReportCount);
    }

    /// <summary>
    /// 退回之後真的再被檢舉一次，不該立刻又消失。
    /// 這一條走的是真正的 RantService.Report，不是只看欄位。
    /// </summary>
    [Fact]
    public async Task AfterBeingGivenBackOneMoreReportDoesNotHideItAgain()
    {
        const string name = nameof(AfterBeingGivenBackOneMoreReportDoesNotHideItAgain);
        var (service, db) = Build(name, hidden: true, reportCount: 3);
        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);

        var rants = Rants(db);
        db.Users.Add(TestWorld.User("user_fourth_reporter"));
        db.SaveChanges();
        rants.Report(PostId, "user_fourth_reporter");

        var post = db.RantPosts.Single();
        Assert.False(post.IsHidden);
        Assert.Equal(1, post.ReportCount);
    }

    /// <summary>「不動內容」那顆（hideTarget 為 null）要真的不動——結案不等於隱藏。</summary>
    [Fact]
    public async Task ReviewingWithNullLeavesTheContentAlone()
    {
        var (service, db) = Build(nameof(ReviewingWithNullLeavesTheContentAlone), hidden: true, reportCount: 3);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: null);

        Assert.True(db.RantPosts.Single().IsHidden);
        Assert.Equal(3, db.RantPosts.Single().ReportCount);
    }

    // ── 退回之後要真的站得住（走 App 真正在用的那條路）──

    /// <summary>
    /// 這是真正會咬人的那一條。ApplyAutoModeration 不看 rant_posts.report_count，
    /// 它每次有新檢舉進來都把這篇「非 DISMISSED」的檢舉權重重新加總一次跟門檻比
    /// ——而「結案」是 RESOLVED，仍然計入。所以只歸零 report_count 沒有用：
    /// 舊的那幾筆還在累計，下一筆檢舉一進來就立刻又超過門檻。
    /// </summary>
    [Fact]
    public async Task AfterBeingGivenBackANewReportThroughTheRealPathDoesNotHideItAgain()
    {
        const string name = nameof(AfterBeingGivenBackANewReportThroughTheRealPathDoesNotHideItAgain);
        var (service, db) = Build(name, hidden: true, reportCount: 0);
        // 三筆騷擾（各 60 分，合計 180）已經超過 150 的門檻，而且都是「結案」不是「駁回」
        AddResolvedHarassment(db, "report_a", "user_r1");
        AddResolvedHarassment(db, "report_b", "user_r2");
        AddResolvedHarassment(db, "report_c", "user_r3");

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);
        service.Submit("user_r4", ReportTargetType.RANT_POST, PostId, ReportCategory.HARASSMENT, null);

        Assert.False(db.RantPosts.Single().IsHidden);
    }

    /// <summary>沒有退回過的貼文，權重照常累積——別把自動隱藏修壞了。</summary>
    [Fact]
    public async Task WithoutARestoreTheWeightsStillAddUpAndHideThePost()
    {
        const string name = nameof(WithoutARestoreTheWeightsStillAddUpAndHideThePost);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        AddResolvedHarassment(db, "report_a", "user_r1");
        AddResolvedHarassment(db, "report_b", "user_r2");

        service.Submit("user_r3", ReportTargetType.RANT_POST, PostId, ReportCategory.HARASSMENT, null);

        Assert.True(db.RantPosts.Single().IsHidden);
    }

    /// <summary>管理者自己這一筆的狀態不能被順手蓋掉。</summary>
    [Fact]
    public async Task RestoringDoesNotOverwriteTheStatusTheAdminChose()
    {
        const string name = nameof(RestoringDoesNotOverwriteTheStatusTheAdminChose);
        var (service, db) = Build(name, hidden: true, reportCount: 0);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: false);

        Assert.Equal(ReportStatus.RESOLVED.ToString(), db.Reports.Single(x => x.Id == ReportId).Status);
    }

    /// <summary>
    /// 自我傷害那種單子不跟著被判定為不成立。它本來就不計入自動隱藏的權重，
    /// 而且那是一張關懷單，不是內容違規的指控。
    /// </summary>
    [Fact]
    public async Task RestoringLeavesASelfHarmFlagAlone()
    {
        const string name = nameof(RestoringLeavesASelfHarmFlagAlone);
        var (service, db) = Build(name, hidden: true, reportCount: 0);
        db.Reports.Add(new ReportRecord
        {
            Id = "report_welfare",
            TargetType = ReportTargetType.RANT_POST.ToString(),
            TargetId = PostId,
            ReportedUserId = Author,
            ReporterId = "user_worried",
            Category = ReportCategory.SELF_HARM.ToString(),
            Severity = 100,
            Status = ReportStatus.PENDING.ToString(),
        });
        db.SaveChanges();

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);

        Assert.Equal(
            ReportStatus.PENDING.ToString(),
            db.Reports.Single(x => x.Id == "report_welfare").Status);
    }

    // ── 駁回就該讓貼文回到牆上 ──

    /// <summary>
    /// 管理者的預期：「我駁回了，這應該要重新出現在樹洞那邊才對。」
    /// 隱藏是依檢舉權重算出來的，駁回一筆就該重算一次——判定不成立之後
    /// 東西還是不見，沒有道理。
    /// </summary>
    [Fact]
    public async Task DismissingTheOnlyReportPutsThePostBackOnTheWall()
    {
        var (service, db) = Build(nameof(DismissingTheOnlyReportPutsThePostBackOnTheWall), hidden: true, reportCount: 0);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        Assert.False(db.RantPosts.Single().IsHidden);
    }

    /// <summary>
    /// 但一篇被三個人檢舉的貼文，判定其中一筆是亂檢舉，不該讓另外兩筆一起失效。
    /// 扣掉之後仍然超過門檻就維持隱藏。
    /// </summary>
    [Fact]
    public async Task DismissingOneOfSeveralDoesNotExposeAPostTheRestStillCover()
    {
        const string name = nameof(DismissingOneOfSeveralDoesNotExposeAPostTheRestStillCover);
        var (service, db) = Build(name, hidden: true, reportCount: 0);
        AddResolvedHarassment(db, "report_a", "user_r1");
        AddResolvedHarassment(db, "report_b", "user_r2");
        AddResolvedHarassment(db, "report_c", "user_r3");

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        Assert.True(db.RantPosts.Single().IsHidden);
    }

    /// <summary>
    /// 線上真實的狀況：那篇已經被隱藏，而它唯一那筆檢舉早就是 DISMISSED 了
    /// （管理者先按過一次駁回，但當時的程式碼不會動隱藏狀態）。
    /// 重算刻意不擋「狀態沒變」，所以再按一次駁回就救得回來——
    /// 不然現存這一篇只能靠改資料庫。
    /// </summary>
    [Fact]
    public async Task DismissingAnAlreadyDismissedReportStillRestoresTheOldPost()
    {
        const string name = nameof(DismissingAnAlreadyDismissedReportStillRestoresTheOldPost);
        var (service, db) = Build(name, hidden: true, reportCount: 0);
        db.Reports.Single().Status = ReportStatus.DISMISSED.ToString();
        db.SaveChanges();

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        Assert.False(db.RantPosts.Single().IsHidden);
    }

    /// <summary>「成立」不會把東西放出來——那是相反的判斷。</summary>
    [Fact]
    public async Task ResolvingDoesNotPutThePostBack()
    {
        var (service, db) = Build(nameof(ResolvingDoesNotPutThePostBack), hidden: true, reportCount: 0);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: null);

        Assert.True(db.RantPosts.Single().IsHidden);
    }

    /// <summary>本來就看得到的貼文，駁回不該去動它（也不該把計數歸零）。</summary>
    [Fact]
    public async Task DismissingAReportOnAVisiblePostChangesNothing()
    {
        var (service, db) = Build(nameof(DismissingAReportOnAVisiblePostChangesNothing), hidden: false, reportCount: 2);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        var post = db.RantPosts.Single();
        Assert.False(post.IsHidden);
        Assert.Equal(2, post.ReportCount);
    }

    // ── 「已退回」是自己一個狀態 ──

    /// <summary>
    /// 退回是一筆誤判的紀錄，後台要能單獨翻出來看，所以不跟「已駁回」混在一起。
    /// 判準是結果不是意圖：內容真的被放回牆上才算退回。
    /// </summary>
    [Fact]
    public async Task ADismissThatPutsThePostBackIsFiledAsRestored()
    {
        var (service, db) = Build(nameof(ADismissThatPutsThePostBackIsFiledAsRestored), hidden: true, reportCount: 0);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        Assert.Equal(ReportStatus.RESTORED.ToString(), db.Reports.Single().Status);
    }

    /// <summary>沒有東西被放回去的駁回，就只是駁回。</summary>
    [Fact]
    public async Task ADismissThatChangesNothingStaysDismissed()
    {
        var (service, db) = Build(nameof(ADismissThatChangesNothingStaysDismissed), hidden: false, reportCount: 0);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: null);

        Assert.Equal(ReportStatus.DISMISSED.ToString(), db.Reports.Single().Status);
    }

    /// <summary>「退回給作者」那顆（明確送 false）同樣歸到已退回。</summary>
    [Fact]
    public async Task TheExplicitRestoreButtonIsAlsoFiledAsRestored()
    {
        var (service, db) = Build(nameof(TheExplicitRestoreButtonIsAlsoFiledAsRestored), hidden: true, reportCount: 3);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false);

        Assert.Equal(ReportStatus.RESTORED.ToString(), db.Reports.Single().Status);
    }

    // ── 後台要看得到目前狀態 ──

    /// <summary>
    /// 佇列原本不顯示「這篇現在是不是隱藏中」，審核的人無從判斷該按隱藏還是退回。
    /// 整批一次查完，不要每一列各問一次。
    /// </summary>
    [Fact]
    public async Task TheQueueCanSeeWhichTargetsAreHidden()
    {
        const string name = nameof(TheQueueCanSeeWhichTargetsAreHidden);
        var (service, db) = Build(name, hidden: true, reportCount: 3);
        db.RantPosts.Add(new RantPostRecord { Id = "rant_visible", UserId = Author, Nickname = "阿佑", Content = "還在" });
        db.SaveChanges();

        var hidden = service.HiddenRantPosts([PostId, "rant_visible", "rant_does_not_exist"]);

        Assert.True(hidden[PostId]);
        Assert.False(hidden["rant_visible"]);
        Assert.False(hidden.ContainsKey("rant_does_not_exist"));
    }

    [Fact]
    public async Task AskingAboutNothingCostsNothing()
    {
        var (service, _) = Build(nameof(AskingAboutNothingCostsNothing), hidden: true, reportCount: 1);

        Assert.Empty(service.HiddenRantPosts([]));
        Assert.Empty(service.HiddenRantPosts(["", "   "]));
    }

    // ── 逾期清理：清空內容，但不刪列 ──

    [Fact]
    public void ContentOlderThanTheRetentionWindowIsCleared()
    {
        const string name = nameof(ContentOlderThanTheRetentionWindowIsCleared);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo: 31);

        var outcome = service.PurgeOldOutcomes();

        var report = db.Reports.Single();
        Assert.Equal(1, outcome.Redacted);
        Assert.Null(report.Detail);
        Assert.Null(report.ContextSnapshot);
    }

    /// <summary>
    /// 清空不是刪列。聊天室的凍結與推播靜音都是「reports 裡還存在這一列
    /// RESOLVED」即時算出來的——刪掉那一列，被處置的騷擾者就能重新傳訊息給
    /// 受害者，而受害者不會收到任何通知。骨架一定要留著。
    /// </summary>
    [Fact]
    public void ClearingContentNeverRemovesTheRowItself()
    {
        const string name = nameof(ClearingContentNeverRemovesTheRowItself);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo: 400);

        service.PurgeOldOutcomes();

        var report = db.Reports.Single();
        Assert.Equal(ReportStatus.RESOLVED.ToString(), report.Status);
        Assert.Equal(Author, report.ReportedUserId);
        Assert.Equal("user_reporter", report.ReporterId);
        Assert.NotNull(report.ReviewedAt);
    }

    [Fact]
    public void RestoredReportsAreClearedToo()
    {
        const string name = nameof(RestoredReportsAreClearedToo);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESTORED, daysAgo: 31);

        Assert.Equal(1, service.PurgeOldOutcomes().Redacted);
    }

    /// <summary>還在保留期內的不要動——那正是審核的人會回頭看的那幾筆。</summary>
    [Fact]
    public void RecentlyHandledContentIsLeftAlone()
    {
        const string name = nameof(RecentlyHandledContentIsLeftAlone);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo: 29);

        Assert.Equal(0, service.PurgeOldOutcomes().Redacted);
        Assert.NotNull(db.Reports.Single().ContextSnapshot);
    }

    /// <summary>駁回的也要清（系統標記上線後誤報會大量累積），一樣保留 30 天。</summary>
    [Theory]
    [InlineData(31, 1)]
    [InlineData(29, 0)]
    public void DismissedReportsAreClearedAfterThirtyDays(int daysAgo, int redacted)
    {
        var name = nameof(DismissedReportsAreClearedAfterThirtyDays) + daysAgo;
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.DISMISSED, daysAgo);

        Assert.Equal(redacted, service.PurgeOldOutcomes().Redacted);
    }

    /// <summary>
    /// 勾了「違法性內容下架」的，從下架那天起保存 180 天供偵查
    /// （性侵害犯罪防治法 13 條、兒少性剝削防制條例 8 條）。看勾選、不看分類：
    /// 檢舉人選「其他」的也一樣保存；選了性相關但審核沒勾的照 30 天清。
    /// </summary>
    [Theory]
    [InlineData(ReportCategory.SEXUAL, 31, true, 0)]
    [InlineData(ReportCategory.SEXUAL, 179, true, 0)]
    [InlineData(ReportCategory.SEXUAL, 181, true, 1)]
    [InlineData(ReportCategory.OTHER, 100, true, 0)]
    [InlineData(ReportCategory.SEXUAL, 31, false, 1)]
    public void IllegalTakedownsAreKeptForOneHundredEightyDays(ReportCategory category, int daysAgo, bool takedown, int redacted)
    {
        var name = $"{nameof(IllegalTakedownsAreKeptForOneHundredEightyDays)}{category}{daysAgo}{takedown}";
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo, category);
        if (takedown)
        {
            db.Reports.Single().IllegalTakedownAt = DateTimeOffset.UtcNow.AddDays(-daysAgo);
            db.SaveChanges();
        }

        Assert.Equal(redacted, service.PurgeOldOutcomes().Redacted);
    }

    /// <summary>180 天從下架那天算，不是從檢舉或第一次處理那天：晚了才判下架的要保存到下架後滿 180 天</summary>
    [Fact]
    public void TheHundredEightyDaysCountFromTheTakedown()
    {
        var (service, db) = Build(nameof(TheHundredEightyDaysCountFromTheTakedown), hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo: 300);
        db.Reports.Single().IllegalTakedownAt = DateTimeOffset.UtcNow.AddDays(-10);
        db.SaveChanges();

        Assert.Equal(0, service.PurgeOldOutcomes().Redacted);
    }

    /// <summary>保存中開著就不清，不管過了幾天；關掉之後下一輪照常清</summary>
    [Fact]
    public void ALegalHoldIsNeverCleared()
    {
        var (service, db) = Build(nameof(ALegalHoldIsNeverCleared), hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.DISMISSED, daysAgo: 400);

        service.SetLegalHold(ReportId, Admin, on: true, "地檢署來函調閱");
        Assert.Equal(0, service.PurgeOldOutcomes().Redacted);
        Assert.NotNull(db.Reports.Single().ContextSnapshot);

        service.SetLegalHold(ReportId, Admin, on: false, null);
        Assert.Equal(1, service.PurgeOldOutcomes().Redacted);
        Assert.Equal(["LEGAL_HOLD_ON", "LEGAL_HOLD_OFF"],
            db.ModerationAudits.OrderBy(x => x.CreatedAt).Select(x => x.Action).ToList());
    }

    /// <summary>審核時勾選才寫入下架日；重按成立不改日期；改判駁回就拿掉</summary>
    [Fact]
    public async Task TheTakedownBoxIsRecordedOnlyOnResolve()
    {
        var (service, db) = Build(nameof(TheTakedownBoxIsRecordedOnlyOnResolve), hidden: false, reportCount: 1);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: true, illegalTakedown: true);
        var first = db.Reports.Single().IllegalTakedownAt;
        Assert.NotNull(first);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.RESOLVED, null, hideTarget: true, illegalTakedown: true);
        Assert.Equal(first, db.Reports.Single().IllegalTakedownAt);

        await service.ReviewAsync(ReportId, Admin, ReportStatus.DISMISSED, null, hideTarget: false, illegalTakedown: true);
        Assert.Null(db.Reports.Single().IllegalTakedownAt);
    }

    /// <summary>還沒處理的永遠不清，不管它躺了多久。</summary>
    [Fact]
    public void PendingReportsAreNeverCleared()
    {
        const string name = nameof(PendingReportsAreNeverCleared);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        var report = db.Reports.Single();
        report.Detail = "補充說明";
        report.ContextSnapshot = "被檢舉的內容";
        report.CreatedAt = DateTimeOffset.UtcNow.AddDays(-400);
        db.SaveChanges();

        Assert.Equal(0, service.PurgeOldOutcomes().Redacted);
        Assert.NotNull(db.Reports.Single().ContextSnapshot);
    }

    /// <summary>重複跑是安全的：已經清空的不會再被掃到，數字是 0 不是又一次。</summary>
    [Fact]
    public void RunningItTwiceIsANoOp()
    {
        const string name = nameof(RunningItTwiceIsANoOp);
        var (service, db) = Build(name, hidden: false, reportCount: 0);
        MarkHandled(db, ReportStatus.RESOLVED, daysAgo: 31);

        Assert.Equal(1, service.PurgeOldOutcomes().Redacted);
        Assert.Equal(0, service.PurgeOldOutcomes().Redacted);
    }

    // ── 測試資料 ──

    /// <summary>把那筆檢舉標成處理完畢、附上內容、並把處理時間往前推。</summary>
    private static void MarkHandled(AppDbContext db, ReportStatus status, int daysAgo, ReportCategory? category = null)
    {
        var report = db.Reports.Single();
        if (category != null) report.Category = category.Value.ToString();
        report.Status = status.ToString();
        report.ReviewedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo);
        report.ReviewedBy = Admin;
        report.Detail = "檢舉人寫的補充";
        report.ContextSnapshot = "被檢舉內容的全文快照";
        db.SaveChanges();
    }

    /// <summary>一筆已結案的騷擾檢舉。權重 60，三筆就超過 150 的自動隱藏門檻。</summary>
    private static void AddResolvedHarassment(AppDbContext db, string id, string reporterId)
    {
        db.Reports.Add(new ReportRecord
        {
            Id = id,
            TargetType = ReportTargetType.RANT_POST.ToString(),
            TargetId = PostId,
            ReportedUserId = Author,
            ReporterId = reporterId,
            Category = ReportCategory.HARASSMENT.ToString(),
            Severity = 60,
            Status = ReportStatus.RESOLVED.ToString(),
        });
        db.SaveChanges();
    }

    private static (ReportService Service, AppDbContext Db) Build(string databaseName, bool hidden, int reportCount)
    {
        var db = TestWorld.Db(databaseName);
        db.Users.Add(TestWorld.User(Author));
        db.RantPosts.Add(new RantPostRecord
        {
            Id = PostId,
            UserId = Author,
            Nickname = "阿佑",
            Content = "被檢舉的內容",
            IsHidden = hidden,
            ReportCount = reportCount,
        });
        db.Reports.Add(new ReportRecord
        {
            Id = ReportId,
            TargetType = ReportTargetType.RANT_POST.ToString(),
            TargetId = PostId,
            ReportedUserId = Author,
            ReporterId = "user_reporter",
            Category = ReportCategory.OTHER.ToString(),
            Severity = 20,
            Status = ReportStatus.PENDING.ToString(),
        });
        db.SaveChanges();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        return (new ReportService(services.BuildServiceProvider()), db);
    }

    private static RantService Rants(AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        return new RantService(
            TestWorld.Storage(), new TodayAnalyzerService(), new ModerationService(), services.BuildServiceProvider());
    }
}
