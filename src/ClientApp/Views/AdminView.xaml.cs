namespace eShop.ClientApp.Views;

public partial class AdminView : ContentPageBase
{
    public AdminView() => InitializeComponent();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        var shell = Shell.Current as AppShell;
        RoleDescription.Text = shell?.IsPlatformAdmin == true && shell.IsShopAdmin == false
            ? "平台管理：审核店铺申请、建库任务、授权和审计"
            : "店铺管理：商品属性、规格组合和店铺运营配置";
    }

    private Task SaveAsync(string title, string name)
        => DisplayAlertAsync(title, $"已准备保存：{name}", "确定");

    private Task OnSaveCheckoutClicked(object sender, EventArgs e)
        => SaveAsync("结算属性", CheckoutNameEntry.Text ?? "未命名");

    private Task OnSaveProductAttributeClicked(object sender, EventArgs e)
        => SaveAsync("商品属性", ProductAttributeNameEntry.Text ?? "未命名");

    private Task OnSaveCombinationClicked(object sender, EventArgs e)
        => SaveAsync("属性组合", CombinationNameEntry.Text ?? "未命名");
}
