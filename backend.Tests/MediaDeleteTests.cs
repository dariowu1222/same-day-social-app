using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SameDaySocialApp.Infrastructure.Media;
using Xunit;

namespace SameDaySocialApp.Tests;

/// <summary>
/// Storage 刪除（2026-12-01 P0）：只刪自家 bucket 的檔案，外部網址、data:、可疑路徑一律略過。
/// </summary>
public sealed class MediaDeleteTests
{
    private const string Prefix = "https://proj.supabase.co/storage/v1/object/public/media/";

    [Fact]
    public async Task OnlyOwnUrlsAreSentAndInOneDeleteRequest()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        var storage = Storage(handler);

        var ok = await storage.DeleteAsync([
            $"{Prefix}rants/0cc175b9c0f1b6a831c399e269772661.jpg",
            $"{Prefix}rants/thumbs/0cc175b9c0f1b6a831c399e269772661.jpg?v=1",
            $"{Prefix}rants/0cc175b9c0f1b6a831c399e269772661.jpg",                       // 重複
            "https://elsewhere.example/rants/92eb5ffee6ae2fec3ad71c777531578f.jpg",      // 別人的
            "data:image/png;base64,AAAA",                 // 舊的 base64
            $"{Prefix}../secrets.txt",                    // 想跳出 bucket
        ]);

        Assert.True(ok);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("https://proj.supabase.co/storage/v1/object/media", request.Uri);
        Assert.Equal(["rants/0cc175b9c0f1b6a831c399e269772661.jpg", "rants/thumbs/0cc175b9c0f1b6a831c399e269772661.jpg"], request.Prefixes);
        Assert.Equal("Bearer", request.Scheme);
    }

    [Fact]
    public async Task NothingOfOursMeansNoRequest()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);

        Assert.True(await Storage(handler).DeleteAsync(["https://elsewhere.example/x.jpg"]));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AStorageErrorIsReportedAsFailure()
    {
        Assert.False(await Storage(new CapturingHandler(HttpStatusCode.InternalServerError)).DeleteAsync([$"{Prefix}chats/9dd4e461268c8034f5c8564e155c67a6.jpg"]));
    }

    [Fact]
    public async Task UnconfiguredStorageHasNothingToDelete()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        var storage = new SupabaseMediaStorage(new Factory(handler), Options.Create(new MediaOptions()));

        Assert.True(await storage.DeleteAsync([$"{Prefix}chats/9dd4e461268c8034f5c8564e155c67a6.jpg"]));
        Assert.Empty(handler.Requests);
    }

    private static SupabaseMediaStorage Storage(HttpMessageHandler handler)
        => new(new Factory(handler), Options.Create(new MediaOptions
        {
            SupabaseUrl = "https://proj.supabase.co",
            ServiceKey = "test-key",
            Bucket = "media",
        }));

    private sealed record Captured(HttpMethod Method, string Uri, string[] Prefixes, string? Scheme);

    private sealed class CapturingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var prefixes = doc.RootElement.TryGetProperty("prefixes", out var p)
                ? p.EnumerateArray().Select(x => x.GetString()!).ToArray()
                : [];
            Requests.Add(new Captured(request.Method, request.RequestUri!.ToString(), prefixes, request.Headers.Authorization?.Scheme));
            return new HttpResponseMessage(status) { Content = new StringContent("[]") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
