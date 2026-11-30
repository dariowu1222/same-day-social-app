using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace SameDaySocialApp.Application.Billing;

/// <summary>標在只有付費功能開啟時才存在的 controller 上。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PaidOptionsOnlyAttribute : Attribute;

/// <summary>
/// 標在只有假金流才存在的 controller 上（模擬取消、續訂失敗、到期這類測試按鈕）。
/// 真金流（Provider=GooglePlay）時路由根本不存在，不是回 404——品管 2026-11-29 要求。
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FakePaymentsOnlyAttribute : Attribute;

/// <summary>
/// 付費功能關閉時，標了 [PaidOptionsOnly] 的 controller 不會被註冊。
///
/// 為什麼不是在每個動作裡檢查開關、關閉時回 404：那樣路由還在，只是回應改了——
/// 回應的格式、需要登入與否、速率限制都跟「真的沒有這條路」不一樣，看得出這裡藏了東西。
/// 這裡直接讓它不存在，關閉時的 API 跟 main 完全相同。
/// </summary>
public sealed class PaidOptionsControllerFeatureProvider(bool paidOptionsEnabled, bool fakePayments) : ControllerFeatureProvider
{
    protected override bool IsController(TypeInfo typeInfo)
        => base.IsController(typeInfo)
           && (paidOptionsEnabled || typeInfo.GetCustomAttribute<PaidOptionsOnlyAttribute>() == null)
           && ((paidOptionsEnabled && fakePayments) || typeInfo.GetCustomAttribute<FakePaymentsOnlyAttribute>() == null);

    /// <summary>換掉 MVC 預設的 controller 探索，改用這一個。</summary>
    public static void Install(ApplicationPartManager manager, PaidOptionsOptions options)
    {
        foreach (var existing in manager.FeatureProviders.OfType<ControllerFeatureProvider>().ToList())
        {
            manager.FeatureProviders.Remove(existing);
        }
        manager.FeatureProviders.Add(new PaidOptionsControllerFeatureProvider(options.Enabled, options.UsesFakePayments));
    }
}
