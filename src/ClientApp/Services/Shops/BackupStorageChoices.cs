using eShop.Shop.Backups;

namespace eShop.ClientApp.Services.Shops;

internal static class BackupStorageChoices
{
    // Legacy development fixture: its copy is on the same PC, not an independent backup device.
    internal const string LegacyTestDirectoryId = "approved:本机外部目录验收（非异机）";
    internal static bool IsTestDirectory(string id) => string.Equals(id, LegacyTestDirectoryId, StringComparison.Ordinal);
    internal static BackupDestination[] Connected(IEnumerable<BackupDestination> destinations) => destinations
        .Where(destination => destination.Available && !string.IsNullOrWhiteSpace(destination.Id) && !IsTestDirectory(destination.Id))
        .ToArray();
    internal static BackupDestination[] Options(IEnumerable<BackupDestination> destinations) =>
        [new("", "仅保存在本机", true, null), .. Connected(destinations)];
}
