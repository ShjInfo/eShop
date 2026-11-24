namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private Button _posFullView;
    protected override void OnWorkspaceChromeChanged(bool collapsed)=>UpdatePosFullView();
    private void UpdatePosFullView()
    {
        if(_posFullView is null)return;
        var collapsed=IsWorkspaceChromeCollapsed;
        var label=collapsed?"恢复视图":"全视图";
        _posFullView.ImageSource=new FontImageSource {FontFamily="FontAwesome-Solid",
            Glyph=collapsed?"\uf066":"\uf065",Size=18,Color=Color.FromArgb("#475569")};
        _posFullView.IsEnabled=collapsed||_shift is not null;
        SemanticProperties.SetDescription(_posFullView,label);
        ToolTipProperties.SetText(_posFullView,collapsed?"恢复视图：显示顶栏、标签栏和侧栏":"全视图：收起顶栏、标签栏和侧栏，扩大收银区");
    }

    private void CreatePosViewModeButton()
    {
        _posFullView=Action("","PosFullView",_=>{ToggleWorkspaceChrome();return Task.CompletedTask;});
        _posFullView.WidthRequest=40;_posFullView.HeightRequest=40;
        _posFullView.MinimumWidthRequest=40;_posFullView.MinimumHeightRequest=40;
        _posFullView.Padding=0;_posFullView.CornerRadius=8;
        _posFullView.BackgroundColor=Colors.Transparent;
        _posFullView.BorderColor=Color.FromArgb("#CBD5E1");_posFullView.BorderWidth=1;
        _posFullView.VerticalOptions=LayoutOptions.Center;
        UpdatePosFullView();
    }

    // The terminal/status row is shared by the standard and compact POS layouts.
    // Reuse an already mounted button when the workspace has supplied its own slot.
    private void EnsurePosViewModeButton()
    {
        if(_shiftStatus.Parent is Grid row&&!ReferenceEquals(_posFullView?.Parent,row))
        {
            CreatePosViewModeButton();
            var column=row.ColumnDefinitions.Count;
            row.ColumnDefinitions.Add(new(GridLength.Auto));
            row.Add(_posFullView,column);
        }
        UpdatePosFullView();
    }
}
