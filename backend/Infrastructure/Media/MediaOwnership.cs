using System.Security.Cryptography;
using System.Text;

namespace SameDaySocialApp.Infrastructure.Media;

/// <summary>
/// 「這個檔是不是你上傳的」——檔名本身就是證明（2026-12-01，品管在 P0 驗收時發現）。
///
/// 以前發文、回應、聊天、換大頭照只檢查網址開頭是不是自家 Storage，
/// 任何人都能把別人的照片網址（公開看得到）放進自己的貼文。
///
/// 做法：檔名 32 碼十六進位 = 前 16 碼隨機 + 後 16 碼簽章，
/// 簽章 = HMAC-SHA256(金鑰, 上傳者 id + ":" + 前 16 碼) 的前 8 個位元組。
///   - 不用建表、不用改資料庫結構：查證只要重算一次
///   - 網址裡沒有使用者 id：樹洞是匿名的，路徑裡放 id 等於每張圖都附上作者是誰
///   - 仍然是 32 碼十六進位，MediaPaths 的嚴格格式、孤兒盤點都不用改
///   - 64 位元隨機 + 64 位元簽章：撞名與猜簽章都不實際
///
/// 金鑰從 Media:ServiceKey 衍生，不另外開環境變數。ServiceKey 輪替後，舊檔的簽章會對不上——
/// 影響只有「輪替前上傳、輪替後才送出」的那幾秒，已經發出去的貼文不受影響（只在寫入時檢查）。
/// </summary>
public static class MediaOwnership
{
    private const string Purpose = "tongpin-media-owner-v1";

    public static byte[] KeyFrom(string serviceKey)
        => SHA256.HashData(Encoding.UTF8.GetBytes($"{Purpose}|{serviceKey}"));

    /// <summary>給這個上傳者的新檔名（不含副檔名），32 碼小寫十六進位</summary>
    public static string NewName(byte[] key, string ownerId)
    {
        var random = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        return random + Sign(key, ownerId, random);
    }

    /// <summary>bucket 內路徑（例如 rants/xxxx.jpg）的檔名是不是這個人上傳時產生的</summary>
    public static bool IsOwnedBy(byte[] key, string? path, string? ownerId)
    {
        if (string.IsNullOrEmpty(ownerId) || !MediaPaths.IsValid(path)) return false;
        var name = path![(path.LastIndexOf('/') + 1)..path.LastIndexOf('.')];
        var expected = Sign(key, ownerId, name[..16]);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(name[16..]), Encoding.ASCII.GetBytes(expected));
    }

    private static string Sign(byte[] key, string ownerId, string random)
        => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{ownerId}:{random}")))[..16].ToLowerInvariant();
}
