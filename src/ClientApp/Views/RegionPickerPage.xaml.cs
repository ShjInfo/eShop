using eShop.ClientApp.ViewModels;

namespace eShop.ClientApp.Views;

public partial class RegionPickerPage : ContentPage
{
    private readonly Action<RegionOption> _selected;
    public RegionPickerPage(string title, IReadOnlyList<RegionOption> options, Action<RegionOption> selected)
    {
        _selected = selected;
        Title = title;
        InitializeComponent();
        PickerTitle.Text = title;
        Regions.ItemsSource = options;
    }

    private async void OnRegionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is RegionOption option)
        {
            _selected(option);
            await Navigation.PopModalAsync();
        }
    }
    private async void OnCancelClicked(object sender, EventArgs e) => await Navigation.PopModalAsync();
}
