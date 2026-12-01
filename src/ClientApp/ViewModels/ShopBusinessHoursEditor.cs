using System.Collections.ObjectModel;
using System.Globalization;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class BusinessHoursPeriodEditor : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NextDayNote))] private TimeSpan? _start;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NextDayNote))] private TimeSpan? _end;
    public string NextDayNote => Start is null || End is null ? "" : End == TimeSpan.Zero ? "至次日零点" : End < Start ? "次日结束" : "";
    public ShopBusinessPeriod Request()
    {
        if (Start is not { } start || End is not { } end || start < TimeSpan.Zero || start >= TimeSpan.FromDays(1) || end < TimeSpan.Zero || end >= TimeSpan.FromDays(1))
            throw new InvalidOperationException("请为每个营业时段选择开始和结束时间。");
        return new(TimeOnly.FromTimeSpan(start).ToString("HH:mm", CultureInfo.InvariantCulture),
            end == TimeSpan.Zero ? "24:00" : TimeOnly.FromTimeSpan(end).ToString("HH:mm", CultureInfo.InvariantCulture));
    }
    internal static BusinessHoursPeriodEditor Read(ShopBusinessPeriod period) => new()
    {
        Start = TimeOnly.ParseExact(period.Start, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan(),
        End = period.End == "24:00" ? TimeSpan.Zero : TimeOnly.ParseExact(period.End, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan()
    };
}

public partial class BusinessHoursDayEditor : ObservableObject
{
    public static readonly string[] Modes = ["休息", "全天营业", "指定时段"];
    public string Name { get; init; } = "";
    public int DayOfWeek { get; init; }
    public bool IsException { get; init; }
    [ObservableProperty] private DateTime? _date;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPeriods))] private int _mode;
    public bool HasPeriods => Mode == 2;
    public ObservableCollection<BusinessHoursPeriodEditor> Periods { get; } = [];
    internal event Action Changed;
    private bool _loading;

    public BusinessHoursDayEditor()
    {
        Periods.CollectionChanged += (_, args) =>
        {
            if (args.OldItems is not null) foreach (BusinessHoursPeriodEditor period in args.OldItems) period.PropertyChanged -= PeriodChanged;
            if (args.NewItems is not null) foreach (BusinessHoursPeriodEditor period in args.NewItems) period.PropertyChanged += PeriodChanged;
            if (!_loading) Changed?.Invoke();
        };
    }
    private void PeriodChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args) { if (!_loading) Changed?.Invoke(); }
    partial void OnDateChanged(DateTime? value) { if (!_loading) Changed?.Invoke(); }
    partial void OnModeChanged(int value)
    {
        if (value == 2 && Periods.Count == 0) AddPeriod();
        if (!_loading) Changed?.Invoke();
    }
    public void AddPeriod()
    {
        if (Periods.Count >= 8) throw new InvalidOperationException("每天最多添加八个营业时段。");
        Periods.Add(Periods.Count == 0 ? new() { Start = TimeSpan.FromHours(9), End = TimeSpan.FromHours(18) } : new());
    }
    public void RemovePeriod(BusinessHoursPeriodEditor period)
    {
        Periods.Remove(period);
        if (Periods.Count == 0) Mode = 0;
    }
    internal void Load(ShopBusinessPeriod[] periods)
    {
        _loading = true;
        try
        {
            foreach (var old in Periods) old.PropertyChanged -= PeriodChanged;
            Periods.Clear();
            foreach (var period in periods) Periods.Add(BusinessHoursPeriodEditor.Read(period));
            Mode = periods.Length == 0 ? 0 : periods is [{ Start: "00:00", End: "24:00" }] ? 1 : 2;
        }
        finally { _loading = false; }
    }
    public ShopBusinessPeriod[] Request() => Mode switch
    {
        0 => [], 1 => [new("00:00", "24:00")],
        2 when Periods.Count is >= 1 and <= 8 => Periods.Select(period => period.Request()).ToArray(),
        _ => throw new InvalidOperationException("请选择有效的营业安排和时段。")
    };
}
