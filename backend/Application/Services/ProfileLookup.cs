using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SameDaySocialApp.Domain.Entities;
using SameDaySocialApp.Infrastructure.Persistence;

namespace SameDaySocialApp.Application.Services;

/// <summary>讀一個人自己的個人資料（資料庫或 JSON 檔案模式都能用）。共同點拿來跟卡片比對。</summary>
public sealed class ProfileLookup(IServiceProvider services, JsonStorageService storage)
{
    private readonly AppDbContext? db = services.GetService<AppDbContext>();

    public User? Find(string userId)
    {
        if (db != null)
        {
            return db.Users.AsNoTracking().FirstOrDefault(x => x.Id == userId)?.ToDomain();
        }
        return storage.ReadCollection<User>("users").FirstOrDefault(x => x.Id == userId);
    }
}
