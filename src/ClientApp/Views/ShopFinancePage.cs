using System.Globalization;
using System.Net;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.Views.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public abstract class ShopFinancePage : ContentPageBase, IQueryAttributable
{
    protected const int PageSize = 12;
    private readonly ShopRegistrationService _service;
    private readonly IShopService _direct;
    private readonly string _section;
    private readonly Picker _shops = new() { IsVisible = false, AutomationId = "FinanceShop" };
    private readonly Label _shopName = new() { FontAttributes = FontAttributes.Bold, AutomationId = "FinanceShopName" };
    private readonly Label _notice = new() { AutomationId = "FinanceAccess" };
    private readonly Label _message = new() { AutomationId = "FinanceMessage" };
    private readonly Label _page = new();
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _query;
    private readonly HelpButton _pageHelp;
    private readonly ScrollView _scroll;
    private ContentView _fixedWorkspace;
    private readonly HelpService _help = new();
    private readonly HelpSheet _helpSheet;
    private readonly Label _helpSummary = new() { AutomationId = "FinanceHelpSummary" };
    private readonly VerticalStackLayout _errorHelp = new();
    private string _helpSection;
    private int? _helpPeriodStatus;
    private AdminNavigationHost _navigation;
    private CancellationTokenSource _scope = new();
    private ShopOperationsTarget _shop;
    private ShopCapabilitiesDto _capability;
    private (int? Shop, bool Direct) _route;
    private bool _visible;
    private bool _choosingShop;
    private bool _busy;
    private int _pageIndex;

    protected ShopFinancePage(ShopRegistrationService service, IShopService direct, string section, string title, bool paginated = true)
    {
        _service = service;
        _direct = direct;
        _section = section;
        Title = title;
        _helpSheet = new HelpSheet(_help);
        var titleLabel = BusinessPageTypography.Title(title);
        titleLabel.StyleId="WorkspacePageTitle";
        SemanticProperties.SetHeadingLevel(titleLabel, SemanticHeadingLevel.Level1);
        var header = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        header.Add(titleLabel, 0, 0);
        _pageHelp = new HelpButton(_helpSheet, _help, () => CurrentHelpContext);
        header.Add(_pageHelp, 1, 0);
        _shops.ItemDisplayBinding = new Binding(nameof(ShopOperationsTarget.DisplayName));
        _shops.SelectedIndexChanged += (_, _) =>
        {
            if (_visible && !_choosingShop)
                SelectShop(_shops.SelectedItem as ShopOperationsTarget);
        };
        _previous = Action("上一页", "FinancePrevious", ct => LoadAsync(_pageIndex - 1, ct));
        _next = Action("下一页", "FinanceNext", ct => LoadAsync(_pageIndex + 1, ct));
        var query = Action("查询 / 刷新", "FinanceRefresh", async ct =>
        {
            OnQueryRequested();
            await ReadAccessAsync(ct);
            await LoadAsync(0, ct);
        });
        _query = query;
        header.IsVisible = !CompactWorkspace;
        _helpSummary.IsVisible = !CompactWorkspace;
        _notice.IsVisible = !CompactWorkspace;
        query.IsVisible = !CompactWorkspace;
        var shopField=Field("当前店铺", new VerticalStackLayout { Children = { _shopName, _shops } });
        shopField.IsVisible = !CompactWorkspace;
        View pagination;
        if (StreamlinedQuery)
        {
            var footer = new Grid { IsVisible=paginated,ColumnDefinitions = [new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)], ColumnSpacing=8 };
            _page.VerticalOptions=LayoutOptions.Center;
            footer.Add(_page);footer.Add(_previous,1);footer.Add(_next,2);pagination=footer;
            header.IsVisible=false;_helpSummary.IsVisible=false;shopField.IsVisible=false;
            header.Children.Remove(_pageHelp);
        }
        else pagination=new HorizontalStackLayout { IsVisible=paginated,Spacing=8,Children={_previous,_page,_next} };
        _scroll = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 10,
                Children =
                {
                    header, _helpSummary, shopField, _notice, _message, _errorHelp, Filters, query, Editor, Rows,
                    pagination, Detail
                }
            }
        };
        if(StreamlinedQuery && query.Parent is Layout queryParent)queryParent.Children.Remove(query);
        if(StreamlinedQuery)
        {
            foreach(var area in new[]{_message})
            {
                area.IsVisible=!string.IsNullOrWhiteSpace(area.Text);
                area.PropertyChanged+=(_,e)=>{if(e.PropertyName==Label.TextProperty.PropertyName)area.IsVisible=!string.IsNullOrWhiteSpace(area.Text);};
            }
            foreach(var area in new[]{_errorHelp,Editor,Detail})
            {
                area.IsVisible=area.Children.Count>0;
                area.ChildAdded+=(_,_)=>area.IsVisible=area.Children.Count>0;
                area.ChildRemoved+=(_,_)=>area.IsVisible=area.Children.Count>0;
            }
        }
        if(UsesFixedWorkspace)
        {
            var normal=(VerticalStackLayout)_scroll.Content;
            normal.Children.Remove(_message);normal.Children.Remove(_errorHelp);
            _fixedWorkspace=new ContentView {IsVisible=false};
            var frame=new Grid {RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};
            frame.Add(new VerticalStackLayout {Spacing=4,Padding=new Thickness(12,0),Children={_message,_errorHelp}});
            frame.Add(_scroll,0,1);frame.Add(_fixedWorkspace,0,1);PageSurface.Children.Add(frame);
        }
        else PageSurface.Children.Add(_scroll);
        if(CompactWorkspace)
        {
            _message.IsVisible=!string.IsNullOrWhiteSpace(_message.Text);
            _message.PropertyChanged+=(_,e)=>{if(e.PropertyName==Label.TextProperty.PropertyName)_message.IsVisible=!string.IsNullOrWhiteSpace(_message.Text);};
            foreach(var area in new[]{_errorHelp,Filters,Editor,Rows,Detail})
            {
                area.IsVisible=area.Children.Count>0;
                area.ChildAdded+=(_,_)=>area.IsVisible=area.Children.Count>0;
                area.ChildRemoved+=(_,_)=>area.IsVisible=area.Children.Count>0;
            }
        }
        PageSurface.Children.Add(_helpSheet);
        Content = PageSurface;
        RefreshHelp();
        PageResult(0, 0);
    }

    internal HelpContext CurrentHelpContext =>
        new(_section, _helpSection, Role, FeatureVersion, _capability?.WriteMode ?? 0, _helpPeriodStatus, null);

    protected void SetHelpSection(string section)
    {
        if (_helpSection == section)
            return;
        _helpSection = section;
        _helpSheet.Close();
        RefreshHelp();
    }

    protected void SetHelpPeriod(int? status) => _helpPeriodStatus = status;

    protected void SetWriteNotice(bool allowed, int version)
    {
        var restriction = _help.WriteRestriction(CurrentHelpContext, allowed, version);
        _notice.FontSize = 12;
        var role=Role switch {"Owner"=>"店主","Accountant"=>"会计","Cashier"=>"收银员","Viewer"=>"只读人员",_=>Role};
        _notice.Text = $"{role}" + (restriction is null ? "" : $" · {restriction.Summary}");
    }



    protected void AddWriteHelp(Layout target, bool allowed, int version, bool requiresPeriod = false, bool allowClosed = false)
    {
        var topic = _help.WriteRestriction(CurrentHelpContext, allowed, version, requiresPeriod, allowClosed);
        if (topic is not null)
            AddHelp(target, topic.Key, includeAction: true);
    }

    protected void AddHelp(Layout target, string key, bool includeAction = false)
    {
        var hint = new HelpHint(_helpSheet, _help, () => CurrentHelpContext, key, includeAction);
        if (hint.IsVisible)
            target.Children.Add(hint);
    }

    private void RefreshHelp() => _helpSummary.Text = _help.Resolve(CurrentHelpContext).Summary;

    private async Task ShowFailureHelp(string code, int? status = null)
    {
        var context = CurrentHelpContext with { ErrorCode = code };
        if (status is 401 or 403)
            context = context with { Role = null, FeatureVersion = 0 };
        _errorHelp.Children.Add(new HelpErrorCard(_helpSheet, _help, context, status));
        if(_fixedWorkspace is null)await _scroll.ScrollToAsync(_errorHelp, ScrollToPosition.MakeVisible, false);
    }

    protected sealed class HelpValidationException(string code, string message) : FormatException(message)
    {
        public string Code { get; } = code;
    }

    internal int? ShopId => _shop?.Id ?? _route.Shop;
    internal bool DirectShop => _shop?.Direct ?? _route.Direct;
    protected string Role { get; private set; }
    protected bool CanWrite => _capability is { WriteMode: 0 };
    protected bool HasInventory => _capability is { InventoryEnabled: true };
    protected int FeatureVersion => _capability?.FeatureVersion ?? 0;
    protected ShopOperationsTarget CurrentOperationsShop => _shop;
    protected virtual bool PinExplicitShop => false;
    protected virtual bool CompactWorkspace => false;
    protected virtual bool RequiresFinanceRole => true;
    protected virtual bool StreamlinedQuery => false;
    protected virtual bool UsesFixedWorkspace => false;
    protected Button QueryButton => _query;
    protected View QueryHelp => _pageHelp;
    protected virtual string NavigationSection => _section;
    protected bool HasExplicitShop => _route.Shop.HasValue;
    protected void CollapseWorkspaceChrome()=>_navigation?.CollapsePosChrome();
    protected bool RestoreWorkspaceChrome()=>_navigation?.RestorePosChrome()==true;
    protected bool IsWorkspaceChromeCollapsed=>_navigation?.IsPosChromeCollapsed==true;
    protected void ToggleWorkspaceChrome(){if(IsWorkspaceChromeCollapsed)RestoreWorkspaceChrome();else CollapseWorkspaceChrome();}
    internal void NotifyWorkspaceChromeChanged(bool collapsed)=>OnWorkspaceChromeChanged(collapsed);
    protected virtual void OnWorkspaceChromeChanged(bool collapsed){}
    protected virtual void OnOperationCompleted() { }
    protected virtual void OnQueryRequested() { }
    protected VerticalStackLayout Filters { get; } = new() { Spacing = 7 };
    protected VerticalStackLayout Rows { get; } = new() { Spacing = 7 };
    protected VerticalStackLayout Editor { get; } = new() { Spacing = 7 };
    protected VerticalStackLayout Detail { get; } = new() { Spacing = 7 };

    public virtual void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        int? shop = null;
        if (query.TryGetValue("shopId", out var id))
            shop = int.TryParse(id?.ToString(), out var parsed) && parsed > 0 ? parsed : 0;
        var direct = query.TryGetValue("direct", out var value) && bool.TryParse(value?.ToString(), out var enabled) && enabled;
        var changed = _route != (shop, direct);
        _route = (shop, direct);
        if (_navigation is null)
        {
            AdminNavigationHost.WrapChild(this, NavigationSection, navigateCurrent: NavigationSection != _section);
            _navigation = (AdminNavigationHost)Content;
            if(StreamlinedQuery)_navigation.AttachPageHelp(_pageHelp);
        }
        if (changed && _visible)
            Reload();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if(StreamlinedQuery && Content is AdminNavigationHost host)host.AttachPageHelp(_pageHelp);
        _visible = true;
        Reload();
    }

    protected Grid PageSurface { get; } = new();

    protected bool SetWorkspaceEnabled(bool enabled)
    {
        var previous=_fixedWorkspace?.IsEnabled??true;
        if(_fixedWorkspace is not null)_fixedWorkspace.IsEnabled=enabled;
        return previous;
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        _helpSheet.Close();
        _scope.Cancel();
        base.OnDisappearing();
    }

    private void Renew()
    {
        _scope.Cancel();
        _scope.Dispose();
        _scope = new();
        _busy = false;
    }

    private void Reload()
    {
        Renew();
        Reset(null);
        _choosingShop = true;
        _shops.ItemsSource = null;
        _choosingShop = false;
        var route = _route;
        _ = RunAsync(async ct =>
        {
            ShopOperationsTarget[] shops;
            ShopWorkspaceSelection selection;
            if (route.Direct)
            {
                var local = await _direct.GetDirectShopAsync(ct);
                shops = [new(local.GlobalShopId, local.Name, true)];
                selection = ShopWorkspaceSelection.Resolve([new(local.GlobalShopId,local.Name,"","",false)],route.Shop);
            }
            else
            {
                var directory = await _service.GetOperationsDirectoryAsync(ct);
                selection = ShopWorkspaceSelection.Resolve(directory,route.Shop,
                    Handler?.MauiContext?.Services.GetService<IShopContext>()?.CurrentShopId,CurrencyDisplayState.Current.LastShopId);
                shops = directory.Select(row => new ShopOperationsTarget(row.Id, row.Name, false)).ToArray();
            }
            ct.ThrowIfCancellationRequested();
            var selected = shops.FirstOrDefault(shop => shop.Id == selection.Selected?.Id);
            _choosingShop = true;
            _shops.ItemsSource = shops;
            _shops.SelectedItem = selected;
            _shops.IsEnabled = !selection.Locked;
            _shops.IsVisible = false;
            _shopName.IsVisible = !_shops.IsVisible;
            _shopName.Text = selected?.Name ?? "未进入经营店铺";
            _choosingShop = false;
            Reset(selected);
            if (selected is null)
                _notice.Text = selection.Message;
            else
                await OpenShopAsync(ct);
        });
    }

    private void SelectShop(ShopOperationsTarget shop)
    {
        Renew();
        Reset(shop);
        if (shop is not null)
            _ = RunAsync(OpenShopAsync);
    }

    private void Reset(ShopOperationsTarget shop)
    {
        _shop = shop;
        _navigation?.RefreshShopHeader();
        if(this is ShopInventoryOpeningView)_navigation?.SetPageHeader(Title,shop?.Name);
        Role = null;
        _capability = null;
        _helpSheet.Close();
        _errorHelp.Children.Clear();
        _helpSection = null;
        _helpPeriodStatus = null;
        _notice.Text = _message.Text = "";
        ClearContent();
        ResetShop();
        RefreshHelp();
    }

    private async Task OpenShopAsync(CancellationToken ct)
    {
        await ReadAccessAsync(ct);
        await LoadAsync(0, ct);
    }

    private async Task ReadAccessAsync(CancellationToken ct)
    {
        if (_shop is null)
            return;
        var capability = await Get<ShopCapabilitiesDto>("/capabilities", ct);
        var role = RequiresFinanceRole && capability.FeatureVersion >= 9 ? (await Get<ShopFinanceRole>("/funds/access", ct)).Role : null;
        ct.ThrowIfCancellationRequested();
        if (Role != role || FeatureVersion != capability.FeatureVersion || _capability?.WriteMode != capability.WriteMode)
            _helpSheet.Close();
        _capability = capability;
        Role = role;
        RefreshHelp();
        _notice.Text = role is null ? "该店铺尚未启用财务功能。" :
            $"当前角色：{role}" + (capability.WriteMode == 0 ? "" : " · 维护模式 · 只读。维护结束后刷新再操作。");
    }

    private async Task LoadAsync(int pageIndex, CancellationToken ct)
    {
        if (_shop is null || RequiresFinanceRole && Role is null || pageIndex < 0)
            return;
        ClearContent();
        _helpPeriodStatus = null;
        await LoadPageAsync(pageIndex, ct);
        ct.ThrowIfCancellationRequested();

    }

    private void ClearContent()
    {
        ClearFixedWorkspace();
        Rows.Children.Clear();
        Detail.Children.Clear();
        Editor.Children.Clear();
        PageResult(0, 0);
    }

    protected abstract Task LoadPageAsync(int pageIndex, CancellationToken ct);
    protected void SetFixedWorkspace(View content)
    {
        if(_fixedWorkspace is null)throw new InvalidOperationException("Fixed workspace is not enabled.");
        content.Margin=new Thickness(12,8);_fixedWorkspace.Content=content;
        _scroll.IsVisible=false;_fixedWorkspace.IsVisible=true;
    }

    private void ClearFixedWorkspace()
    {
        if(_fixedWorkspace is null)return;
        // Keep the old native tree attached until reused controls have been detached by the next build.
        _fixedWorkspace.IsVisible=false;_scroll.IsVisible=true;
    }
    protected abstract void ResetShop();
    protected Task RefreshAsync(CancellationToken ct) => LoadAsync(0, ct);

    protected Button Action(string text, string id, Func<CancellationToken, Task> work)
    {
        var button = new Button { Text = text, AutomationId = id, HorizontalOptions = LayoutOptions.Start };
        button.Clicked += async (_, _) => await RunAsync(work);
        return button;
    }

    protected async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (!_visible || _busy)
            return;
        var ct = _scope.Token;
        _busy = true;
        _errorHelp.Children.Clear();
        _message.Text = "";
        try { await work(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ShopOperationsRequestException error) when (!ct.IsCancellationRequested)
        {
            _message.Text = (error.Status, error.ProblemType) switch
            {
                (HttpStatusCode.Forbidden, HelpKeys.PosLossApprovalRequired) => "需防损审批",
                (HttpStatusCode.Forbidden, HelpKeys.PosLossRejected) => "防损审批已拒绝",
                (HttpStatusCode.Conflict, _) => $"409 · {error.Message}",
                ((HttpStatusCode)423, _) => "423 · 店铺维护中，请刷新后重试。",
                (HttpStatusCode.ServiceUnavailable, _) => "503 · 服务暂不可用，请重试。",
                (HttpStatusCode.Forbidden, _) => "403 · 当前角色无权执行此操作。",
                _ => error.Message
            };
            if ((int)error.Status == 423 && _capability is { } cap)
            {
                _capability = cap with { WriteMode = 2 };
                _notice.Text = $"当前角色：{Role} · 维护模式 · 只读";
                ClearContent();
            }
            await ShowFailureHelp(error.ProblemType, (int)error.Status);
        }
        catch (FormatException error) when (!ct.IsCancellationRequested)
        {
            _message.Text = error.Message;
            await ShowFailureHelp((error as HelpValidationException)?.Code ?? HelpKeys.Validation, 400);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
#if DEBUG
            Console.Error.WriteLine($"[ShopFinance.{GetType().Name}] {error}");
#endif
            if(Handler?.MauiContext?.Services.GetService(typeof(eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore)) is eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore log)
                await log.AddAsync(error,$"ShopFinance.{GetType().Name}");
            _message.Text = "财务数据暂不可用，请重试。";
            await ShowFailureHelp(HelpKeys.Unavailable, 503);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _busy = false;
                OnOperationCompleted();
            }
        }
    }

    protected void Message(string message) => _message.Text = message;
    protected void ReplaceMessage(string expected, string message)
    {
        if (string.Equals(_message.Text, expected, StringComparison.Ordinal)) Message(message);
    }
    protected Task ScrollToPageStartAsync() => _scroll.ScrollToAsync(0,0,false);
    protected Task ScrollToPageContentAsync(View target) => _scroll.ScrollToAsync(target,ScrollToPosition.Start,false);
    protected async Task ShowDetailAsync(CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        await _scroll.ScrollToAsync(Detail, ScrollToPosition.Start, false);
    }
    protected void PageResult(int index, long total)
    {
        _pageIndex = index;
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = ((long)index + 1) * PageSize < total;
        _page.Text = total == 0 ? "暂无记录 · 可调整条件后查询" : $"第 {index + 1} 页 · 共 {total} 条";
        if(StreamlinedQuery)
        {
            _page.Text=total==0?"暂无记录":$"第 {index+1} / {Math.Max(1,(total+PageSize-1)/PageSize)} 页";
            _previous.Opacity=_previous.IsEnabled?1:0.45;_next.Opacity=_next.IsEnabled?1:0.45;
        }
    }

    protected Task<T> Get<T>(string path, CancellationToken ct) => _service.GetOperationAsync<T>(_shop, path, ct);
    protected Task<byte[]> DownloadReceipt(long order, CancellationToken ct) => _service.DownloadReceiptAsync(_shop, order, ct);
    protected Task<byte[]> DownloadPos(string path, CancellationToken ct) => _service.DownloadPosAsync(_shop, path, ct);
    protected Task<byte[]> DownloadPosQr(long id, CancellationToken ct) => _service.DownloadPosQrAsync(_shop, id, ct);
    private protected Task<ShopReportDownload> DownloadReport(ShopReportFilter filter, ShopReportFormat format, CancellationToken ct) =>
        _service.DownloadReportAsync(_shop, filter, format, ct);
    protected Task<TResult> Post<TRequest, TResult>(string path, TRequest body, string key, CancellationToken ct) =>
        _service.PostOperationAsync<TRequest, TResult>(_shop, path, body, key, ct);
    protected Task<TResult> Put<TRequest, TResult>(string path, TRequest body, CancellationToken ct, string key = null) =>
        _service.PutOperationAsync<TRequest, TResult>(_shop, path, body, key, ct);
    protected static string Paging(int page) => $"?pageIndex={page}&pageSize={PageSize}";
    protected static string Param(string name, string value) =>
        string.IsNullOrWhiteSpace(value) ? "" : $"&{name}={Uri.EscapeDataString(value.Trim())}";
    protected static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture);
    protected static string Money(decimal value) => value.ToString("0.0000", CultureInfo.InvariantCulture);
    protected static string MoneyOrMissing(decimal? value) => value.HasValue ? Money(value.Value) : "待核实";
    protected static Label Heading(string text) => new() { Text = text, FontAttributes = FontAttributes.Bold, FontSize = 18 };
    protected static Label Text(string text, string id = null) => new() { Text = text, AutomationId = id };
    protected static VerticalStackLayout Field(string label, View input)
    {
        SemanticProperties.SetDescription(input, label);
        return new VerticalStackLayout { Spacing = 2, Children = { Text(label), input } };
    }

    protected static Grid Pair(View left, View right)
    {
        var grid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = new() { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }
        };
        grid.Add(left, 0, 0);
        grid.Add(right, 1, 0);
        return grid;
    }
}
