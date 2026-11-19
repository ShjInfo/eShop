#if DEBUG && WINDOWS
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views.Templates;

namespace eShop.ClientApp.Views.Development;

// Process-local visual fixture: uses the production card without reading or writing backend data.
public sealed class CatalogPreviewPage : ContentPage
{
    public CatalogPreviewPage()
    {
        Title = "商品优惠样式预览";
        BackgroundColor = Color.FromArgb("#F5F6F7");
        var cases = Services.Catalog.CatalogPreviewItems.Create(DateOnly.FromDateTime(DateTime.UtcNow));
        var cart = new Dictionary<int, int>();
        var singleUnits = 0;
        var bundleGroups = 0;
        var cartStatus = new Label { Text = "模拟购物车：单品 0 件、组合 0 组，实物共 0 件 · 可点击 + 验证", FontSize = 12,
            TextColor = Color.FromArgb("#247847") };
        var addCommand = new Command<CatalogItem>(item =>
        {
            if (item.Bundle is { } bundle)
            {
                bundleGroups++;
                foreach (var part in bundle.Components) cart[part.ProductId] = cart.GetValueOrDefault(part.ProductId) + part.Quantity;
            }
            else
            {
                singleUnits++;
                cart[item.Id] = cart.GetValueOrDefault(item.Id) + 1;
            }
            cartStatus.Text = $"模拟购物车：单品 {singleUnits} 件、组合 {bundleGroups} 组，实物共 {cart.Values.Sum()} 件 · " + string.Join("；", cart.Select(pair =>
                $"{cases.First(row => row.Id == pair.Key).Name} × {pair.Value}"));
        });
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 12,
            HorizontalOptions = LayoutOptions.Center };
        for (var i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(265)));
        for (var i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var i = 0; i < cases.Length; i++)
        {
            grid.Add(new ProductTemplate { BindingContext = cases[i], AddToCartCommand = addCommand }, i % 4, i / 4);
        }
        Content = new ScrollView { Content = new VerticalStackLayout
        {
            Padding = new Thickness(18, 10), Spacing = 10,
            Children =
            {
                new Label { Text = "商品优惠样式预览", FontSize = 22, FontAttributes = FontAttributes.Bold },
                new Label { Text = "模拟数据 · 券：可用券 · 组：组合价 · 尝：先尝后买 / 满意后付款 · 奖：购买可参与抽奖 · 倒计时：天数 + 时分秒",
                    FontSize = 12, TextColor = Color.FromArgb("#6B7280") },
                cartStatus,
                grid
            }
        }};
    }

}
#endif
