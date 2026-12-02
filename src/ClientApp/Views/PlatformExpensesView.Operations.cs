using System.Globalization;
using CommunityToolkit.Maui.Storage;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public partial class PlatformExpensesView
{
    private sealed class NativeJournalRow
    {
        public Guid Scope { get; init; } = Guid.NewGuid();
        public Entry Note { get; } = JournalEntry("款项备注", 200, 150);
        public Entry Auxiliary { get; } = JournalEntry("辅助核算", 180, 130);
        public Entry Debit { get; } = JournalMoney("借方");
        public Entry Credit { get; } = JournalMoney("贷方");
        public Picker Account { get; init; }
        public Picker Bank { get; init; }
    }

    private sealed record NativeJournalEvidence(Guid Key, Guid Scope, string Name, string Mime, byte[] Bytes);

    private static Entry JournalEntry(string label, int max, double width) =>
        new() { Placeholder = label, MaxLength = max, MinimumWidthRequest = width, FontSize = BusinessPageTypography.BodySize };

    private static Entry JournalMoney(string label)
    {
        var entry = JournalEntry(label, 18, 88);
        entry.Keyboard = Keyboard.Numeric;
        entry.HorizontalTextAlignment = TextAlignment.End;
        return entry;
    }

    private static decimal JournalAmount(Entry entry) => string.IsNullOrWhiteSpace(entry.Text) ? 0 :
        decimal.TryParse(entry.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : -1;

    private async Task LoadNativeJournalAsync(string month, bool admin, CancellationToken ct)
    {
        var journal = await _service.ReadNativeJournalAsync(month, ct);
        if (!IsCurrent(ct)) return;
        if (journal.Vouchers.Any(voucher => voucher.State == "posted"))
            _results.Add(FinanceAction("下载本月凭证批量打印 PDF", () => RunAsync(async token =>
            {
                var bytes = await _service.DownloadFinanceReportAsync("journal", FinanceQuery(("month", month)), token);
                await SaveNativeFinancialFileAsync($"platform-journal-{month}.pdf", bytes, token);
            }, "正在生成批量打印文件…")));
        if (admin && journal.OpeningDate is not null && !journal.Closed)
        {
            var editor = new VerticalStackLayout { Spacing = 8 };
            _results.Add(editor);
            editor.Add(FinanceAction("填制凭证", () => { ShowJournalEditor(editor, journal, null, ct); return Task.CompletedTask; }));
            foreach (var draft in journal.Vouchers.Where(item => item.State == "draft"))
                _results.Add(FinanceAction($"编辑草稿 · {draft.Summary}", () =>
                {
                    ShowJournalEditor(editor, journal, draft, ct);
                    return Task.CompletedTask;
                }));
        }
        else if (journal.Closed || journal.OpeningDate is null)
            _results.Add(BusinessPageTypography.Body(journal.Closed ? "该期间已关账。" : "请先确认开账日。"));

        _results.Add(_financeVoucher);
        foreach (var voucher in journal.Vouchers.Take(100))
        {
            var number = $"PGV-{voucher.Id:D}";
            var posted = voucher.State == "posted";
            if (posted)
                _results.Add(FinanceAction($"{voucher.PostingDate:yyyy-MM-dd} · {voucher.Summary}", () => OpenNativeVoucherAsync(number)));
            else
                _results.Add(BusinessPageTypography.Body($"{voucher.PostingDate:yyyy-MM-dd} · 草稿 · {voucher.Summary}"));
            foreach (var evidence in voucher.Evidence)
                _results.Add(ExistingJournalFile(voucher.Id, evidence.Key, evidence.Name));
            if (voucher.AttachmentName is { } legacy)
                _results.Add(ExistingJournalFile(voucher.Id, null, legacy));
        }
        if (journal.Vouchers.Length == 0) _results.Add(BusinessPageTypography.Body("本月暂无总部凭证。"));
        if (journal.Vouchers.Length > 100) _results.Add(BusinessPageTypography.Body("此处显示最近 100 张，已过账凭证可到序时账分页查询。"));
    }

    private Button ExistingJournalFile(Guid voucher, Guid? key, string name) =>
        FinanceAction($"下载凭据 · {name}", () => RunAsync(async ct =>
            await SaveNativeFinancialFileAsync(name, await _service.ReadNativeJournalFileAsync(voucher, key, ct), ct),
            "正在下载凭据…"));

    private void ShowJournalEditor(VerticalStackLayout editor, PlatformJournalPage page, PlatformJournalVoucher draft, CancellationToken lifetime)
    {
        editor.Clear();
        var id = draft?.Id ?? Guid.NewGuid();
        var opening = page.OpeningDate.Value.ToDateTime(TimeOnly.MinValue);
        var monthEnd = _month.AddMonths(1).AddDays(-1);
        var last = monthEnd < Today() ? monthEnd : Today();
        if (opening > last) { editor.Add(BusinessPageTypography.Body("所选月份早于开账日。")); return; }
        var day = new DatePicker { MinimumDate = opening > _month ? opening : _month, MaximumDate = last,
            Date = draft?.PostingDate.ToDateTime(TimeOnly.MinValue) ?? last, Format = "yyyy-MM-dd" };
        var summary = JournalEntry("凭证摘要", 200, 220);
        summary.Text = draft?.Summary;
        var reference = JournalEntry("银行流水号或来源编号", 180, 210);
        reference.Text = draft?.SourceReference;
        var origin = JournalEntry("关联原凭证号（选填）", 40, 210);
        origin.Text = draft?.SettlesVoucher?.ToString("D");
        var templates = FinancePicker("模板", ["通用凭证", "股东出资", "股东借款", "银行互转", "非营运收入确认", "非营运收入到账", "偿还已确认应付"], 0);
        var accountLabels = page.Accounts.Select(x => $"{x.Code} {x.Name}").Prepend("会计科目").ToArray();
        var bankLabels = page.Banks.Select(x => x.Label).Prepend("银行账户").ToArray();
        var rows = new List<NativeJournalRow>();
        var files = (draft?.Evidence ?? []).Select(x => new NativeJournalEvidence(x.Key, x.Scope, x.Name, x.Mime, null)).ToList();
        var removed = new HashSet<Guid>();
        var linePanel = new VerticalStackLayout { Spacing = 6 };
        var compactEditor = DeviceInfo.Current.Platform == DevicePlatform.Android;
        var totals = BusinessPageTypography.Body("");
        var tip = BusinessPageTypography.Body("");
        var evidencePreview = new VerticalStackLayout { Spacing = 6 };
        var editorMonth = _month;
        var heading = FinanceFields(BusinessPageTypography.Section(draft is null ? "新凭证" : "编辑草稿"));
        if (draft is null)
        {
            var ai = FinanceAction("AI", () =>
            {
                ShowHeadquartersVoucherAi(day, page.Accounts, lifetime,
                    () => _section == "journal" && _month == editorMonth && editor.Children.Contains(heading),
                    suggestion =>
                    {
                        if (rows.Count != 2 || files.Count != 0 ||
                            new[] { summary, reference, origin }.Any(entry => !string.IsNullOrWhiteSpace(entry.Text)) ||
                            rows.Any(row => row.Bank.SelectedIndex > 0 || row.Account.SelectedIndex > 0 ||
                                new[] { row.Note, row.Auxiliary, row.Debit, row.Credit }.Any(entry => !string.IsNullOrWhiteSpace(entry.Text))))
                            return "凭证已有录入或附件，请参照建议手工填写。";
                        var indexes = suggestion.Lines.Select(line => Array.FindIndex(page.Accounts, account => account.Code == line.AccountCode)).ToArray();
                        if (indexes.Length != rows.Count || indexes.Any(index => index < 0))
                            return "可用科目已变化，请刷新后重新生成建议。";
                        summary.Text = suggestion.Summary;
                        for (var index = 0; index < rows.Count; index++)
                        {
                            var line = suggestion.Lines[index];
                            rows[index].Account.SelectedIndex = indexes[index] + 1;
                            rows[index].Note.Text = suggestion.Summary;
                            rows[index].Debit.Text = line.Debit > 0 ? line.Debit.ToString("0.00", CultureInfo.InvariantCulture) : "";
                            rows[index].Credit.Text = line.Credit > 0 ? line.Credit.ToString("0.00", CultureInfo.InvariantCulture) : "";
                        }
                        _status.Text = "建议已填入。请核对资金账户、流水号、原单和分录。";
                        return null;
                    });
                return Task.CompletedTask;
            });
            ai.AutomationId = "HeadquartersVoucherAi";
            SemanticProperties.SetDescription(ai, "AI 凭证录入建议");
            ToolTipProperties.SetText(ai, "AI 凭证录入建议");
            heading.Add(ai);
        }
        editor.Add(heading);
        editor.Add(FinanceFields(BusinessPageTypography.Body("凭证日期"), day, summary, reference, origin));
        if (draft is null) editor.Add(FinanceFields(templates, FinanceAction("套用模板", ApplyTemplateAsync)));
        if (compactEditor) editor.Add(linePanel);
        else editor.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = linePanel });
        editor.Add(totals);
        editor.Add(tip);
        editor.Add(evidencePreview);
        var voucherEvidence = Action("");
        voucherEvidence.Clicked += async (_, _) =>
        {
            if (_busy || !IsCurrent(lifetime)) return;
            await EvidenceAsync(null);
            UpdateVoucherEvidenceLabel();
        };
        UpdateVoucherEvidenceLabel();
        editor.Add(FinanceFields(FinanceAction("新增分录", () => { if (rows.Count < 50) AddRow(null); return Task.CompletedTask; }),
            voucherEvidence,
            FinanceAction("保存草稿", () => SubmitAsync(false)),
            FinanceAction("核对并过账", () => SubmitAsync(true))));
        foreach (var line in draft?.Lines ?? []) AddRow(line);
        while (rows.Count < 2) AddRow(null);
        Totals();

        void UpdateVoucherEvidenceLabel() =>
            voucherEvidence.Text = $"整张凭证附件（{files.Count(file => file.Scope == Guid.Empty)}）";

        void AddRow(PlatformJournalLine saved)
        {
            var account = FinancePicker("会计科目", accountLabels, 0);
            account.MinimumWidthRequest = 162;
            var bank = FinancePicker("银行账户", bankLabels, 0);
            bank.MinimumWidthRequest = 135;
            var row = new NativeJournalRow { Account = account, Bank = bank, Scope = saved?.EvidenceKey ?? Guid.NewGuid() };
            rows.Add(row);
            if (saved is not null)
            {
                account.SelectedIndex = Array.FindIndex(page.Accounts, x => x.Code == saved.AccountCode) + 1;
                bank.SelectedIndex = Array.FindIndex(page.Banks, x => x.Id == saved.BankAccountId) + 1;
                row.Note.Text = saved.PaymentNote;
                row.Auxiliary.Text = saved.Auxiliary;
                row.Debit.Text = saved.Debit > 0 ? saved.Debit.ToString(CultureInfo.InvariantCulture) : "";
                row.Credit.Text = saved.Credit > 0 ? saved.Credit.ToString(CultureInfo.InvariantCulture) : "";
            }
            var evidenceButton = Action("凭据");
            var delete = Action("删除行");
            View group = compactEditor ? new VerticalStackLayout { Spacing = 4, Children =
                {
                    BusinessPageTypography.Section("分录"), FinanceFields(row.Note, account),
                    FinanceFields(row.Auxiliary, bank), FinanceFields(row.Debit, row.Credit, evidenceButton, delete)
                }} : new HorizontalStackLayout { Spacing = 6, Children =
                {
                    row.Note, account, row.Auxiliary, bank, row.Debit, row.Credit, evidenceButton, delete
                }};
            linePanel.Add(group);
            evidenceButton.Clicked += async (_, _) =>
            {
                if (_busy || !IsCurrent(lifetime)) return;
                await EvidenceAsync(row);
                UpdateEvidenceLabel();
            };
            delete.Clicked += async (_, _) =>
            {
                if (!_busy && IsCurrent(lifetime)) await RemoveRowAsync();
            };
            row.Debit.TextChanged += (_, _) => Totals();
            row.Credit.TextChanged += (_, _) => Totals();
            account.SelectedIndexChanged += (_, _) => Totals();
            UpdateEvidenceLabel();
            Totals();

            void UpdateEvidenceLabel() => evidenceButton.Text = $"凭据（{files.Count(file => file.Scope == row.Scope)}）";
            async Task RemoveRowAsync()
            {
                if (rows.Count <= 2 || !await DisplayAlertAsync("删除分录", "该行及其附件将从本次录入移除。", "删除", "取消")) return;
                if (!IsCurrent(lifetime)) return;
                foreach (var file in files.Where(file => file.Scope == row.Scope).ToArray()) RemoveFile(file);
                rows.Remove(row);
                linePanel.Remove(group);
                Totals();
            }
        }

        void Totals()
        {
            var debit = rows.Sum(row => Math.Max(0, JournalAmount(row.Debit)));
            var credit = rows.Sum(row => Math.Max(0, JournalAmount(row.Credit)));
            totals.Text = $"借方合计 {Money(debit)} 元 · 贷方合计 {Money(credit)} 元" +
                (debit == credit ? " · 借贷平衡" : $" · 差额 {Money(Math.Abs(debit - credit))} 元");
            tip.Text = rows.Any(row => JournalAmount(row.Debit) < 0 || JournalAmount(row.Credit) < 0) ? "请核对金额格式。" :
                rows.Count(row => row.Account.SelectedIndex > 0) == 1 ? "请继续填写对方科目与金额。" : "";
        }

        async Task ApplyTemplateAsync()
        {
            var codes = templates.SelectedIndex switch
            {
                1 => new[] { "1002", "4001" }, 2 => ["1002", "2241"], 3 => ["1002", "1002"],
                4 => ["1221", "6301"], 5 => ["1002", "1221"], 6 => ["2202", "1002"], _ => Array.Empty<string>()
            };
            if (codes.Length == 0) return;
            if (rows.Take(2).Any(row => row.Account.SelectedIndex > 0) &&
                !await DisplayAlertAsync("套用模板", "将更新前两行科目。", "套用", "取消")) return;
            if (!IsCurrent(lifetime)) return;
            for (var i = 0; i < codes.Length; i++)
                rows[i].Account.SelectedIndex = Array.FindIndex(page.Accounts, x => x.Code == codes[i]) + 1;
            if (string.IsNullOrWhiteSpace(summary.Text)) summary.Text = (string)templates.SelectedItem;
            Totals();
        }

        void RemoveFile(NativeJournalEvidence file)
        {
            if (file.Bytes is null) removed.Add(file.Key);
            files.Remove(file);
        }

        async Task EvidenceAsync(NativeJournalRow row)
        {
            var scope = row?.Scope ?? Guid.Empty;
            var selectedFiles = files.Where(item => item.Scope == scope).ToArray();
            const string select = "选择图片或 PDF";
            const string capture = "拍照";
            string[] options = [select, capture, .. selectedFiles.Select((file, index) => $"{index + 1}. {file.Name}")];
            var action = await DisplayActionSheetAsync(row is null ? "整张凭证附件" : "本分录附件", "关闭", null, options);
            if (!IsCurrent(lifetime)) return;
            if (action == select || action == capture)
            {
                if (files.Count >= 5) { _status.Text = "每张凭证最多五份附件。"; return; }
                if (action == capture && !MediaPicker.Default.IsCaptureSupported) { _status.Text = "当前设备无法拍照，可选择已有图片。"; return; }
                await RunAsync(async ct =>
                {
                    var file = action == capture ? await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions
                    {
                        Title = "拍摄凭据", MaximumWidth = 2000, MaximumHeight = 2000, CompressionQuality = 88,
                        RotateImage = true, PreserveMetaData = false
                    })
                        : await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择凭据" });
                    if (file is null || !IsCurrent(ct)) return;
                    await using var source = await file.OpenReadAsync();
                    var bytes = new byte[2097153];
                    var count = await source.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false, ct);
                    var content = bytes.AsSpan(0, count).ToArray();
                    var mime = JournalMime(content);
                    if (count > 2097152 || mime is null || file.FileName.Length > 120)
                    { _status.Text = "凭据限 2 MB 内的 PDF、PNG 或 JPEG。"; return; }
                    if (IsCurrent(ct)) files.Add(new(Guid.NewGuid(), scope, Path.GetFileName(file.FileName), mime, content));
                    if (IsCurrent(ct)) _status.Text = "已添加凭据。";
                }, "正在读取凭据…");
                return;
            }
            var index = Array.IndexOf(options, action) - 2;
            if (index < 0 || index >= selectedFiles.Length) return;
            var chosen = selectedFiles[index];
            var canRead = chosen.Mime.StartsWith("image/", StringComparison.Ordinal);
            string[] fileActions = canRead ? ["预览图片", "识别文字", "下载原件", "移除"] : ["下载原件", "移除"];
            var next = await DisplayActionSheetAsync(chosen.Name, "关闭", null, fileActions);
            if (!IsCurrent(lifetime)) return;
            if (next == "移除") { RemoveFile(chosen); return; }
            if (!fileActions.Contains(next)) return;
            await RunAsync(async ct =>
            {
                var bytes = chosen.Bytes ?? await _service.ReadNativeJournalFileAsync(id, chosen.Key, ct);
                if (!IsCurrent(ct)) return;
                if (next == "预览图片")
                {
                    var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false)),
                        Aspect = Aspect.AspectFit, HeightRequest = 240 };
                    var close = Action("关闭");
                    evidencePreview.Clear();
                    evidencePreview.Add(BusinessPageTypography.Section(chosen.Name));
                    evidencePreview.Add(image);
                    evidencePreview.Add(close);
                    close.Clicked += (_, _) => evidencePreview.Clear();
                }
                else if (next == "识别文字")
                {
                    var text = await _service.RecognizeNativeJournalAsync(new(chosen.Name, bytes), ct);
                    if (!IsCurrent(ct)) return;
                    var plain = string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                    if (plain.Length == 0) { _status.Text = "未识别到可填写的文字。"; return; }
                    var edited = await DisplayPromptAsync("核对识别结果", row is null ? "确认后填入凭证摘要。" : "确认后填入该行款项备注。",
                        "填入", "取消", maxLength: 200, initialValue: plain[..Math.Min(200, plain.Length)]);
                    if (IsCurrent(ct) && edited is not null) (row?.Note ?? summary).Text = edited;
                }
                else await SaveNativeFinancialFileAsync(chosen.Name, bytes, ct);
                if (IsCurrent(ct) && _status.Text == "正在处理凭据…") _status.Text = "";
            }, "正在处理凭据…");
        }

        async Task SubmitAsync(bool post)
        {
            var inputs = new List<PlatformJournalLine>();
            foreach (var row in rows)
            {
                var debit = JournalAmount(row.Debit);
                var credit = JournalAmount(row.Credit);
                if (row.Account.SelectedIndex <= 0 && debit == 0 && credit == 0 && row.Bank.SelectedIndex <= 0 &&
                    string.IsNullOrWhiteSpace(row.Note.Text) && string.IsNullOrWhiteSpace(row.Auxiliary.Text) &&
                    !files.Any(file => file.Scope == row.Scope)) continue;
                if (row.Account.SelectedIndex <= 0 || debit < 0 || credit < 0 || (debit > 0) == (credit > 0))
                { _status.Text = "每条分录须选择科目，并只填写借方或贷方的一侧金额。"; return; }
                var account = page.Accounts[row.Account.SelectedIndex - 1];
                var bank = row.Bank.SelectedIndex > 0 ? page.Banks[row.Bank.SelectedIndex - 1].Id : (long?)null;
                if (account.RequiresBank && bank is null) { _status.Text = "请选择银行存款科目对应的账户。"; return; }
                inputs.Add(new(account.Code, row.Auxiliary.Text, bank, debit, credit, row.Note.Text,
                    files.Any(file => file.Scope == row.Scope) ? row.Scope : null));
            }
            if (inputs.Count < 2 || string.IsNullOrWhiteSpace(summary.Text) || (DateTime?)day.Date is not { } posting)
            { _status.Text = "请核对日期、摘要及至少两行分录。"; return; }
            Guid? settles = null;
            if (!string.IsNullOrWhiteSpace(origin.Text))
            {
                var number = origin.Text.Trim();
                if (number.StartsWith("PGV-", StringComparison.OrdinalIgnoreCase)) number = number[4..];
                if (!Guid.TryParse(number, out var target)) { _status.Text = "关联原凭证号无效。"; return; }
                settles = target;
            }
            if (post && (inputs.Sum(line => line.Debit) != inputs.Sum(line => line.Credit) ||
                inputs.Any(line => line.BankAccountId.HasValue) && string.IsNullOrWhiteSpace(reference.Text)))
            { _status.Text = "请确认借贷平衡，银行凭证须填写流水号。"; return; }
            if (post && !await DisplayAlertAsync("确认过账", $"{posting:yyyy-MM-dd} · {summary.Text}\n借贷各 {Money(inputs.Sum(line => line.Debit))} 元。", "过账", "取消")) return;
            if (!IsCurrent(lifetime)) return;
            await RunAsync(async ct =>
            {
                var upload = files.Where(file => file.Bytes is not null).Select(file =>
                    new PlatformJournalEvidenceUpload(file.Key, file.Name, file.Bytes, file.Scope)).ToArray();
                await _service.SaveNativeJournalAsync(new(id, draft?.Revision ?? 0, DateOnly.FromDateTime(posting),
                    summary.Text, reference.Text, inputs.ToArray(), post, SettlesVoucher: settles, Evidence: upload,
                    RemovedEvidence: removed.ToArray()), ct);
                if (!IsCurrent(ct)) return;
                _results.Clear();
                await LoadNativeJournalAsync(page.Month, true, ct);
                if (IsCurrent(ct)) _status.Text = post ? "凭证已过账。" : "草稿已保存。";
            }, post ? "正在过账…" : "正在保存草稿…");
        }
    }

    private static string JournalMime(byte[] bytes) =>
        bytes.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf" :
        bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png" :
        bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "image/jpeg" : null;

    private async Task SaveNativeFinancialFileAsync(string name, byte[] bytes, CancellationToken ct)
    {
        if (!IsCurrent(ct)) return;
        using var stream = new MemoryStream(bytes, writable: false);
        var saved = await FileSaver.Default.SaveAsync(Path.GetFileName(name), stream, ct);
        if (IsCurrent(ct)) _status.Text = saved.IsSuccessful ? "文件已保存。" : "文件未保存。";
    }

    private View NativeDisclosureEditor(PlatformInvestorPackage report, string query, CancellationToken lifetime)
    {
        string[] auditKeys = ["pending", "unaudited", "reviewed", "audited"];
        string[] matterKeys = ["none", "capital", "nonoperating", "settlement", "other"];
        var audit = FinancePicker("审计状态", ["待确认", "未经审计", "已审阅", "已审计"], Array.IndexOf(auditKeys, report.Disclosure?.Audit));
        var matter = FinancePicker("重大事项", ["无重大事项", "股东出资及权益变动", "营业外收入及利得", "结算调整", "其他重大事项"],
            Array.IndexOf(matterKeys, report.Disclosure?.Matter));
        var frequency = FinancePicker("持续性", ["一次性", "持续性"], report.Disclosure?.Frequency == "ongoing" ? 1 : 0);
        var profit = JournalEntry("利润影响", 18, 105);
        var cash = JournalEntry("现金流影响", 18, 105);
        profit.Text = report.Disclosure?.ProfitImpact?.ToString(CultureInfo.InvariantCulture);
        cash.Text = report.Disclosure?.CashImpact?.ToString(CultureInfo.InvariantCulture);
        return Disclosure("披露配置", FinanceFields(audit, matter, frequency, profit, cash, FinanceAction("保存披露配置", async () =>
        {
            var hasMatter = matter.SelectedIndex != 0;
            const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;
            var profitOk = decimal.TryParse(profit.Text, style, CultureInfo.InvariantCulture, out var profitValue);
            var cashOk = decimal.TryParse(cash.Text, style, CultureInfo.InvariantCulture, out var cashValue);
            if (hasMatter && (!profitOk || !cashOk)) { _status.Text = "请填写利润和现金流影响，金额为零时请填 0。"; return; }
            if (!await DisplayAlertAsync("保存披露配置", "确认已核对审计状态、重大事项及金额？", "保存", "取消") || !IsCurrent(lifetime)) return;
            await RunAsync(async ct =>
            {
                var input = new PlatformInvestorDisclosure(auditKeys[audit.SelectedIndex], matterKeys[matter.SelectedIndex],
                    !hasMatter ? "none" : frequency.SelectedIndex == 0 ? "one-off" : "ongoing",
                    hasMatter ? profitValue : null, hasMatter ? cashValue : null);
                await _service.SaveNativeDisclosureAsync(query, input, ct);
                if (!IsCurrent(ct)) return;
                _results.Clear();
                await LoadNativeInvestorAsync(report.Month, ct);
                if (IsCurrent(ct)) _status.Text = "披露配置已保存。";
            }, "正在保存披露配置…");
        })));
    }

    private async Task LoadNativePeriodAsync(string month, bool admin, CancellationToken ct)
    {
        var period = await _service.ReadNativeLedgerPeriodAsync(month, ct);
        if (!IsCurrent(ct)) return;
        _results.Add(BusinessPageTypography.Section($"{(period.Closed ? "已关账" : "未关账")} · 本期业务损益 {Money(period.PendingProfit)} 元"));
        _results.Add(FinanceAction("查看试算平衡", async () =>
        {
            _ledgerView = "trial";
            _centerKey = _accountCode = "";
            await SwitchFinanceSectionAsync("platform-finance-ledger");
        }));
        if (period.Archives.Length > 0)
        {
            _results.Add(BusinessPageTypography.Section("关账归档"));
            foreach (var item in period.Archives)
                _results.Add(BusinessPageTypography.Body($"第 {item.Version} 版 · 结转损益 {Money(item.NetProfit)} 元 · SHA-256 {item.Digest[..12]}"));
        }
        foreach (var item in period.Events)
            _results.Add(BusinessPageTypography.Body($"{item.RecordedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {(item.Action == "close" ? "关账" : "授权重开")} · {item.Reason}"));
        var blocker = period.Opening is null ? "尚未确认开账。" : period.Closed
            ? period.LaterClosed ? "请先重开其后已关账月份。" : null
            : period.Drafts > 0 ? $"尚有 {period.Drafts} 张草稿待处理。" :
              period.PendingPrior is { } prior ? $"请先关账 {prior:yyyy-MM}。" : null;
        if (blocker is not null) { _results.Add(BusinessPageTypography.Body(blocker)); return; }
        if (!admin) return;
        var title = period.Closed ? "授权重开" : "结转并关账";
        var reason = JournalEntry(period.Closed ? "重开原因" : "办理依据", 180, 230);
        _results.Add(FinanceFields(reason, FinanceAction(title, async () =>
        {
            if (reason.Text?.Trim().Length is not >= 2) { _status.Text = "请填写办理依据或原因。"; return; }
            if (!await DisplayAlertAsync(title, period.Closed ? "确认核对重开原因并红冲原结转凭证？" :
                "已核对期末账表，确认结转、关账并归档？", title, "取消")) return;
            if (!IsCurrent(ct)) return;
            await RunAsync(async token =>
            {
                await _service.ChangeNativeLedgerPeriodAsync(new(month, period.Closed ? "reopen" : "close", period.Version, reason.Text.Trim()), token);
                if (!IsCurrent(token)) return;
                _results.Clear();
                await LoadNativePeriodAsync(month, true, token);
                if (IsCurrent(token)) _status.Text = "期间状态已更新。";
            }, "正在办理总账期间…");
        })));
    }
}
