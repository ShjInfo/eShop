using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views.Governance;

public partial class CommitteeView : ContentPage
{
    private readonly IGovernanceService _service;
    private long? _loadedId;

    public CommitteeView(IGovernanceService service)
    {
        InitializeComponent();
        _service = service;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private static string LabelFor(string? value) => value switch
    {
        "draft" => "草稿", "open" => "附议中", "voting" => "投票中",
        "closed" => "已关闭", "published" => "已公示", "passed" => "通过", "rejected" => "否决",
        "create" => "创建", "second" => "附议", "start-voting" => "开始投票",
        "vote" => "收到投票", "close" => "关闭", "publish" => "公示", _ => value ?? ""
    };

    private void ClearDetail()
    {
        _loadedId = null;
        Votes.IsVisible = false;
        Details.Text = Timeline.Text = Status.Text = "";
    }

    private async Task RefreshAsync()
    {
        ClearDetail();
        Proposals.IsEnabled = false;
        try { Proposals.ItemsSource = await _service.ListProposalsAsync(CancellationToken.None); }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Proposals.IsEnabled = true; }
    }

    private async void OnRefresh(object? sender, EventArgs e) => await RefreshAsync();

    private async void OnSelect(object? sender, EventArgs e)
    {
        ClearDetail();
        if (Proposals.SelectedItem is CommitteeProposal proposal) await LoadAsync(proposal.Id);
    }

    private async Task LoadAsync(long id)
    {
        try
        {
            var detail = await _service.GetProposalAsync(id, CancellationToken.None);
            if (Proposals.SelectedItem is not CommitteeProposal selected || selected.Id != id) return;
            var p = detail.Proposal;
            var summary = $"{p.Title}\n{LabelFor(p.State)} {LabelFor(p.Outcome)}\n\n{p.Body}";
            if (p.LedgerMonth is { } month) summary += $"\n\n引用账本 {month:yyyy-MM} · {p.LedgerSource}";
            if (detail.Totals is { } t) summary += $"\n\n参与 {t.Participating}/{t.Eligible} · 赞成 {t.Yes} · 反对 {t.No} · 弃权 {t.Abstain}";
            Details.Text = summary;
            Timeline.Text = string.Join("\n", detail.Timeline.Select(row =>
                $"{row.CreatedAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}  {LabelFor(row.Action)}"));
            _loadedId = id;
            Votes.IsVisible = detail.CanVote && p.State == "voting";
        }
        catch (Exception ex)
        {
            if (Proposals.SelectedItem is CommitteeProposal selected && selected.Id == id) Status.Text = ex.Message;
        }
    }

    private async void OnVote(object? sender, EventArgs e)
    {
        if (_loadedId is not { } id || sender is not Button { CommandParameter: string choice }) return;
        Votes.IsEnabled = false;
        try
        {
            await _service.VoteAsync(id, choice, CancellationToken.None);
            await LoadAsync(id);
            if (_loadedId == id) Status.Text = "投票已提交。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Votes.IsEnabled = true; }
    }
}
