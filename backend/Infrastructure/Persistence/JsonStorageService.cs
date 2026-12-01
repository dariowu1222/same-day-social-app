using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SameDaySocialApp.Infrastructure.Persistence;

public sealed class JsonStorageService
{
    private readonly string dataPath;
    private readonly JsonSerializerOptions jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { KeepIgnoredPropertiesInFiles } },
    };

    /// <summary>
    /// 標了 [JsonIgnore] 的欄位（例如 RantPost.UserId、IsHidden）是「不往 API 回應送」，不是「不用存」。
    /// 檔案模式的存檔以前也吃同一個屬性，作者 id 根本存不進檔案，樹洞列表又會濾掉作者不在的貼文——
    /// 檔案模式的樹洞牆因此永遠是空的。這裡只在存檔用的序列化設定把這些欄位加回來；
    /// API 用的是另一套設定，回應照樣不帶這些欄位。
    /// </summary>
    private static void KeepIgnoredPropertiesInFiles(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        foreach (var property in typeInfo.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() == null) continue;
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0) continue;

            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            // 有的版本會把忽略的欄位留在清單裡、只是拿掉讀寫；有的直接不放。兩種都補回來。
            var info = typeInfo.Properties.FirstOrDefault(x => x.Name == name);
            if (info == null)
            {
                info = typeInfo.CreateJsonPropertyInfo(property.PropertyType, name);
                typeInfo.Properties.Add(info);
            }
            info.Get = property.GetValue;
            info.Set = property.SetValue;
            info.ShouldSerialize = null;
        }
    }

    public const string DataPathKey = "Storage:JsonDataPath";

    /// <summary>
    /// 檔案模式的資料夾。預設是 backend/Data（跟以前一樣）；可以用 Storage:JsonDataPath 指到別的地方，
    /// 相對路徑以 ContentRoot 為準。
    ///
    /// 為什麼要能改：backend/Data 底下的 json 有進 git，付費分支用檔案模式測試時，
    /// 假購買與測試帳號會直接寫進受追蹤的檔案，很容易跟著 commit 合回 main（品管 2026-11-29）。
    /// paid-local 腳本把它指到不受追蹤的 Data.paid-local。
    /// </summary>
    public JsonStorageService(IWebHostEnvironment environment, IConfiguration? configuration = null)
    {
        var configured = configuration?[DataPathKey];
        dataPath = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(environment.ContentRootPath, "Data")
            : Path.GetFullPath(configured, environment.ContentRootPath);
        Directory.CreateDirectory(dataPath);
    }

    public string DataPath => dataPath;

    public List<T> ReadCollection<T>(string name)
    {
        var path = GetPath(name);
        if (!File.Exists(path))
        {
            File.WriteAllText(path, "[]");
            return [];
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<T>>(json, jsonOptions) ?? [];
    }

    public void WriteCollection<T>(string name, List<T> data)
    {
        File.WriteAllText(GetPath(name), JsonSerializer.Serialize(data, jsonOptions));
    }

    public T InsertOne<T>(string name, T item)
    {
        var data = ReadCollection<T>(name);
        data.Add(item);
        WriteCollection(name, data);
        return item;
    }

    public T? UpdateOne<T>(string name, string id, Action<T> update) where T : class
    {
        var data = ReadCollection<T>(name);
        var item = data.FirstOrDefault(x => GetId(x) == id);
        if (item == null)
        {
            return null;
        }

        update(item);
        WriteCollection(name, data);
        return item;
    }

    public bool DeleteOne<T>(string name, string id)
    {
        var data = ReadCollection<T>(name);
        var before = data.Count;
        data.RemoveAll(x => GetId(x) == id);
        if (data.Count == before) return false;
        WriteCollection(name, data);
        return true;
    }

    public T? FindById<T>(string name, string id) where T : class
    {
        return ReadCollection<T>(name).FirstOrDefault(x => GetId(x) == id);
    }

    private string GetPath(string name)
    {
        return Path.Combine(dataPath, $"{name}.json");
    }

    private static string? GetId<T>(T item)
    {
        return item?.GetType().GetProperty("Id")?.GetValue(item)?.ToString();
    }
}
