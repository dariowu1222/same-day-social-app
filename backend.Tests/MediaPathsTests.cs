using SameDaySocialApp.Infrastructure.Media;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>Storage 路徑只認上傳會產生的格式（判斷有人在用、刪檔、孤兒盤點共用）</summary>
public sealed class MediaPathsTests
{
    private const string G = "96d4976b516a16ac19d148f3b744eee1";

    [Theory]
    [InlineData("rants/" + G + ".jpg")]
    [InlineData("rants/thumbs/" + G + ".webp")]
    [InlineData("avatars/thumbs/" + G + ".png")]
    [InlineData("chats/" + G + ".m4a")]
    public void UploadShapedPathsAreValid(string path) => Assert.True(MediaPaths.IsValid(path));

    [Theory]
    [InlineData("rants%2F" + G + ".jpg")]
    [InlineData("rants//" + G + ".jpg")]
    [InlineData("rants/./" + G + ".jpg")]
    [InlineData("RANTS/" + G + ".jpg")]
    [InlineData("rants/" + G + ".JPG")]
    [InlineData("rants/" + G + ".jpg\n")]
    [InlineData("rants/" + G + ".exe")]
    [InlineData("other/" + G + ".jpg")]
    [InlineData("rants/thumbs/thumbs/" + G + ".jpg")]
    [InlineData("rants/abc.jpg")]
    [InlineData("")]
    public void AnythingElseIsNot(string path) => Assert.False(MediaPaths.IsValid(path));

    [Fact]
    public void UrlFieldsKeepOnlyTheExactPath()
    {
        Assert.Equal("rants/" + G + ".jpg", MediaPaths.FromUrl("https://x.supabase.co/storage/v1/object/public/media/rants/" + G + ".jpg?v=2"));
        Assert.Null(MediaPaths.FromUrl("https://x.supabase.co/storage/v1/object/public/media/rants%2F" + G + ".jpg"));
        Assert.Null(MediaPaths.FromUrl("data:image/png;base64,AAAA"));
    }

    [Fact]
    public void TextFindsEveryEmbeddedPath()
    {
        var text = "{\"a\":\"https://x/storage/v1/object/public/media/chats/" + G + ".jpg\",\"b\":\"[圖片] https://x/storage/v1/object/public/media/rants/thumbs/" + G + ".jpg?v=1\"}";
        Assert.Equal(["chats/" + G + ".jpg", "rants/thumbs/" + G + ".jpg"], MediaPaths.InText(text));
    }
}
