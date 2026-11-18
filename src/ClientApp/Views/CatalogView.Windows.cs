#if WINDOWS
using Microsoft.UI.Xaml;
using NativeAutomation = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private NavigationView _catalogNavigationView;
    private FrameworkElement _catalogRoot;
    private PointerEventHandler _catalogTabPointer;

    partial void AttachCatalogTab()
    {
        Dispatcher.Dispatch(() =>
        {
            if (Shell.Current?.CurrentPage != this) return;
            var root = (Window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window)?.Content as FrameworkElement
                ?? (Handler?.PlatformView as FrameworkElement)?.XamlRoot?.Content as FrameworkElement;
            if (root is null || ReferenceEquals(root, _catalogRoot)) return;

            DetachCatalogTab();
            _catalogRoot = root;
            _catalogTabPointer = OnCatalogTabPressed;
            _catalogRoot.AddHandler(UIElement.PointerPressedEvent, _catalogTabPointer, true);
            _catalogNavigationView = FindShellTabs(root);
            if (_catalogNavigationView is not null)
            {
                _catalogNavigationView.ItemInvoked += OnCatalogTabInvoked;
                _catalogNavigationView.BackRequested += OnCatalogBackRequested;
            }
        });
    }

    partial void DetachCatalogTab()
    {
        if (_catalogRoot is not null && _catalogTabPointer is not null)
            _catalogRoot.RemoveHandler(UIElement.PointerPressedEvent, _catalogTabPointer);
        if (_catalogNavigationView is not null)
        {
            _catalogNavigationView.ItemInvoked -= OnCatalogTabInvoked;
            _catalogNavigationView.BackRequested -= OnCatalogBackRequested;
        }
        _catalogRoot = null;
        _catalogTabPointer = null;
        _catalogNavigationView = null;
    }

    private void OnCatalogTabPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(_catalogRoot).Properties.IsLeftButtonPressed) return;
        for (var current = args.OriginalSource as DependencyObject; current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is not NavigationViewItem item) continue;
            if (IsCatalogTab(item)) _ = OpenCurrentShopPosAsync();
            break;
        }
    }

    private void OnCatalogTabInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item && IsCatalogTab(item))
            _ = OpenCurrentShopPosAsync();
    }

    private void OnCatalogBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) =>
        ReturnToPlatform();

    private bool IsCatalogTab(NavigationViewItem item) =>
        Shell.Current?.CurrentPage == this &&
        (IsCatalogTitle(NativeAutomation.GetName(item)) || IsCatalogTitle(item.Content?.ToString())
            || ContainsCatalogTitle(item));

    private static bool IsCatalogTitle(string text) => string.Equals(text, "CATALOG", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsCatalogTitle(DependencyObject root)
    {
        if (root is TextBlock label && IsCatalogTitle(label.Text)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ContainsCatalogTitle(VisualTreeHelper.GetChild(root, i))) return true;
        return false;
    }

    private static NavigationView FindShellTabs(DependencyObject root)
    {
        if (root is NavigationView tabs) return tabs;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindShellTabs(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
#endif
