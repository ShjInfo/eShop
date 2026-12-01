using System.Diagnostics;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using ApiReceipt = eShop.Shop.API.PosReceipt;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private readonly VerticalStackLayout _syncPanel = new() { Spacing = 4 };
    private readonly Label _syncStatus = Text("", "PosSyncStatus");
    private CancellationTokenSource _syncLifetime;
    private bool _syncing;
    private string _syncResult;

    private string TerminalPreference => IsMobilePos?PosTerminalPreferences.Key(CurrentOperationsShop.Direct,_saleScope)
        :$"pos-terminal/{CurrentOperationsShop.Direct}/{CurrentOperationsShop.Id}";

    private async Task TerminalChangedAsync(CancellationToken ct)
    {
        ClosePickupPreview();
        if (SelectedTerminal is { } terminal)
            RememberPreference(TerminalPreference, terminal.TerminalKey.ToString("N"));
        _syncResult = null;
        _lastShift = null;
        ResetSale();
        LoadHardwareSettings();
        await LoadShiftAsync(ct);
        await RefreshStockPanelsAsync(ct);
        await RefreshQueuePanelAsync(ct);
    }

    // Convenience preferences and a copy of server rules are optional. Sales and loss journals are not.
    private static bool RememberPreference(string key, string value)
    {
        try { Preferences.Default.Set(key, value); return true; }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"POS preference could not be saved: {error.GetType().Name}");
            return false;
        }
    }

    private void StartQueuePolling()
    {
        StopQueuePolling();
        _syncLifetime = new CancellationTokenSource();
        _ = PollQueueAsync(_syncLifetime.Token);
    }

    private void StopQueuePolling()
    {
        _syncLifetime?.Cancel();
        _syncLifetime?.Dispose();
        _syncLifetime = null;
    }

    private async Task PollQueueAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await TryAutomaticSyncAsync(ct);
                await PollCustomerCheckoutAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task TryAutomaticSyncAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested || _network.IsOffline ||
            !CanWrite || _saleScope is null || SelectedTerminal is null)
            return;
        try { await SyncCashAsync(ct, force: false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceWarning("POS queue sync failed: {0}", error.GetType().Name);
            _syncStatus.Text = "现金单同步失败，已保留待传记录。";
        }
    }

    private void AddQueuePanel(VerticalStackLayout target)
    {
        if (_syncStatus.Parent is Layout parent) parent.Children.Remove(_syncStatus);
        target.Children.Add(BusinessPageTypography.Section("现金单同步"));
        target.Children.Add(_syncStatus);
        target.Children.Add(Action("立即同步", "PosSyncCash", SyncCashAsync));
        target.Children.Add(_syncPanel);
    }

    private async Task<IReadOnlyList<PosCashItem>> ReadQueueAsync(CancellationToken ct) =>
        _saleScope is { } scope && SelectedTerminal is { } terminal
            ? await _cashQueue.ReadAsync(scope, CurrentOperationsShop.Direct, terminal.Id, ct) : [];

    private async Task RefreshQueuePanelAsync(CancellationToken ct)
    {
        var scope = _saleScope;
        var terminal = SelectedTerminal;
        var rows = await ReadQueueAsync(ct);
        if (ct.IsCancellationRequested || scope != _saleScope || terminal != SelectedTerminal) return;
        RenderQueuePanel(rows);
    }

    private void RenderQueuePanel(IReadOnlyList<PosCashItem> rows)
    {
        var review = rows.Where(row => row.NeedsReview).ToArray();
        var pending = rows.Count - review.Length;
        var last = rows.Select(row => row.Entry).Where(row => row?.LastAttempt is not null)
            .MaxBy(row => row.LastAttempt);
        var status = $"待传 {pending} · 待核对 {review.Length}";
        if (_syncing) status += " · 正在同步";
        if (_syncResult is not null) status += $"\n{_syncResult}";
        if (last is not null)
            status += $"\n最后错误：{last.LastError} · 最后尝试：{last.LastAttempt.Value.ToLocalTime():HH:mm:ss}";
        else if (review.Any(row => row.Entry is null))
            status += "\n最后错误：现金单文件校验失败，原文件已保留。";
        _syncStatus.Text = status;
        _syncPanel.Children.Clear();
        foreach (var row in review)
        {
            var entry = row.Entry;
            if (entry is null)
            {
                _syncPanel.Children.Add(Text($"现金单校验失败 · {Path.GetFileNameWithoutExtension(row.Path)}", "PosSyncCorrupt"));
                _syncPanel.Children.Add(Action("核对后归档", "PosArchiveCorrupt", token => ArchiveQueueItemAsync(row, token)));
                continue;
            }
            var lines = string.Join("、", entry.Sale.Lines.Select(line => $"商品 #{line.ProductId} × {line.Quantity:0.####}"));
            _syncPanel.Children.Add(Text($"{entry.LastError} · {entry.IdempotencyKey[..8]} · 班次 #{entry.Sale.ShiftId} · 实收 {Money(entry.Sale.Tender.Received)}\n{lines}", "PosStockReview"));
            _syncPanel.Children.Add(Pair(
                WriteAction("核对后重试", "PosRetryStockReview", token => RetryQueueItemAsync(row, token)),
                Action("退现或改单后归档", "PosReturnReviewCash", token => ArchiveQueueItemAsync(row, token))));
        }
    }

    private Task SyncCashAsync(CancellationToken ct) => SyncCashAsync(ct, force: true);

    private async Task SyncCashAsync(CancellationToken ct, bool force)
    {
        if (_saleScope is not { } scope || SelectedTerminal is not { } terminal || !CanWrite ||
            !await PosCashQueue.Sender.WaitAsync(0, ct)) return;
        var target = CurrentOperationsShop;
        var started = false;
        try
        {
            var rows = await _cashQueue.ReadAsync(scope, target.Direct, terminal.Id, ct);
            var now = DateTimeOffset.UtcNow;
            var due = rows.Where(row => !row.NeedsReview && (force || row.Entry.RetryAt is not { } retry ||
                retry <= now || retry > now.AddMinutes(5))).Take(40).ToArray();
            if (due.Length == 0) return;
            _syncing = started = true;
            RenderQueuePanel(rows);
            var posted = 0;
            var rejected = 0;
            foreach (var item in due)
            {
                if (scope != _saleScope || target != CurrentOperationsShop || terminal != SelectedTerminal) break;
                var outcome = await SubmitQueuedAsync(item, target, ct);
                if (outcome.Receipt is not null) posted++;
                else if (outcome.Permanent) rejected++;
                else break;
            }
            if (scope == _saleScope && terminal == SelectedTerminal && target == CurrentOperationsShop)
            {
                _syncResult = $"本次入账 {posted} 笔，转待核对 {rejected} 笔 · {DateTime.Now:HH:mm:ss}";
                if (posted > 0 || rejected > 0)
                    ReplaceMessage(CashPendingNotice, $"本次现金单补传：已入账 {posted} 笔，转待核对 {rejected} 笔。请查看同步状态和原小票。");
            }
        }
        finally
        {
            _syncing = false;
            PosCashQueue.Sender.Release();
            if (started && !ct.IsCancellationRequested) await RefreshQueuePanelAsync(ct);
        }
    }

    private async Task<(ApiReceipt Receipt, bool Permanent)> SubmitQueuedAsync(PosCashItem item, ShopOperationsTarget target, CancellationToken ct, bool retryReview = false)
    {
        using var lease = PosCashQueue.TryLock(item);
        if (lease is null || !File.Exists(item.Path)) return (null, false);
        var original = item.Entry;
        item = await PosCashQueue.ReadItemAsync(item.Path, original.Sale.Scope, original.TerminalId, ct);
        if (item?.Entry is not { } entry || (entry.Review && !retryReview)) return (null, false);
        Trace.TraceInformation("POS queue sending {0} terminal {1} attempt {2}", entry.IdempotencyKey, entry.TerminalId, entry.Attempts + 1);
        ApiReceipt receipt;
        try
        {
            receipt = await _posService.PostOperationAsync<PosSaleInput, ApiReceipt>(target, "/pos/sales",
                entry.Sale, entry.IdempotencyKey, ct);
        }
        catch (Exception error) when (IsTemporary(error, ct) ||
            (!ct.IsCancellationRequested && error is ShopOperationsRequestException response && (int)response.Status is >= 400 and < 500))
        {
            var permanent = error is ShopOperationsRequestException client && (int)client.Status is >= 400 and < 500;
            var summary = error is ShopOperationsRequestException api
                ? $"{(int)api.Status} · {api.Message}" : "网络中断或请求超时";
            await _cashQueue.RecordFailureAsync(item, permanent, summary, DateTimeOffset.UtcNow, ct);
            Trace.TraceWarning("POS queue {0} terminal {1}: {2}", entry.IdempotencyKey, entry.TerminalId,
                permanent ? "review" : "retry with backoff");
            return (null, permanent);
        }

        await _cashQueue.ResolveAsync(item, archive: false, ct);
        Trace.TraceInformation("POS queue posted {0} terminal {1}", entry.IdempotencyKey, entry.TerminalId);
        await DebitStockCacheAsync(entry.Sale, target.Direct, ct);
        return (receipt, false);
    }

    private async Task RetryQueueItemAsync(PosCashItem item, CancellationToken ct)
    {
        if (!await PosCashQueue.Sender.WaitAsync(0, ct))
        {
            Message("正在同步，请稍后重试。");
            return;
        }
        try
        {
            var current = (await ReadQueueAsync(ct)).FirstOrDefault(row => row.Path == item.Path && row.Entry?.Review == true);
            if (current is null)
            {
                Message("队列状态已更新，请重新选择。");
                return;
            }
            var outcome = await SubmitQueuedAsync(current, CurrentOperationsShop, ct, retryReview: true);
            if (outcome.Receipt is not null) ShowReceipt(outcome.Receipt);
            Message(outcome.Receipt is not null ? "现金单已入账。" : "现金单仍需核对。");
        }
        finally { PosCashQueue.Sender.Release(); await RefreshQueuePanelAsync(ct); }
    }

    private async Task ArchiveQueueItemAsync(PosCashItem item, CancellationToken ct)
    {
        var detail = item.Entry is { } entry
            ? $"请先查原单是否已入账。未入账时，确认已退还实际净收 {Money(entry.Sale.ExpectedAmount ?? entry.Sale.Tender.Received)}，或已按实际商品重新开单。"
            : "请先按单号核对现金和原单。归档后原始文件仍保留。";
        if (!await DisplayAlertAsync("确认处理后归档", detail, "确认归档", "取消")) return;
        if (!await PosCashQueue.Sender.WaitAsync(0, ct))
        {
            Message("正在同步，请稍后归档。");
            return;
        }
        try
        {
            using var lease = PosCashQueue.TryLock(item);
            if (lease is null)
            {
                Message("正在同步，请稍后归档。");
                return;
            }
            var current = (await ReadQueueAsync(ct)).FirstOrDefault(row => row.Path == item.Path && row.NeedsReview);
            if (current is null) return;
            await _cashQueue.ResolveAsync(current, archive: true, ct);
            Trace.TraceInformation("POS queue archived {0}", Path.GetFileName(item.Path));
            Message("已归档，原始记录仍保留在本机。");
        }
        finally { PosCashQueue.Sender.Release(); await RefreshQueuePanelAsync(ct); }
    }
}
