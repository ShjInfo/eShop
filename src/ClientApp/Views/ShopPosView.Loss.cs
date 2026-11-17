using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private PosLossRules _lossRules = new(new(3, "Warn"), null, null, null, null);
    private bool _hasCachedLossRules;
    private readonly Dictionary<string, long> _lossScanTimes = new(StringComparer.OrdinalIgnoreCase);
    private PosLossScan _pendingLossScan;
    private VerticalStackLayout _lossResults = new() { Spacing = 8 };

    private string LossCacheKey => $"pos.loss.{CurrentOperationsShop.Id}.{CurrentOperationsShop.Direct}.{_saleScope.Cashier:N}";
    private bool LossOffline => _usingStockCache || Connectivity.Current.NetworkAccess == NetworkAccess.None;

    private static string WithLossWarnings(string message, string[] warnings) =>
        warnings is { Length: > 0 } ? message + "\n防损提醒：" + string.Join("；", warnings) : message;

    private async Task LoadLossAsync(CancellationToken ct)
    {
        _lossScanTimes.Clear();
        _pendingLossScan = null;
        _lossResults = new() { Spacing = 8 };
        if (FeatureVersion < 35)
            return;

        var context = ShopOperationsJsonContext.Default;
        var cached = Preferences.Default.Get(LossCacheKey, "");
        _hasCachedLossRules = cached.Length > 0;
        _lossRules = _hasCachedLossRules ? JsonSerializer.Deserialize(cached, context.PosLossRules) :
            new(new(3, "Warn"), null, null, null, null);
        try
        {
            RememberLossRules(await Get<PosLossRules>("/pos/loss/rules", ct));
            await FlushLossScansAsync(ct);
        }
        catch (Exception error) when (IsTemporary(error, ct))
        {
            Message(_hasCachedLossRules ? "已载入上次联网时的防损规则。" : "尚无本店防损规则缓存，请先联网。");
        }

        Editor.Children.Add(Action("同步防损记录", "PosLossSync", SyncLossAsync));
        if (Role == "Owner" || CanRefund)
        {
            Editor.Children.Add(Heading("POS 防损"));
            if (Role == "Owner")
            {
                Editor.Children.Add(WriteAction("设置防损规则", "PosLossRules", EditLossRulesAsync));
                Editor.Children.Add(Action("查询防损日志", "PosLossLog", SearchLossAsync));
            }
            Editor.Children.Add(Action("待审批事项", "PosLossApprovals", LoadLossApprovalsAsync));
            Editor.Children.Add(_lossResults);
        }
    }

    private void RememberLossRules(PosLossRules rules)
    {
        Preferences.Default.Set(LossCacheKey, JsonSerializer.Serialize(rules, ShopOperationsJsonContext.Default.PosLossRules));
        _lossRules = rules;
        _hasCachedLossRules = true;
    }

    private async Task SyncLossAsync(CancellationToken ct)
    {
        if (Connectivity.Current.NetworkAccess == NetworkAccess.None)
            throw new FormatException("请联网后同步防损记录。");
        RememberLossRules(await Get<PosLossRules>("/pos/loss/rules", ct));
        await FlushLossScansAsync(ct);
        Message("防损规则和离线扫码记录已同步。");
    }

    private async Task<bool> CheckDuplicateScanAsync(string code, PosProduct product, CancellationToken ct)
    {
        if (FeatureVersion < 35)
            return true;

        var now = Stopwatch.GetTimestamp();
        var recentlyScanned = _lossScanTimes.TryGetValue(code, out var previous);
        var elapsed = recentlyScanned ? (decimal)Stopwatch.GetElapsedTime(previous, now).TotalSeconds : 0;
        var duplicate = recentlyScanned && _cart.ContainsKey(product.Id);
        var prior = _pendingLossScan?.ProductId == product.Id ? _pendingLossScan : null;
        foreach (var stale in _lossScanTimes.Where(item => Stopwatch.GetElapsedTime(item.Value, now).TotalSeconds > 60).Select(item => item.Key).ToArray())
            _lossScanTimes.Remove(stale);
        _lossScanTimes[code] = now;
        if (_lossRules.DuplicateScan is not { Threshold: > 0 } rule || prior is null && (!duplicate || elapsed > rule.Threshold))
            return true;

        var scan = prior ?? new PosLossScan(Guid.NewGuid(), product.Id, elapsed);
        if (!LossOffline)
        {
            _pendingLossScan = scan;
            try
            {
                await Post<PosLossScan, PosLossScan>("/pos/loss/scans", scan, scan.ScanId.ToString("N"), ct);
                _pendingLossScan = null;
                _scanStatus.Text = "重复扫码已记录，同一商品数量加一。";
                return true;
            }
            catch (ShopOperationsRequestException error) when (error.ProblemType == "pos_loss_approval_required")
            {
                _scanStatus.Text = "重复扫码需要审批。可取消扫码或在审批通过后重扫同一商品。";
                return false;
            }
            catch (ShopOperationsRequestException error) when (error.ProblemType is "pos_loss_blocked" or "pos_loss_rejected")
            {
                _pendingLossScan = null;
                _scanStatus.Text = error.Message;
                return false;
            }
            catch (Exception error) when (IsTemporary(error, ct))
            {
                _pendingLossScan = null;
            }
        }

        RememberLossScan(scan with { ScanId = Guid.NewGuid(), Offline = true });
        if (rule.AllowsOffline)
        {
            _scanStatus.Text = "重复扫码已记录，同一商品数量加一；待联网同步。";
            return true;
        }
        _scanStatus.Text = rule.Action == "Approve" ? "离线无法审批，请联网后重扫。" : "缓存规则已拦截重复扫码。";
        return false;
    }

    private PosLossScan[] ReadLossScans(string key)
    {
        var json = Preferences.Default.Get(key, "[]");
        return JsonSerializer.Deserialize(json, ShopOperationsJsonContext.Default.PosLossScanArray) ?? [];
    }

    private void RememberLossScan(PosLossScan scan)
    {
        var key = LossCacheKey + ".scans";
        var rows = ReadLossScans(key);
        if (rows.Any(row => row.ScanId == scan.ScanId))
            return;
        if (rows.Length >= 40)
            throw new FormatException("离线扫码异常记录已满，请联网同步后再扫码。");
        Preferences.Default.Set(key, JsonSerializer.Serialize<PosLossScan[]>([.. rows, scan], ShopOperationsJsonContext.Default.PosLossScanArray));
    }

    private async Task FlushLossScansAsync(CancellationToken ct)
    {
        var key = LossCacheKey + ".scans";
        var rows = ReadLossScans(key);
        foreach (var row in rows)
        {
            try
            {
                await Post<PosLossScan, PosLossScan>("/pos/loss/scans", row, row.ScanId.ToString("N"), ct);
            }
            catch (ShopOperationsRequestException error) when (error.ProblemType is "pos_loss_blocked" or "pos_loss_approval_required" or "pos_loss_rejected")
            {
                // The server stored the event. A buffered event cannot release a till action.
            }
            Preferences.Default.Set(key, JsonSerializer.Serialize(
                ReadLossScans(key).Where(item => item.ScanId != row.ScanId).ToArray(), ShopOperationsJsonContext.Default.PosLossScanArray));
        }
    }

    private void CheckOfflineLossSale()
    {
        if (FeatureVersion < 35 || !LossOffline)
            return;
        if (!_hasCachedLossRules)
            throw new FormatException("尚无本店防损规则缓存，请先联网。");

        var original = _cart.Values.Sum(item => item.Product.Price * item.Quantity);
        var percent = original <= 0 ? 0 : Math.Max(0, (original - Subtotal + Discount) * 100 / original);
        if (_lossRules.Discount is not { } rule || percent <= rule.Threshold)
            return;
        if (!rule.AllowsOffline)
            throw new FormatException(rule.Action == "Approve" ? "折扣超限且离线无法审批，请联网后处理。" : "折扣超过缓存规则上限。");
        Message("折扣超过缓存规则阈值，请核对。");
    }

    private void RequireLossOnline()
    {
        if (FeatureVersion >= 35 && LossOffline)
            throw new FormatException("退款和关班需联网核对防损规则；离线无法处理审批。");
    }

    private async Task EditLossRulesAsync(CancellationToken ct)
    {
        var ruleName = await DisplayActionSheetAsync("设置防损规则", "取消", null,
            "重复扫码（秒）", "折扣上限（%）", "单笔退款金额", "营业日退款次数", "关班差异合计");
        var names = new[] { "重复扫码（秒）", "折扣上限（%）", "单笔退款金额", "营业日退款次数", "关班差异合计" };
        var index = Array.IndexOf(names, ruleName);
        if (index < 0)
            return;
        var existing = new[] { _lossRules.DuplicateScan, _lossRules.Discount, _lossRules.RefundAmount,
            _lossRules.RefundCount, _lossRules.CloseDifference }[index];
        var action = await DisplayActionSheetAsync(ruleName, "取消", null, "提示", "拦截", "需审批", "关闭规则");
        var code = action switch { "提示" => "Warn", "拦截" => "Block", "需审批" => "Approve", _ => null };
        if (code is null && action != "关闭规则")
            return;
        PosLossLimit limit = null;
        if (code is not null)
        {
            var text = await DisplayPromptAsync(ruleName, "输入触发阈值", "保存", "取消", keyboard: Keyboard.Numeric,
                initialValue: existing?.Threshold.ToString(CultureInfo.InvariantCulture));
            if (text is null)
                return;
            limit = new(Amount(text, "防损阈值"), code);
        }
        var rules = index switch
        {
            0 => _lossRules with { DuplicateScan = limit },
            1 => _lossRules with { Discount = limit },
            2 => _lossRules with { RefundAmount = limit },
            3 => _lossRules with { RefundCount = limit },
            _ => _lossRules with { CloseDifference = limit }
        };
        RememberLossRules(await Put<PosLossRules, PosLossRules>("/pos/loss/rules", rules, ct));
        Message("防损规则已保存。");
    }

    private async Task SearchLossAsync(CancellationToken ct)
    {
        var labels = new[] { "全部", "重复扫码", "折扣超限", "退款金额超限", "退款次数超限", "关班差异" };
        var selection = await DisplayActionSheetAsync("日志类型", "取消", null, labels);
        var index = Array.IndexOf(labels, selection);
        if (index < 0)
            return;
        var cashier = await DisplayPromptAsync("收银员", "输入员工 UUID，留空查全部", "继续", "取消");
        if (cashier is null)
            return;
        if (cashier.Length > 0 && !Guid.TryParse(cashier, out _))
            throw new FormatException("收银员 UUID 无效。");
        var from = await DisplayPromptAsync("起始时间", "输入带时区的时间（如 2026-11-17T00:00:00+08:00），可留空", "继续", "取消");
        if (from is null)
            return;
        var to = await DisplayPromptAsync("截止时间", "输入带时区的时间（不含截止时刻），可留空", "查询", "取消");
        if (to is null)
            return;
        var type = new[] { "", "DuplicateScan", "Discount", "RefundAmount", "RefundCount", "CloseDifference" }[index];
        var query = new List<string>();
        if (type.Length > 0) query.Add("type=" + type);
        if (cashier.Length > 0) query.Add("cashier=" + Uri.EscapeDataString(cashier));
        AddTime("from", from);
        AddTime("to", to);
        RenderLossRows(await Get<PosLossLogRow[]>("/pos/loss/log?" + string.Join("&", query), ct), false);

        void AddTime(string name, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                throw new FormatException("查询时间无效。");
            query.Add(name + "=" + Uri.EscapeDataString(parsed.ToUniversalTime().ToString("O")));
        }
    }

    private async Task LoadLossApprovalsAsync(CancellationToken ct) =>
        RenderLossRows(await Get<PosLossLogRow[]>("/pos/loss/approvals", ct), true);

    private void RenderLossRows(PosLossLogRow[] rows, bool approvals)
    {
        _lossResults.Children.Clear();
        if (rows.Length == 0)
            _lossResults.Children.Add(Text(approvals ? "暂无待审批事项。" : "暂无匹配的防损记录。"));
        foreach (var row in rows)
        {
            var name = row.Type switch
            {
                "DuplicateScan" => "重复扫码",
                "Discount" => "折扣超限",
                "RefundAmount" => "退款金额超限",
                "RefundCount" => "退款次数超限",
                _ => "关班差异"
            };
            _lossResults.Children.Add(Text($"{name} · {row.Status} · {row.Value:0.####} / {row.Threshold:0.####}\n"
                + $"{row.CreatedOnUtc:u} · 收银员 {row.Cashier:D}\n{row.Detail}"
                + (row.Reason is null ? "" : $"\n审批人 {row.DecidedBy:D} · {row.Reason}")));
            if (approvals)
                _lossResults.Children.Add(Pair(
                    WriteAction("通过", $"PosLossApprove{row.Id:N}", token => DecideLossAsync(row.Id, true, token)),
                    WriteAction("拒绝", $"PosLossReject{row.Id:N}", token => DecideLossAsync(row.Id, false, token))));
        }
    }

    private async Task DecideLossAsync(Guid id, bool approve, CancellationToken ct)
    {
        var reason = await DisplayPromptAsync(approve ? "通过防损审批" : "拒绝防损审批", "填写审批原因", "提交", "取消", maxLength: 500);
        if (reason is null)
            return;
        if (string.IsNullOrWhiteSpace(reason))
            throw new FormatException("请填写审批原因。");
        await Post<PosLossDecision, PosLossDecision>($"/pos/loss/approvals/{id:D}", new(approve, reason), id.ToString("N"), ct);
        await LoadLossApprovalsAsync(ct);
    }
}
