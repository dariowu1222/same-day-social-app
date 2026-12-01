using System.Net;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Infrastructure.Media;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// 只接受自己上傳的媒體檔（2026-12-01，t_mx4lj0vibgvr）：檔名裡簽了上傳者，
/// 發文、回應、聊天、換大頭照時重算一次。以前只檢查網址是不是自家 Storage，
/// 任何人都能把別人的照片網址放進自己的貼文。
/// </summary>
public sealed class MediaOwnershipTests
{
    private const string Prefix = "https://proj.supabase.co/storage/v1/object/public/media/";

    [Fact]
    public async Task WhatIUploadIsMineAndNobodyElses()
    {
        var (storage, handler) = Storage();

        var url = await storage.UploadAsync(MediaFolder.Rants, Jpeg, "image/jpeg", "user_a");

        Assert.StartsWith(Prefix + "rants/", url);
        Assert.True(MediaPaths.IsValid(MediaPaths.FromUrl(url)));   // 還是 32 碼十六進位，P0 的嚴格格式照樣認得
        Assert.DoesNotContain("user_a", handler.LastUri);            // 網址裡沒有使用者 id（樹洞是匿名的）
        Assert.True(storage.IsUploadedBy(url, "user_a"));
        Assert.False(storage.IsUploadedBy(url, "user_b"));
        Assert.True(storage.IsUploadedBy(url + "?v=2", "user_a"));
    }

    [Fact]
    public async Task EveryUploadGetsADifferentName()
    {
        var (storage, _) = Storage();
        var a = await storage.UploadAsync(MediaFolder.Chats, Jpeg, "image/jpeg", "user_a");
        var b = await storage.UploadAsync(MediaFolder.Chats, Jpeg, "image/jpeg", "user_a");
        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData("rants/0123456789abcdef0123456789abcdef.jpg")]   // 簽章上線前的舊檔（純隨機 GUID）
    [InlineData("rants/thumbs/0123456789abcdef0123456789abcdef.jpg")]
    [InlineData("rants%2F0123456789abcdef0123456789abcdef.jpg")] // 變形
    public void OldOrMangledFilesAreNobodysForNewContent(string path)
    {
        var (storage, _) = Storage();
        Assert.False(storage.IsUploadedBy(Prefix + path, "user_a"));
    }

    [Fact]
    public async Task ChangingAnyCharacterBreaksTheSignature()
    {
        var (storage, _) = Storage();
        var url = await storage.UploadAsync(MediaFolder.Avatars, Jpeg, "image/jpeg", "user_a");
        var at = url.LastIndexOf('.') - 1;
        var tampered = url[..at] + (url[at] == '0' ? '1' : '0') + url[(at + 1)..];
        Assert.False(storage.IsUploadedBy(tampered, "user_a"));
    }

    [Fact]
    public async Task ADifferentServiceKeySignsDifferently()
    {
        var (storage, _) = Storage("key-1");
        var (other, _) = Storage("key-2");
        var url = await storage.UploadAsync(MediaFolder.Rants, Jpeg, "image/jpeg", "user_a");
        Assert.False(other.IsUploadedBy(url, "user_a"));
    }

    [Fact]
    public async Task ThePolicyOnlyLetsTheUploaderUseIt()
    {
        var (storage, _) = Storage();
        var policy = new MediaUrlPolicy(storage);
        var url = await storage.UploadAsync(MediaFolder.Chats, Jpeg, "image/jpeg", "user_a");

        Assert.True(policy.IsOwnedBy(url, "user_a"));
        Assert.False(policy.IsOwnedBy(url, "user_b"));
        Assert.False(policy.IsOwnedBy(url, null));
        Assert.True(policy.IsAllowedAsMessage(url, "user_a"));
        Assert.False(policy.IsAllowedAsMessage(url, "user_b"));
        Assert.True(policy.IsAllowedAsMessage("看這張 " + url, "user_b"));   // 純文字裡貼連結不受影響
        Assert.False(policy.IsOwnedBy("https://evil.example/storage/v1/object/public/media/" + url[Prefix.Length..], "user_a"));
    }

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0];

    private static (SupabaseMediaStorage, OkHandler) Storage(string key = "test-key")
    {
        var handler = new OkHandler();
        return (new SupabaseMediaStorage(new Factory(handler), Options.Create(new MediaOptions
        {
            SupabaseUrl = "https://proj.supabase.co",
            ServiceKey = key,
            Bucket = "media",
        })), handler);
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        public string LastUri { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUri = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
