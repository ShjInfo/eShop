using Microsoft.Maui.Controls;

namespace eShop.ClientApp.Views;

public partial class ShopApplicationView : ContentPageBase
{
    private async void OnSaveDraftClicked(object sender,EventArgs e)
    {
        if (BindingContext is not ShopApplicationViewModel vm || !vm.SaveDraftCommand.CanExecute(null)) return;
        await vm.SaveDraftCommand.ExecuteAsync(null);
        await DisplayAlertAsync(vm.DraftSaved ? "草稿已保存" : "草稿未完成保存",vm.DraftSaved ? vm.DraftStatusText : vm.DraftError,"确定");
    }
    private async void OnSubmitApplicationClicked(object sender,EventArgs e)
    {
        if (BindingContext is not ShopApplicationViewModel vm || !vm.SubmitCommand.CanExecute(null)) return;
        await vm.SubmitCommand.ExecuteAsync(null);
        if (!string.IsNullOrEmpty(vm.SubmissionError))
        {
            await ApplicationScroll.ScrollToAsync(SubmissionFeedback,ScrollToPosition.MakeVisible,false);
            await DisplayAlertAsync(vm.SubmissionSaved ? "申请已保存" : "申请未完成提交",vm.SubmissionError,"确定");
        }
    }
    private bool _signingAgreement;
    private async void OnSignAgreementClicked(object sender,EventArgs e)
    {
        if (_signingAgreement || BindingContext is not ShopApplicationViewModel vm || !vm.CanSubmit) return;
        _signingAgreement = true;
        try
        {
            var page = new ShopAgreementSignatureView(signature => vm.AgreementSignature = signature);
            page.Disappearing += (_,_) => _signingAgreement = false;
            await Navigation.PushModalAsync(page);
        }
        catch (Exception ex) { _signingAgreement = false; await DisplayAlertAsync("签署协议",ex.Message,"确定"); }
    }
    private async void OnUploadSignedAgreementClicked(object sender,EventArgs e)
    {
        if (sender is not Button button || BindingContext is not ShopApplicationViewModel vm || !vm.CanSubmit) return;
        try { button.IsEnabled = false; var file = await ShopAgreementArchiveViewer.PickAsync(); if (file is not null) vm.SignedAgreementFile = file; }
        catch (Exception ex) { await DisplayAlertAsync("上传已签协议",ex.Message,"确定"); }
        finally { button.IsEnabled = true; }
    }
    private bool _selectingCategory;
    private async void OnPickCategoryClicked(object sender, EventArgs e)
    {
        if (_selectingCategory || BindingContext is not ShopApplicationViewModel vm || !vm.CanSubmit) return;
        _selectingCategory = true;
        try
        {
            var selector = new ShopCategorySelectionView(vm.Categories, category => vm.SelectedCategory = category);
            selector.Disappearing += (_,_) => _selectingCategory = false;
            await Navigation.PushModalAsync(selector);
        }
        catch (Exception) { _selectingCategory = false; await DisplayAlertAsync("店铺分类","分类选择页打开失败，请重试。","确定"); }
    }
    private async void OnPickImageClicked(object sender, EventArgs e)
    {
        if (sender is not Button button || BindingContext is not ShopApplicationViewModel vm || !vm.CanSubmit) return;
        try
        {
            button.IsEnabled = false;
            var image = await ShopApplicationImageViewer.PickAsync();
            if (image is null) return;
            switch (button.CommandParameter?.ToString())
            {
                case "logo": vm.Logo = image; break;
                case "license": vm.BusinessLicense = image; break;
                case "storefront": vm.Storefront = image; break;
            }
        }
        catch (Exception ex) { await DisplayAlertAsync("选择图片", ex.Message, "确定"); }
        finally { button.IsEnabled = true; }
    }

    private async void OnPickLocationClicked(object sender, EventArgs e)
    {
        var vm = (ShopApplicationViewModel)BindingContext;
        try
        {
            var picker = new ShopLocationPickerView(vm.MapUrl);
            await Navigation.PushModalAsync(picker);
            var result = await picker.Selection;
            if (result is { } point) { vm.Latitude = point.Latitude; vm.Longitude = point.Longitude; }
        }
        catch (Exception) { await DisplayAlertAsync("地图", "地图打开失败，请检查网络后重试。", "确定"); }
    }

    private async void OnViewAgreementClicked(object sender, EventArgs e) => await OpenAgreementAsync(false);
    private async void OnDownloadAgreementClicked(object sender, EventArgs e) => await OpenAgreementAsync(true);
    private async Task OpenAgreementAsync(bool download)
    {
        try { await Launcher.Default.OpenAsync(((ShopApplicationViewModel)BindingContext).AgreementUrl(download)); }
        catch (Exception) { await DisplayAlertAsync("平台协议", "协议链接打开失败，请检查网络。", "确定"); }
    }

    public ShopApplicationView(ShopApplicationViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this, mayLeave: async () =>
        {
            if (viewModel.IsWorking) throw new InvalidOperationException("申请正在保存或提交，请稍后再返回。");
            return !viewModel.IsDraftDirty || await DisplayAlertAsync("申请尚未保存", "当前修改尚未保存到草稿。可先继续填写并保存草稿，或离开本页。", "离开本页", "继续填写");
        });
    }

    protected override void OnDisappearing()
    {
        (BindingContext as ShopApplicationViewModel)?.Stop();
        base.OnDisappearing();
    }
}
