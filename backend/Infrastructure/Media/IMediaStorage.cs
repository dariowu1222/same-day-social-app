namespace SameDaySocialApp.Infrastructure.Media;

/// <summary>
/// 媒體物件儲存抽象。今天的實作是 Supabase Storage；
/// 將來要換 Cloudflare R2 / AWS S3 只需新增 adapter，不動其他程式碼。
/// </summary>
public interface IMediaStorage
{
    bool IsConfigured { get; }

    /// <summary>
    /// 這個儲存體發出來的公開網址前綴（結尾含 /）。未設定時為空字串。
    /// 寫入端用它判斷一個網址是不是自家的（見 MediaUrlPolicy）。
    /// </summary>
    string PublicUrlPrefix { get; }

    /// <summary>
    /// 上傳位元組，回傳可公開存取的 URL。
    /// 路徑完全由伺服器決定（白名單前綴 + 新的 GUID），呼叫端無法影響。
    /// </summary>
    Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, CancellationToken ct = default);

    /// <summary>
    /// 上傳並在檔名裡簽上上傳者（見 MediaOwnership）。之後發文、回應、聊天、換大頭照時，
    /// 用 IsUploadedBy 確認網址是本人上傳的。預設實作退回不簽名的上傳（測試用的假儲存體）。
    /// </summary>
    Task<string> UploadAsync(MediaFolder folder, byte[] bytes, string contentType, string ownerId, CancellationToken ct = default)
        => UploadAsync(folder, bytes, contentType, ct);

    /// <summary>這個自家網址是不是這個人上傳的。預設實作一律算是（測試用的假儲存體）。</summary>
    bool IsUploadedBy(string url, string userId) => true;

    /// <summary>
    /// 刪除這些網址對應的檔案。不是自家網址的（外部、data:、別的 bucket）略過，不算失敗；
    /// 檔案本來就不在也不算失敗。回傳 false＝儲存體回了錯誤，呼叫端要留著資料列、下次重試。
    /// 預設實作什麼都不做（測試與未設定儲存體時用）。
    /// </summary>
    Task<bool> DeleteAsync(IReadOnlyCollection<string> urls, CancellationToken ct = default) => Task.FromResult(true);

    /// <summary>
    /// 列出某個資料夾底下的檔案（不含子資料夾本身）。孤兒檔盤點用。預設實作回空清單。
    /// </summary>
    Task<IReadOnlyList<StoredMediaObject>> ListAsync(string prefix, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<StoredMediaObject>>([]);
}

/// <summary>儲存體裡的一個檔案。Path 是 bucket 內的路徑（例如 rants/abc.jpg），Url 是公開網址。</summary>
public sealed record StoredMediaObject(string Path, string Url, long Bytes, DateTimeOffset? CreatedAt);
