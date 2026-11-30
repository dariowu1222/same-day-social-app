namespace SameDaySocialApp.Infrastructure.Persistence.Models;

/// <summary>
/// 一個人目前套用的外觀，每個類別一列（主題、螢火蟲、聊天背景、樹洞分身造型）。
/// 存在後端而不是只存在裝置上：換手機或多台裝置都套用同一個樣子。
/// 沒有列＝用預設（免費的第一款）。
/// </summary>
public sealed class UserAppearanceRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Type { get; set; } = "";
    public string ItemId { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}
