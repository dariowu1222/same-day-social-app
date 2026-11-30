using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Domain.Entities;

namespace SameDaySocialApp.Application.Billing;

/// <summary>
/// 樹洞貼文與回應帶上作者套用的分身造型（UI 規格 4.5：「貼文與回應要帶作者套用的分身造型 id，讓別人看得到造型」）。
///
/// 做成結果篩選器而不是改每一支 action：樹洞回傳貼文的端點很多（列表、詳情、按愛心、回應、收回……），
/// 漏了任何一支，那個畫面的造型就會閃回預設款。只有付費功能開啟時才註冊這個篩選器，
/// 關閉時回應跟 main 一模一樣（AvatarStyle 是 null、不出現在 JSON）。
///
/// 用預設款的人不帶這個欄位。作者刪掉的貼文 UserId 是空的，自然沒有造型。
/// </summary>
public sealed class RantAppearanceResultFilter(AppearanceService appearance) : IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var posts = context.Result switch
        {
            ObjectResult { Value: ApiResponse<RantPost> { Data: { } one } } => [one],
            ObjectResult { Value: ApiResponse<List<RantPost>> { Data: { } many } } => many,
            _ => null,
        };

        if (posts is { Count: > 0 })
        {
            Apply(posts, appearance);
        }

        await next();
    }

    internal static void Apply(IReadOnlyCollection<RantPost> posts, AppearanceService appearance)
    {
        var replies = posts.SelectMany(x => Flatten(x.Replies)).ToList();
        var styles = appearance.AvatarStylesOf(
            posts.Select(x => x.UserId).Concat(replies.Select(x => x.UserId)).ToList());
        if (styles.Count == 0) return;

        foreach (var post in posts)
        {
            if (styles.TryGetValue(post.UserId, out var style)) post.AvatarStyle = style;
        }
        foreach (var reply in replies)
        {
            if (styles.TryGetValue(reply.UserId, out var style)) reply.AvatarStyle = style;
        }
    }

    private static IEnumerable<RantReply> Flatten(IEnumerable<RantReply> replies)
        => replies.SelectMany(x => new[] { x }.Concat(Flatten(x.Replies)));
}
