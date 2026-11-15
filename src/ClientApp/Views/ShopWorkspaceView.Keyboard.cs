#if WINDOWS
namespace eShop.ClientApp.Views;

public partial class ShopWorkspaceView
{
    private Microsoft.UI.Xaml.UIElement _previewKeyboardRoot;
    private Microsoft.UI.Xaml.Input.PointerEventHandler _previewWheelHandler;
    partial void AttachPreviewKeyboard()
    {
        var root=Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
        if(ReferenceEquals(root,_previewKeyboardRoot))return;
        DetachPreviewKeyboard();_previewKeyboardRoot=root;
        if(root is not null)
        {
            root.PreviewKeyDown+=OnPreviewKeyDown;
            _previewWheelHandler??=OnPreviewPointerWheelChanged;
            root.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent,_previewWheelHandler,true);
        }
    }
    partial void DetachPreviewKeyboard()
    {
        if(_previewKeyboardRoot is not null)
        {
            _previewKeyboardRoot.PreviewKeyDown-=OnPreviewKeyDown;
            if(_previewWheelHandler is not null)_previewKeyboardRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent,_previewWheelHandler);
        }
        _previewKeyboardRoot=null;
    }
    private void OnPreviewPointerWheelChanged(object sender,Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel {IsImagePreviewVisible:true} vm)return;
        if(ImagePreviewViewport.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement viewport)return;
        var point=e.GetCurrentPoint(viewport);var properties=point.Properties;
        if(!properties.IsHorizontalMouseWheel&&vm.HandleImagePreviewWheel(properties.MouseWheelDelta,point.Position.X,point.Position.Y,viewport.ActualWidth,viewport.ActualHeight))e.Handled=true;
    }
    private async void OnPreviewKeyDown(object sender,Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel {IsImagePreviewVisible:true} vm)return;
        if(e.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Escape))return;
        // Consume the tunneling event before native controls act on arrow keys or Escape.
        e.Handled=true;
        await vm.HandleImagePreviewKeyAsync(e.Key.ToString());
    }
}
#endif
