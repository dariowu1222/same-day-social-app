using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Application.Services;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Infrastructure.Media;
using SameDaySocialApp.Infrastructure.Persistence;
using SameDaySocialApp.Infrastructure.Persistence.Models;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// Storage 孤兒檔盤點（2026-12-01 P0）：任何地方指到的都不算孤兒，太新的不算，
/// 刪除只刪「核對過的清單」∩「此刻仍是孤兒」。
/// </summary>
public sealed class MediaOrphanTests
{
    private const string Prefix = "https://proj.supabase.co/storage/v1/object/public/media/";
    private static readonly DateTimeOffset Old = DateTimeOffset.UtcNow.AddDays(-30);

    [Fact]
    public async Task AnythingReferencedAnywhereIsKept()
    {
        var db = Seed(nameof(AnythingReferencedAnywhereIsKept));
        var storage = new FakeStorage(
            ("rants/42b90196b487c54069097a68fe98ab6f.jpg", Old), ("rants/thumbs/42b90196b487c54069097a68fe98ab6f.jpg", Old), ("rants/e84afaab83ecb301b3d97ce4174d2773.webm", Old),
            ("chats/6e2baaf3b97dbeef01c0043275f9a0e7.jpg", Old), ("chats/c771841f494f76ff9957878b66f9b5a8.jpg", Old), ("avatars/ab86a1e1ef70dff97959067b723c5c24.jpg", Old),
            ("chats/14e10d570047667f904261e6d08f520f.jpg", Old),
            ("rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", Old), ("avatars/thumbs/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", Old));

        var scan = await Service(db, storage).ScanAsync();

        Assert.True(scan.Ran);
        Assert.Equal(9, scan.Scanned);
        Assert.Equal(7, scan.Referenced);
        Assert.Equal(["avatars/thumbs/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", "rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"], scan.Orphans.Select(x => x.Path));
        Assert.Equal(MediaOrphanService.HashOf(["rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", "avatars/thumbs/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"]), scan.ListHash);
    }

    [Fact]
    public async Task NewFilesAndFilesWithoutADateAreNotOrphansYet()
    {
        var db = Seed(nameof(NewFilesAndFilesWithoutADateAreNotOrphansYet));
        var storage = new FakeStorage(("rants/73bee1be6fa53935bd0710d2228cf17e.jpg", DateTimeOffset.UtcNow.AddHours(-2)), ("rants/801c62a0228f7f7ac5440e38244bcb6d.jpg", null));

        var scan = await Service(db, storage).ScanAsync();

        Assert.Empty(scan.Orphans);
        Assert.Equal(2, scan.TooNew);
    }

    [Fact]
    public async Task DeleteOnlyTouchesApprovedFilesThatAreStillOrphans()
    {
        var db = Seed(nameof(DeleteOnlyTouchesApprovedFilesThatAreStillOrphans));
        var storage = new FakeStorage(("rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", Old), ("rants/b988350b220928e1f1d9f8954380ad64.jpg", Old), ("rants/42b90196b487c54069097a68fe98ab6f.jpg", Old));

        var outcome = await Service(db, storage).DeleteAsync(["rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", "rants/42b90196b487c54069097a68fe98ab6f.jpg", "rants/50c1f58be7f5e47e0f53d64c094783c2.jpg"]);

        Assert.Equal(new MediaOrphanDeleteOutcome(true, 1, 2, 100, false), outcome);
        Assert.Equal([$"{Prefix}rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"], storage.Deleted);
    }

    [Fact]
    public async Task StorageFailureDeletesNothingAndSaysSo()
    {
        var db = Seed(nameof(StorageFailureDeletesNothingAndSaysSo));
        var storage = new FakeStorage(("rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", Old)) { Fail = true };

        var outcome = await Service(db, storage).DeleteAsync(["rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"]);

        Assert.True(outcome.Failed);
        Assert.Equal(0, outcome.Deleted);
    }

    /// <summary>檔名不是上傳程式產生的格式：不知道怎麼來的，不列進清單也不刪</summary>
    [Fact]
    public async Task FilesWithUnexpectedNamesAreLeftAlone()
    {
        var db = Seed(nameof(FilesWithUnexpectedNamesAreLeftAlone));
        var storage = new FakeStorage(("rants/hand-made.jpg", Old), ("rants/UPPER.JPG", Old));

        var scan = await Service(db, storage).ScanAsync();

        Assert.Empty(scan.Orphans);
        Assert.Equal(2, scan.Unrecognized);
    }

    [Fact]
    public async Task WithoutStorageNothingRuns()
    {
        var db = Seed(nameof(WithoutStorageNothingRuns));
        var scan = await Service(db, new FakeStorage { Configured = false }).ScanAsync();
        Assert.False(scan.Ran);
    }

    [Fact]
    public async Task EndpointListsByDefaultAndRefusesAListWithTheWrongHash()
    {
        var db = Seed(nameof(EndpointListsByDefaultAndRefusesAListWithTheWrongHash));
        var storage = new FakeStorage(("rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg", Old));
        var controller = Controller(db, storage);

        var listed = (await controller.MediaOrphans("s3cret", null, default)).Value!.Data!;
        Assert.Equal("list", listed.Mode);
        Assert.Equal(1, listed.OrphanCount);
        Assert.Empty(storage.Deleted);

        var refused = await controller.MediaOrphans("s3cret", new MediaOrphanRequest(["rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"], "not-the-hash"), default);
        Assert.IsType<BadRequestObjectResult>(refused.Result);
        Assert.Empty(storage.Deleted);

        var deleted = (await controller.MediaOrphans("s3cret", new MediaOrphanRequest(["rants/5c8ad194b0f0302f5a8a2c3bf502dcb2.jpg"], listed.ListHash), default)).Value!.Data!;
        Assert.Equal(("delete", 1), (deleted.Mode, deleted.Deleted));
    }

    [Fact]
    public async Task EndpointNeedsTheSecret()
    {
        var db = Seed(nameof(EndpointNeedsTheSecret));
        var result = await Controller(db, new FakeStorage()).MediaOrphans("wrong", null, default);
        Assert.IsType<UnauthorizedObjectResult>(result.Result);
    }

    private static AppDbContext Seed(string name)
    {
        var db = TestWorld.Db(name);
        db.RantPosts.Add(new RantPostRecord
        {
            Id = "p1",
            ImageUrls = [$"{Prefix}rants/42b90196b487c54069097a68fe98ab6f.jpg"],
            ThumbUrls = [$"{Prefix}rants/thumbs/42b90196b487c54069097a68fe98ab6f.jpg?v=2"],
            DeletedAt = DateTimeOffset.UtcNow.AddDays(-3), // 刪除中、還在保留期：檔案也要留著
        });
        db.RantReplies.Add(new RantReplyRecord { Id = "r1", RantPostId = "p1", AudioUrl = $"{Prefix}rants/e84afaab83ecb301b3d97ce4174d2773.webm" });
        db.ChatMessages.Add(new ChatMessageRecord
        {
            Id = "m1",
            Content = $"{Prefix}chats/6e2baaf3b97dbeef01c0043275f9a0e7.jpg",
            QuotedContent = $"[圖片] {Prefix}chats/c771841f494f76ff9957878b66f9b5a8.jpg",
        });
        db.Users.Add(new UserRecord { Id = "u1", PhotoDataUrls = [$"{Prefix}avatars/ab86a1e1ef70dff97959067b723c5c24.jpg"] });
        db.Reports.Add(new ReportRecord { Id = "rep1", ContextSnapshot = $"{{\"content\":\"{Prefix}chats/14e10d570047667f904261e6d08f520f.jpg\"}}" });
        db.SaveChanges();
        return db;
    }

    private static MediaOrphanService Service(AppDbContext db, IMediaStorage storage)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(storage);
        return new MediaOrphanService(services.BuildServiceProvider());
    }

    private static MaintenanceController Controller(AppDbContext db, IMediaStorage storage)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(storage);
        var provider = services.BuildServiceProvider();
        return new MaintenanceController(
            null!, null!, null!, null!, new MediaOrphanService(provider), new AccountPurgeService(provider),
            Options.Create(new MaintenanceOptions { TriggerSecret = "s3cret" }),
            NullLogger<MaintenanceController>.Instance);
    }

    private sealed class FakeStorage(params (string Path, DateTimeOffset? Created)[] objects) : IMediaStorage
    {
        public bool Configured { get; init; } = true;
        public bool Fail { get; init; }
        public List<string> Deleted { get; } = [];
        public bool IsConfigured => Configured;
        public string PublicUrlPrefix => Prefix;

        public Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<bool> DeleteAsync(IReadOnlyCollection<string> urls, CancellationToken ct = default)
        {
            if (Fail) return Task.FromResult(false);
            Deleted.AddRange(urls);
            return Task.FromResult(true);
        }

        /// <summary>跟真的 Storage 一樣：列一個資料夾不會帶出子資料夾裡的檔</summary>
        public Task<IReadOnlyList<StoredMediaObject>> ListAsync(string prefix, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StoredMediaObject>>(objects
                .Where(o => o.Path.StartsWith(prefix + "/", StringComparison.Ordinal) && !o.Path[(prefix.Length + 1)..].Contains('/'))
                .Select(o => new StoredMediaObject(o.Path, Prefix + o.Path, 100, o.Created))
                .ToList());
    }
}
