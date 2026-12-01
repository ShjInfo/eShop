namespace eShop.ClientApp.Views;

internal static class LedgerPageNavigation
{
    internal static View Wrap(ContentPage page, View content, bool root = false, Func<View> headerAction = null) => TaskPageNavigation.Wrap(page, content,
        root ? "返回我的" : "返回", automationId: root ? "PersonalLedgerBack" : "LedgerPageBack", titleId: "LedgerPageTitle", headerAction: headerAction, backIconOnly: root);
}
