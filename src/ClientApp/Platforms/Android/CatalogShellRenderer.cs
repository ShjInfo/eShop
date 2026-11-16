using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using eShop.ClientApp.Views;

namespace eShop.ClientApp.Platforms.Android;

internal sealed class CatalogShellRenderer : ShellRenderer
{
    protected override IShellItemRenderer CreateShellItemRenderer(ShellItem shellItem) =>
        new CatalogShellItemRenderer(this);

    private sealed class CatalogShellItemRenderer(IShellContext context) : ShellItemRenderer(context)
    {
        protected override void OnTabReselected(ShellSection shellSection)
        {
            base.OnTabReselected(shellSection);
            if (DisplayedPage is CatalogView catalog) catalog.ReturnToPlatform();
        }
    }
}
