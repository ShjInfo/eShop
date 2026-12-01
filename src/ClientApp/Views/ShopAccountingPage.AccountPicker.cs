using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public abstract partial class ShopAccountingPage
{
    protected async Task<ShopAccountingAccount> ShowAccountPickerAsync(ShopAccountingAccount[] accounts, ShopAccountingAccount current,
        CancellationToken ct, bool forQuery = false, Action clear = null, Button returnFocus = null)
    {
        var chosen = new TaskCompletionSource<ShopAccountingAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new SearchBar { Placeholder = "输入科目编码或名称", AutomationId = "VoucherAccountSearch" };
        var list = new VerticalStackLayout { Spacing = 0 };
        search.FontSize = BusinessPageTypography.BodySize;
        var hint = new Label { Text = "输入编码或名称可缩小范围。", FontSize = BusinessPageTypography.CaptionSize, TextColor = Colors.Gray };
        var panel = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            HeightRequest = 540,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(BusinessPageTypography.Section("选择会计科目"));
        var close = new Button
        {
            Text = "×",
            FontSize = 20,
            WidthRequest = 38,
            HeightRequest = 34,
            MinimumHeightRequest = 34,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            AutomationId = "VoucherAccountClose"
        };
        close.SetAppThemeColor(Button.TextColorProperty, Colors.Black, Colors.White);
        SemanticProperties.SetDescription(close, "关闭科目选择");
        header.Add(close, 1, 0);
        panel.Add(header);
        panel.Add(search, 0, 1);
        panel.Add(new ScrollView { Content = list }, 0, 2);
        var footer = new VerticalStackLayout { Spacing = 6, Children = { hint } };
        panel.Add(footer, 0, 3);
        var modal = new VoucherModal(PageSurface, panel, ct, () => chosen.TrySetResult(null));
        if (clear is not null)
        {
            var all = new Button { Text = "全部科目", FontSize = BusinessPageTypography.BodySize };
            all.Clicked += (_, _) => { clear(); modal.Close(); };
            footer.Children.Add(all);
        }

        void Finish(ShopAccountingAccount account)
        {
            chosen.TrySetResult(account);
            modal.Close();
        }
        close.Clicked += (_, _) => modal.Close();

        void Render(string term)
        {
            list.Children.Clear();
            var matches = accounts
                .Where(account => AccountMatches(account, term))
                .ToArray();
            hint.Text = matches.Length == 0
                ? "没有匹配的科目，请调整关键词。"
                : $"共 {matches.Length} 个科目；输入编码或名称可缩小范围。";
            foreach (var account in matches.Take(200))
            {
                var annotations = forQuery
                    ? $" · {(account.Direction == 1 ? "借" : "贷")}{(account.IsActive ? "" : " · 停用")}"
                    : account.Auxiliary is { Length: > 0 } auxiliary ? $" · {ShopFinanceVouchersView.AuxiliaryName(auxiliary)}" : "";
                var item = new Button
                {
                    Text = $"{account.AccountCode}  {account.Name}{annotations}{(current?.Id == account.Id ? " · 当前" : "")}",
                    FontSize = BusinessPageTypography.BodySize,
                    HorizontalOptions = LayoutOptions.Fill,
                    BackgroundColor = Colors.Transparent
                };
                item.SetAppThemeColor(Button.TextColorProperty, Colors.Black, Colors.White);
                item.Clicked += (_, _) => Finish(account);
                list.Children.Add(item);
            }
            if (matches.Length > 200)
                list.Children.Add(new Label { Text = "仅显示前 200 个科目，请输入编码或名称继续筛选。", FontSize = BusinessPageTypography.CaptionSize, TextColor = Colors.Gray, Padding = new Thickness(8, 10) });
        }

        search.TextChanged += (_, _) => Render(search.Text?.Trim() ?? "");
        search.SearchButtonPressed += (_, _) => Render(search.Text?.Trim() ?? "");
        Render("");
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(120), () =>
        {
            if (modal.Parent is not null && (!forQuery || DeviceInfo.Platform != DevicePlatform.Android))
                search.Focus();
        });
        var result = await chosen.Task;
        modal.Close();
        if (!ct.IsCancellationRequested)
            returnFocus?.Focus();
        return result;
    }

    internal static bool AccountMatches(ShopAccountingAccount account, string term) =>
        string.IsNullOrWhiteSpace(term) || account.AccountCode.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase) ||
        account.Name.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase);
}
