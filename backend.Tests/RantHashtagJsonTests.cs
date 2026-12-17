using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using SameDaySocialApp.Controllers;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Domain.Enums;
using SameDaySocialApp.Infrastructure.Persistence;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 貼文標籤在 API 上的欄位名是 hashtags。
///
/// 2026-12-17 實測發現：發文時選的標籤存得進資料庫，但牆上、內頁、搜尋沒有一處看得到。
/// 原因是後端的屬性叫 HashTags，預設的 camelCase 把它送成 hashTags，
/// 而前端（包含已經裝在手機上的版本）讀的是 hashtags。大小寫差一個字，整個功能等於沒有。
///
/// 這裡用的序列化選項跟 Program.cs 的 AddControllers().AddJsonOptions 相同：
/// Web 預設值加上字串 enum。
/// </summary>
public sealed class RantHashtagJsonTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void APostSendsItsTagsUnderTheNameTheAppReads()
    {
        var json = JsonSerializer.Serialize(new RantPost
        {
            Id = "rant_1",
            Content = "今天被主管唸了",
            HashTags = ["職場", "日常瑣事"],
        }, Web);

        using var doc = JsonDocument.Parse(json);
        var tags = doc.RootElement.GetProperty("hashtags").EnumerateArray().Select(x => x.GetString()).ToList();

        Assert.Equal(["職場", "日常瑣事"], tags);
    }

    [Fact]
    public void TheOldMisspelledNameIsGone()
    {
        // 兩個名字都送的話，哪一天有人照著 hashTags 寫了新畫面，這個坑就又回來了。
        var json = JsonSerializer.Serialize(new RantPost { Id = "rant_1", HashTags = ["職場"] }, Web);

        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("hashTags", out _));
    }

    [Fact]
    public void APostWithoutTagsStillSendsAnEmptyList()
    {
        // 前端寫的是 post.hashtags?.length > 0，少了這一欄不會壞，但型別宣告是必有。
        var json = JsonSerializer.Serialize(new RantPost { Id = "rant_1" }, Web);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(0, doc.RootElement.GetProperty("hashtags").GetArrayLength());
    }

    [Theory]
    [InlineData("hashtags")]   // 前端現在送的
    [InlineData("hashTags")]   // 屬性名直接 camelCase
    [InlineData("HashTags")]
    public void PostingAcceptsTheTagsHoweverTheNameIsCased(string name)
    {
        // 改的是「送出去」的名字，「收進來」不能跟著壞——發文是這個欄位唯一的寫入口。
        var body = $$"""{"content":"今天被主管唸了","mode":"JUST_SAYING","{{name}}":["職場"]}""";

        var request = JsonSerializer.Deserialize<CreateRantRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(["職場"], request!.HashTags);
    }

    [Fact]
    public void FileStorageStillReadsPostsSavedUnderTheOldName()
    {
        // 沒接資料庫時貼文存在磁碟上的 JSON 檔，舊檔的欄位名是 hashTags。
        // 改名之後如果讀不回來，本機測試資料的標籤會在下一次存檔時被清空。
        var environment = new TestEnvironment();
        var dataDir = Path.Combine(environment.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDir);
        try
        {
            File.WriteAllText(
                Path.Combine(dataDir, "rantPosts.json"),
                """[{"id":"rant_old","content":"舊資料","hashTags":["職場"]}]""");

            var posts = new JsonStorageService(environment).ReadCollection<RantPost>("rantPosts");

            Assert.Equal(["職場"], Assert.Single(posts).HashTags);
        }
        finally
        {
            Directory.Delete(environment.ContentRootPath, recursive: true);
        }
    }

    [Fact]
    public void FileStorageRoundTripsTags()
    {
        var environment = new TestEnvironment();
        try
        {
            var storage = new JsonStorageService(environment);
            storage.WriteCollection("rantPosts", new List<RantPost> { new() { Id = "rant_new", HashTags = ["感情"] } });

            Assert.Equal(["感情"], Assert.Single(storage.ReadCollection<RantPost>("rantPosts")).HashTags);
        }
        finally
        {
            if (Directory.Exists(environment.ContentRootPath))
                Directory.Delete(environment.ContentRootPath, recursive: true);
        }
    }

    private sealed class TestEnvironment : IWebHostEnvironment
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
