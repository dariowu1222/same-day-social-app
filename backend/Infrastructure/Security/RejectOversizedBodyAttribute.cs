using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SameDaySocialApp.Application.Dto;

namespace SameDaySocialApp.Infrastructure.Security;

/// <summary>
/// 內容太大的請求，在開始讀之前就退回。
///
/// 為什麼不只靠 [RequestSizeLimit]：那個上限是在「讀到一半發現超過」時丟例外，
/// 例外會一路往上冒，被請求紀錄連同整段堆疊寫下來——一個請求換來一百多行紀錄。
/// 對不用登入的端點來說，這等於送給外面的人一個灌爆紀錄的方法，
/// 而大小上限本來就是為了防這件事。
///
/// 這裡看的是請求自己宣告的長度（Content-Length）。宣告超過上限的直接回 413；
/// 有內容卻不宣告長度的（分塊傳輸）回 411——瀏覽器送 JSON 一定會帶長度，
/// 不帶的不是正常的 App。[RequestSizeLimit] 仍然要掛著當最後一道。
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RejectOversizedBodyAttribute(int maxBytes) : Attribute, IResourceFilter
{
    public int MaxBytes { get; } = maxBytes;

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var request = context.HttpContext.Request;
        var length = request.ContentLength;

        if (length > MaxBytes)
        {
            context.Result = new ObjectResult(ApiResponse<object>.Fail("PAYLOAD_TOO_LARGE", "內容太大"))
            {
                StatusCode = StatusCodes.Status413PayloadTooLarge,
            };
            return;
        }

        var mayHaveBody = context.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? false;
        if (length is null && mayHaveBody)
        {
            context.Result = new ObjectResult(ApiResponse<object>.Fail("LENGTH_REQUIRED", "請求沒有說明內容長度"))
            {
                StatusCode = StatusCodes.Status411LengthRequired,
            };
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
