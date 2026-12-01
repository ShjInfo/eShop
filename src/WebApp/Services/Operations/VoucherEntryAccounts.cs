using System.Text.Json.Nodes;

namespace eShop.WebApp.Services.Operations;

public sealed record VoucherEntryAccount(string Code, string Name, string Auxiliary);

// Shop accounting accounts for the manual voucher page. Only active leaf accounts can be posted.
public static class VoucherEntryAccounts
{
    public static VoucherEntryAccount[] Read(JsonNode? data)
    {
        var rows = data as JsonArray
            ?? (data as JsonObject)?["data"] as JsonArray
            ?? (data as JsonObject)?["items"] as JsonArray;
        if (rows is null)
            return [];
        return rows.OfType<JsonObject>()
            .Where(row => bool.TryParse(row["isActive"]?.ToString(), out var active) && active
                && bool.TryParse(row["isLeaf"]?.ToString(), out var leaf) && leaf)
            .Select(row => new VoucherEntryAccount(
                row["accountCode"]?.ToString() ?? "",
                row["name"]?.ToString() ?? "",
                row["auxiliary"]?.ToString() ?? ""))
            .Where(account => account.Code.Length > 0)
            .OrderBy(account => account.Code, StringComparer.Ordinal)
            .ToArray();
    }

    public static string AuxiliaryName(string? auxiliary)
    {
        if (string.IsNullOrWhiteSpace(auxiliary))
            return "";
        return string.Join("／", auxiliary.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part switch
            {
                "Customer" => "客户",
                "Supplier" => "供应商",
                "Product" => "商品",
                "Warehouse" => "仓库",
                "FundAccount" => "资金账户",
                "Platform" => "平台",
                "PlatformOrBank" => "平台／银行",
                "Employee" => "员工",
                "EmployeeOrCounterparty" => "员工／往来方",
                "Asset" => "资产",
                "Department" => "部门",
                "Tax" => "税项",
                "Order" => "订单",
                _ => part
            }));
    }
}
