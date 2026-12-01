using System.Globalization;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public sealed record WebBusinessPeriod(string Start, string End);
public sealed record WebBusinessDay(int DayOfWeek, WebBusinessPeriod[] Periods);
public sealed record WebBusinessException(DateOnly Date, WebBusinessPeriod[] Periods);
public sealed record WebBusinessHours(bool Enabled, string TimeZoneId, WebBusinessDay[] Weekly,
    WebBusinessException[] Exceptions, long Revision = 0)
{
    public static WebBusinessHours FromForm(IFormCollection form, long revision)
    {
        if (Single("EditorVersion") != "2") throw new ArgumentException("配置页面已更新，请刷新后重新设置作息。");
        var weekly = Enumerable.Range(0, 7).Select(day => new WebBusinessDay(day, Periods($"Day{day}"))).ToArray();
        var rows = form["ExceptionRows"].ToArray();
        if (rows.Length > 366 || rows.Distinct(StringComparer.Ordinal).Count() != rows.Length)
            throw new ArgumentException("日期例外不能重复，最多添加 366 个。");
        var exceptions = rows.Select(row =>
        {
            if (row is null || row.Length > 6 || !int.TryParse(row, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0)
                throw new ArgumentException("日期例外无效，请重新打开页面。");
            var prefix = $"Exception{row}";
            if (!DateOnly.TryParseExact(Single(prefix + ".Date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new ArgumentException("请为每项日期例外选择有效日期。");
            return new WebBusinessException(date, Periods(prefix));
        }).ToArray();
        return new(form["Enabled"] == "true", Single("TimeZoneId"), weekly, exceptions, revision);

        string Single(string name) => form[name] is { Count: 1 } value ? value[0] ?? "" : throw new ArgumentException("作息设置不完整，请刷新页面后重新选择。");
        WebBusinessPeriod[] Periods(string prefix)
        {
            switch (Single(prefix + ".Mode"))
            {
                case "closed": return [];
                case "all-day": return [new("00:00", "24:00")];
                case "periods": break;
                default: throw new ArgumentException("请选择休息、全天营业或指定时段。");
            }
            var starts = form[prefix + ".Start"];
            var ends = form[prefix + ".End"];
            if (starts.Count is < 1 or > 8 || starts.Count != ends.Count) throw new ArgumentException("每天请选择一至八个完整营业时段。");
            return Enumerable.Range(0, starts.Count).Select(index =>
            {
                if (!TimeOnly.TryParseExact(starts[index], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                    !TimeOnly.TryParseExact(ends[index], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new ArgumentException("请选择完整的开始时间和结束时间。");
                return new WebBusinessPeriod(starts[index]!, ends[index] == "00:00" ? "24:00" : ends[index]!);
            }).ToArray();
        }
    }

    public static WebStoreScope OperationScope(WebWorkspace state, string subject)
    {
        if (state.OperationsError is { } error) throw new WebWorkspaceException(System.Net.HttpStatusCode.ServiceUnavailable,error);
        if (state.OperationShop is not { CanManage: true, Role: "Owner" } shop)
            throw new WebWorkspaceException(System.Net.HttpStatusCode.Forbidden,"请由本店店主登录后配置作息。");
        return new(subject,shop.Id,shop.Name);
    }
}
