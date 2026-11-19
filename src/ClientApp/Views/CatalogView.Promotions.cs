namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private void SchedulePromotionRefresh()
    {
        _promotionTimer?.Stop();
        if (!_catalogVisible) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var product in _viewModel.Products) product.RefreshPromotion(now);
        var next = _viewModel.Products.Select(product => product.NextPromotionChange)
            .Where(value => value.HasValue).Min();
        if (next is null) return;
        if (_promotionTimer is null)
        {
            _promotionTimer = Dispatcher.CreateTimer();
            _promotionTimer.IsRepeating = false;
            _promotionTimer.Tick += (_, _) => SchedulePromotionRefresh();
        }
        _promotionTimer.Interval = TimeSpan.FromMilliseconds(
            Math.Clamp((next.Value - now).TotalMilliseconds + 50, 100, TimeSpan.FromDays(1).TotalMilliseconds));
        _promotionTimer.Start();
    }
}
