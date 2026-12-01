using System.Text.Json;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerCategorySettings(string[] Favorites)
{
    public static LedgerCategorySettings Default => new(["餐饮", "交通", "日用购物", "居家", "医疗", "教育", "娱乐", "工资", "其他"]);
    public void Validate()
    {
        if (Favorites is null || Favorites.Length > 40 || Favorites.Any(x => string.IsNullOrWhiteSpace(x) || x != x.Trim() || x.Length > 50) || Favorites.Distinct(StringComparer.Ordinal).Count() != Favorites.Length)
            throw new FormatException("快捷分类最多40项，每项1至50字，不能重复。");
    }
    public string[] Suggestions(IEnumerable<LedgerEntry> entries) => Favorites.Concat(entries.OrderByDescending(x => x.OccurredAt).Select(x => x.Category)).Distinct(StringComparer.Ordinal).Take(50).ToArray();
}

public sealed class LedgerCategoryStore(string directory)
{
    private string PathFor(string owner) => Path.Combine(directory, LedgerEntry.Key("category-v1", owner) + ".json");
    public async Task<LedgerCategorySettings> ReadAsync(string owner)
    {
        var path = PathFor(owner);
        var result = File.Exists(path) ? JsonSerializer.Deserialize<LedgerCategorySettings>(await File.ReadAllTextAsync(path)) ?? throw new FormatException("分类配置无法读取。") : LedgerCategorySettings.Default;
        result.Validate(); return result;
    }
    public async Task SaveAsync(string owner, LedgerCategorySettings settings)
    {
        settings.Validate(); Directory.CreateDirectory(directory);
        var path = PathFor(owner); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
