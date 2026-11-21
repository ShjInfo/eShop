using System.Globalization;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views.Governance;

public partial class CommitteeView : ContentPage, IQueryAttributable
{
    internal int? ShopId { get; private set; }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("shopId", out var id) && int.TryParse(id?.ToString(), out var shop)) ShopId = shop;
    }
    private readonly IGovernanceService _service;
    private CommitteeDetail? _detail;
    private bool _updatingPicker;
    private bool _busy;
    private CancellationTokenSource _session = new();

    public CommitteeView(IGovernanceService service)
    {
        InitializeComponent();
        _service = service;
        Category.ItemsSource = new[] { "规则", "预算", "费率" };
        Category.SelectedIndex = 0;
        WeakReferenceMessenger.Default.Register<CommitteeView, UserProfileUpdatedMessage>(
            this, static (page, _) => page.Dispatcher.Dispatch(page.ResetSession));
    }

    private void ResetSession()
    {
        _session.Cancel();
        _session.Dispose();
        _session = new CancellationTokenSource();
        NewButton.IsVisible = CreatePanel.IsVisible = false;
        DraftTitle.Text = DraftBody.Text = LedgerMonth.Text = "";
        Category.SelectedIndex = 0;
        _updatingPicker = true;
        try
        {
            Proposals.ItemsSource = null;
        }
        finally
        {
            _updatingPicker = false;
        }

        Render(null);
        Status.Text = "账号已更新，请刷新提案。";
    }

    protected override async void OnAppearing()
    {
        if (Content is not AdminNavigationHost)
            AdminNavigationHost.WrapChild(this, "shop-governance-committee", navigateCurrent: true);
        base.OnAppearing();
        await RunAsync(() => RefreshAsync(SelectedId));
    }

    private long? SelectedId => (Proposals.SelectedItem as CommitteeProposal)?.Id;

    private static string LabelFor(string? value) => value switch
    {
        "draft" => "草稿", "open" => "附议中", "voting" => "投票中",
        "closed" => "已关闭", "published" => "已公示", "passed" => "通过", "rejected" => "否决",
        "create" => "创建", "second" => "附议", "start-voting" => "开始投票",
        "vote" => "收到投票", "close" => "关闭", "publish" => "公示", _ => value ?? ""
    };

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        RefreshButton.IsEnabled = NewButton.IsEnabled = Proposals.IsEnabled =
            CreatePanel.IsEnabled = Actions.IsEnabled = Votes.IsEnabled = false;
        Status.Text = "";
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            Status.Text = "请求已取消，请刷新提案。";
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException)
        {
            Status.Text = ex.Message;
        }
        catch (Exception)
        {
            Status.Text = "暂时无法完成操作，请稍后重试。";
        }
        finally
        {
            RefreshButton.IsEnabled = NewButton.IsEnabled = Proposals.IsEnabled =
                CreatePanel.IsEnabled = Actions.IsEnabled = Votes.IsEnabled = true;
            _busy = false;
        }
    }

    private async Task RefreshAsync(long? preferredId)
    {
        var ct = _session.Token;
        var list = await _service.ListProposalsAsync(ct);
        ct.ThrowIfCancellationRequested();
        NewButton.IsVisible = list.IsMember;
        if (!list.IsMember) CreatePanel.IsVisible = false;

        var selected = list.Proposals.FirstOrDefault(p => p.Id == preferredId);
        _updatingPicker = true;
        try
        {
            Proposals.ItemsSource = list.Proposals;
            Proposals.SelectedItem = selected;
        }
        finally
        {
            _updatingPicker = false;
        }

        if (selected is null) Render(null);
        else await LoadAsync(selected.Id);
    }

    private async Task LoadAsync(long id)
    {
        var ct = _session.Token;
        var detail = await _service.GetProposalAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        if (SelectedId == id) Render(detail);
    }

    private void Render(CommitteeDetail? detail)
    {
        _detail = detail;
        var p = detail?.Proposal;
        var state = p?.State;
        SecondButton.IsVisible = detail?.CanSecond == true && detail.IsMember;
        var canManage = detail?.CanManage == true;
        OpenButton.IsVisible = canManage && state == "draft";
        StartButton.IsVisible = canManage && state == "open" && detail!.HasActiveSecond;
        CloseButton.IsVisible = canManage && state == "voting";
        PublishButton.IsVisible = canManage && state == "closed";
        Actions.IsVisible = SecondButton.IsVisible || OpenButton.IsVisible || StartButton.IsVisible ||
            CloseButton.IsVisible || PublishButton.IsVisible;

        var voted = detail?.HasVoted == true;
        Votes.IsVisible = state == "voting" && (voted || (detail!.CanVote && detail.IsElector));
        YesButton.IsEnabled = NoButton.IsEnabled = AbstainButton.IsEnabled = !voted;
        VotedLabel.IsVisible = voted;

        if (p is null || detail is null)
        {
            Details.Text = Timeline.Text = "";
            return;
        }

        var origin = p.AuthorShopId.HasValue ? $"发起店铺：{p.AuthorShopName}（#{p.AuthorShopId}）" : "历史提案：未记录发起店铺";
        var summary = $"{p.Title}\n{origin}\n{LabelFor(state)} {LabelFor(p.Outcome)}\n\n{p.Body}";
        if (p.LedgerMonth is { } month) summary += $"\n\n引用账本 {month:yyyy-MM} · {p.LedgerSource}";
        if (detail.Totals is { } totals)
            summary += $"\n\n参与 {totals.Participating}/{totals.Eligible} · 赞成 {totals.Yes} · 反对 {totals.No} · 弃权 {totals.Abstain}";
        Details.Text = summary;
        Timeline.Text = string.Join("\n", detail.Timeline.Select(row =>
            $"{row.CreatedAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}  {LabelFor(row.Action)}"));
    }

    private async void OnRefresh(object? sender, EventArgs e) => await RunAsync(() => RefreshAsync(SelectedId));

    private async void OnSelect(object? sender, EventArgs e)
    {
        if (_updatingPicker || _busy) return;
        Render(null);
        if (SelectedId is { } id) await RunAsync(() => LoadAsync(id));
    }

    private void OnToggleCreate(object? sender, EventArgs e) => CreatePanel.IsVisible = !CreatePanel.IsVisible;

    private void OnCategoryChanged(object? sender, EventArgs e) =>
        LedgerMonthPanel.IsVisible = Category.SelectedIndex is 1 or 2;

    private async void OnCreate(object? sender, EventArgs e)
    {
        await RunAsync(async () =>
        {
            var title = DraftTitle.Text?.Trim() ?? "";
            var body = DraftBody.Text?.Trim() ?? "";
            if (title.Length is 0 or > 200 || body.Length is 0 or > 20000)
            {
                Status.Text = "请填写标题和正文，标题最多 200 字，正文最多 20000 字。";
                return;
            }

            var category = Category.SelectedIndex switch { 1 => "budget", 2 => "fee", _ => "rule" };
            var month = category == "rule" ? null : LedgerMonth.Text?.Trim();
            if (category != "rule" && !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                Status.Text = "预算和费率提案须填写账本月份，格式为 yyyy-MM。";
                return;
            }

            var ct = _session.Token;
            var id = await _service.CreateProposalAsync(new CommitteeDraft(title, body, category, month, ShopId), ct);
            ct.ThrowIfCancellationRequested();
            DraftTitle.Text = DraftBody.Text = LedgerMonth.Text = "";
            Category.SelectedIndex = 0;
            CreatePanel.IsVisible = false;
            await RefreshAsync(id);
            Status.Text = "草稿已创建。";
        });
    }

    private Task ApplyAsync(CommitteeAction action, string? confirmation = null) => RunAsync(async () =>
    {
        if (_detail is not { } detail || SelectedId != detail.Proposal.Id) return;
        var ct = _session.Token;
        if (confirmation is not null && !await DisplayAlertAsync("确认操作", confirmation, "确认", "取消"))
            return;

        ct.ThrowIfCancellationRequested();
        await _service.ApplyProposalActionAsync(detail.Proposal.Id, action, ct);
        ct.ThrowIfCancellationRequested();
        if (action == CommitteeAction.Second) await LoadAsync(detail.Proposal.Id);
        else await RefreshAsync(detail.Proposal.Id);
    });

    private async void OnOpen(object? sender, EventArgs e) => await ApplyAsync(CommitteeAction.Open);
    private async void OnSecond(object? sender, EventArgs e) => await ApplyAsync(CommitteeAction.Second);
    private async void OnStartVoting(object? sender, EventArgs e) => await ApplyAsync(CommitteeAction.StartVoting);
    private async void OnClose(object? sender, EventArgs e) =>
        await ApplyAsync(CommitteeAction.Close, "关闭后停止接收投票，并按当前票数计算结果。确定关闭吗？");

    private async void OnPublish(object? sender, EventArgs e) =>
        await ApplyAsync(CommitteeAction.Publish, "公示后将公开本次表决结果。确定公示吗？");

    private async void OnVote(object? sender, EventArgs e)
    {
        if (_detail is not { HasVoted: false } detail || SelectedId != detail.Proposal.Id ||
            sender is not Button { CommandParameter: string choice }) return;

        await RunAsync(async () =>
        {
            var ct = _session.Token;
            await _service.VoteAsync(detail.Proposal.Id, choice, ct);
            ct.ThrowIfCancellationRequested();
            Render(detail with { HasVoted = true });
            await LoadAsync(detail.Proposal.Id);
        });
    }
}
