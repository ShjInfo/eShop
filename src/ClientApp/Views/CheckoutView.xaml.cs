namespace eShop.ClientApp.Views;

public partial class CheckoutView
{
    public CheckoutView(CheckoutViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this, "返回购物车", title:"结算",mayLeave:()=>
        {
            if (viewModel.IsBusy) throw new InvalidOperationException("订单正在处理，请核对处理结果后再返回。");
            return Task.FromResult(true);
        });
    }
}
