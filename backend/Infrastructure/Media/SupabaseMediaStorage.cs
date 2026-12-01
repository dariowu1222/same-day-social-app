using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SameDaySocialApp.Infrastructure.Media;

public sealed class SupabaseMediaStorage(IHttpClientFactory httpClientFactory, IOptions<MediaOptions> options) : IMediaStorage
{
    private readonly MediaOptions opt = options.Value;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(opt.SupabaseUrl)
        && !string.IsNullOrWhiteSpace(opt.ServiceKey)
        && !string.IsNullOrWhiteSpace(opt.Bucket);

    public string PublicUrlPrefix =>
        IsConfigured ? $"{opt.SupabaseUrl.TrimEnd('/')}/storage/v1/object/public/{opt.Bucket}/" : "";

    private byte[] OwnerKey => MediaOwnership.KeyFrom(opt.ServiceKey);

    /// <summary>不簽上傳者的舊入口：只剩介面相容用，正式的上傳都走帶 ownerId 的那個。</summary>
    public Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, CancellationToken ct = default)
        => UploadCoreAsync(folder, bytes, contentType, Guid.NewGuid().ToString("N"), ct);

    public Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, string ownerId, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("MEDIA_NOT_CONFIGURED");
        return UploadCoreAsync(folder, bytes, contentType, MediaOwnership.NewName(OwnerKey, ownerId), ct);
    }

    public bool IsUploadedBy(string url, string userId)
        => IsConfigured && MediaOwnership.IsOwnedBy(OwnerKey, PathOf(url), userId);

    private async Task<string> UploadCoreAsync(MediaFolder folder, byte[] bytes, string contentType, string name, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("MEDIA_NOT_CONFIGURED");
        }

        var extension = MediaContentTypes.ExtensionFor(contentType)
                        ?? throw new InvalidOperationException("MEDIA_TYPE_NOT_ALLOWED");

        var baseUrl = opt.SupabaseUrl.TrimEnd('/');

        // 路徑三段全部由伺服器決定：白名單前綴、新的檔名（隨機＋上傳者簽章，見 MediaOwnership）、白名單副檔名。
        // 檔名只有十六進位字元，三段合起來不含 /、#、?、. 以外的東西，
        // 所以不可能跳出 bucket，也不可能撞到既有的檔案。
        //
        // 刻意不把 userId 放進路徑：這個網址是公開的，而樹洞是匿名發文的地方，
        // 路徑裡有 user id 等於每張圖都附上作者是誰。
        var path = $"{MediaFolders.PrefixOf(folder)}/{name}{extension}";

        var client = httpClientFactory.CreateClient();
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        // 不帶 x-upsert：路徑是剛產生的 GUID，沒有既有物件要覆寫。
        // 留著的話，任何一個讓路徑可被影響的新漏洞都會從「多一個檔案」
        // 直接升級成「換掉別人的檔案」。
        using var req = new HttpRequestMessage(
            HttpMethod.Post, $"{baseUrl}/storage/v1/object/{opt.Bucket}/{path}")
        {
            Content = content,
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.ServiceKey);

        var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"MEDIA_UPLOAD_FAILED: {(int)res.StatusCode} {body}");
        }

        // public bucket 的公開讀取 URL
        return $"{PublicUrlPrefix}{path}";
    }

    /// <summary>
    /// 自家公開網址 → bucket 內路徑；不是自家網址、或路徑不是上傳時會產生的格式（MediaPaths）就回 null，
    /// 也就不會被刪。跟「判斷還有沒有人在用」走同一條規則。
    /// </summary>
    internal string? PathOf(string url)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(url) || !url.StartsWith(PublicUrlPrefix, StringComparison.Ordinal)) return null;
        var path = url[PublicUrlPrefix.Length..].Split('?', '#')[0];
        return MediaPaths.IsValid(path) ? path : null;
    }

    public async Task<bool> DeleteAsync(IReadOnlyCollection<string> urls, CancellationToken ct = default)
    {
        if (!IsConfigured) return true;
        var paths = urls.Select(PathOf).Where(p => p != null).Distinct().ToList();
        if (paths.Count == 0) return true;

        var client = httpClientFactory.CreateClient();
        // Supabase 一次刪多個：DELETE /object/{bucket}，body 是 {"prefixes": [...]}；
        // 不存在的路徑不會報錯，只是不出現在回傳清單裡。分批，避免單次請求太大。
        foreach (var chunk in paths.Chunk(500))
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"{opt.SupabaseUrl.TrimEnd('/')}/storage/v1/object/{opt.Bucket}")
            {
                Content = JsonContent.Create(new { prefixes = chunk }),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.ServiceKey);
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return false;
        }
        return true;
    }

    public async Task<IReadOnlyList<StoredMediaObject>> ListAsync(string prefix, CancellationToken ct = default)
    {
        if (!IsConfigured) return [];
        var client = httpClientFactory.CreateClient();
        var result = new List<StoredMediaObject>();
        const int page = 1000;
        for (var offset = 0; ; offset += page)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{opt.SupabaseUrl.TrimEnd('/')}/storage/v1/object/list/{opt.Bucket}")
            {
                Content = JsonContent.Create(new { prefix, limit = page, offset, sortBy = new { column = "name", order = "asc" } }),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.ServiceKey);
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"MEDIA_LIST_FAILED: {(int)res.StatusCode}");
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var items = doc.RootElement.EnumerateArray().ToList();
            foreach (var item in items)
            {
                // 子資料夾（例如 rants/thumbs）的 id 是 null，不是檔案
                if (!item.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null) continue;
                var name = item.GetProperty("name").GetString() ?? "";
                var path = $"{prefix.TrimEnd('/')}/{name}";
                long bytes = 0;
                if (item.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                    && meta.TryGetProperty("size", out var size) && size.TryGetInt64(out var n)) bytes = n;
                DateTimeOffset? created = item.TryGetProperty("created_at", out var c) && c.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(c.GetString(), out var when) ? when : null;
                result.Add(new StoredMediaObject(path, $"{PublicUrlPrefix}{path}", bytes, created));
            }
            if (items.Count < page) break;
        }
        return result;
    }
}
