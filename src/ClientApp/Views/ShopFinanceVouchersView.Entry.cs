using System.Globalization;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using Microsoft.Maui.Layouts;

namespace eShop.ClientApp.Views;

// "填制凭证" opens as its own page above the voucher list, modelled on the familiar
// Chanjet layout: voucher head, ruled summary / account / debit-credit grid, digit
// ruler, live total and RMB uppercase. The list, backend and posting rules are untouched.
public sealed partial class ShopFinanceVouchersView
{
    private static readonly double[] EntryColumns = [240, 330, 120, 190, 190, 40];
    private static readonly Color EntryLineColor = Color.FromArgb("#A9B8C7");
    private static readonly Color EntryMutedColor = Color.FromArgb("#6B7A8C");
    private static readonly Color EntryPlaceholderColor = Color.FromArgb("#9AA7B5");
    private static readonly Color EntryGreenColor = Color.FromArgb("#15803D");
    private static readonly Color EntryRedColor = Color.FromArgb("#B42318");
    private const double EntryTableWidth = 1116;
    private View _entryPage;
    private ScrollView _entryScroll;
    private CancellationTokenRegistration _entryRegistration;

    private void OpenEntryPage(View content, CancellationToken ct)
    {
        CloseEntryPage();
        var surface = new Grid { ZIndex = 45, AutomationId = "VoucherEntryPage" };
        surface.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#F4F6F7"), Color.FromArgb("#0F1720"));
        _entryScroll = new ScrollView
        {
            Content = new Grid
            {
                Padding = new Thickness(20, 14),
                Children =
                {
                    new VerticalStackLayout
                    {
                        Spacing = 10,
                        MaximumWidthRequest = 1200,
                        HorizontalOptions = LayoutOptions.Center,
                        Children = { content }
                    }
                }
            }
        };
        surface.Children.Add(_entryScroll);
        PageSurface.Children.Add(surface);
        _entryPage = surface;
        _entryRegistration = ct.Register(() => MainThread.BeginInvokeOnMainThread(CloseEntryPage));
    }

    private void CloseEntryPage()
    {
        _entryRegistration.Dispose();
        _entryRegistration = default;
        _entryScroll = null;
        if (_entryPage is not { } page)
            return;
        _entryPage = null;
        PageSurface.Children.Remove(page);
    }

    private async Task ShowVoucherEntryAsync(CancellationToken ct)
    {
        var accounts = (await Get<ShopAccountingAccount[]>(Root + "/accounts", ct))
            .Where(account => account.IsActive && account.IsLeaf)
            .OrderBy(account => account.AccountCode, StringComparer.Ordinal)
            .ToArray();
        ct.ThrowIfCancellationRequested();
        var period = await ReadPeriod(ct);
        ct.ThrowIfCancellationRequested();

        var lines = new List<VoucherEntryLine>();
        var table = new VerticalStackLayout { Spacing = 0, WidthRequest = EntryTableWidth };
        var debitTotal = AmountTotalLabel();
        var creditTotal = AmountTotalLabel();
        var words = new Label { FontSize = 12, LineBreakMode = LineBreakMode.WordWrap, TextColor = EntryMutedColor };
        var difference = new Label { FontSize = 13, FontAttributes = FontAttributes.Bold };
        var differenceFrame = new Border { Padding = new Thickness(10, 4), StrokeThickness = 1, VerticalOptions = LayoutOptions.Center };
        differenceFrame.Content = difference;
        var count = new Label { FontSize = 12, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center };
        var error = new Label
        {
            Text = "",
            FontSize = 12,
            TextColor = EntryRedColor,
            IsVisible = false,
            LineBreakMode = LineBreakMode.WordWrap,
            AutomationId = "VoucherEntryError"
        };
        var number = 0;

        var date = new DatePicker
        {
            Date = DefaultVoucherDate(),
            MinimumDate = Month.ToDateTime(TimeOnly.MinValue),
            MaximumDate = End.ToDateTime(TimeOnly.MinValue),
            Format = "yyyy-MM-dd",
            WidthRequest = 158,
            AutomationId = "VoucherDraftDate"
        };
        var memo = new Entry
        {
            Placeholder = "选填，仅作本凭证说明",
            MaxLength = 500,
            WidthRequest = 230,
            AutomationId = "VoucherDraftMemo"
        };

        void RefreshTotals()
        {
            var debit = lines.Sum(line => line.DebitAmount);
            var credit = lines.Sum(line => line.CreditAmount);
            debitTotal.Text = VoucherEntryAmount.Total(debit);
            creditTotal.Text = VoucherEntryAmount.Total(credit);
            var delta = debit - credit;
            if (debit == 0 && credit == 0)
            {
                difference.Text = "尚未录入金额";
                difference.TextColor = EntryMutedColor;
                differenceFrame.Stroke = EntryLineColor;
                differenceFrame.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#F8FAFC"), Color.FromArgb("#243244"));
            }
            else if (delta == 0)
            {
                difference.Text = "借贷平衡";
                difference.TextColor = EntryGreenColor;
                differenceFrame.Stroke = Color.FromArgb("#86C9A6");
                differenceFrame.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#ECFDF3"), Color.FromArgb("#173B2C"));
            }
            else
            {
                difference.Text = $"借贷差额 {VoucherEntryAmount.Total(Math.Abs(delta))}";
                difference.TextColor = EntryRedColor;
                differenceFrame.Stroke = Color.FromArgb("#E8A6A0");
                differenceFrame.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#FEF3F2"), Color.FromArgb("#3B2021"));
            }
            words.Text = debit == 0 && credit == 0
                ? "合计人民币（大写）：—"
                : $"合计人民币（大写）：{VoucherEntryAmount.Uppercase(debit) ?? "—"}";
            count.Text = $"共 {lines.Count(line => !line.IsBlank)} 条有效分录";
        }

        void Remove(VoucherEntryLine line)
        {
            if (lines.Count <= 1)
                return;
            lines.Remove(line);
            table.Children.Remove(line.Row);
            RefreshTotals();
        }

        VoucherEntryLine AddLine(ShopAccountingAccount account = null, string summary = null)
        {
            var line = new VoucherEntryLine(++number, RefreshTotals);
            if (account is not null)
                line.SetAccount(account);
            if (!string.IsNullOrWhiteSpace(summary))
                line.Summary.Text = summary;
            line.Row = BuildEntryRow(line);
            lines.Add(line);
            table.Children.Insert(table.Children.Count - 1, line.Row);
            RefreshTotals();
            return line;
        }

        async Task ChooseAccountAsync(VoucherEntryLine line)
        {
            var account = await ShowAccountPickerAsync(accounts, line.Account, ct);
            if (account is null)
                return;
            line.SetAccount(account);
            line.Debit.Focus();
        }

        void MoveNext(VoucherEntryLine line)
        {
            var index = lines.IndexOf(line);
            var next = index >= 0 && index + 1 < lines.Count ? lines[index + 1] : AddLine(null, line.Summary.Text);
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(60), () => next.Summary.Focus());
        }

        Grid BuildEntryRow(VoucherEntryLine line)
        {
            var row = EntryRowGrid();
            row.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#18222F"));

            line.Summary.Margin = new Thickness(8, 0);
            SemanticProperties.SetDescription(line.Summary, $"第 {line.Number} 条分录摘要");
            line.Summary.Completed += async (_, _) => await ChooseAccountAsync(line);
            EntryCell(row, line.Summary, 0);

            var accountText = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                Padding = new Thickness(8, 0)
            };
            var accountStack = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
            accountStack.Children.Add(line.AccountText);
            accountStack.Children.Add(line.AccountHint);
            accountText.Add(accountStack);
            accountText.Add(new Label { Text = "▾", FontSize = 12, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center }, 1, 0);
            var accountTap = new TapGestureRecognizer();
            accountTap.Tapped += async (_, _) => await ChooseAccountAsync(line);
            accountText.GestureRecognizers.Add(accountTap);
            SemanticProperties.SetDescription(accountText, "选择会计科目");
            EntryCell(row, accountText, 1);

            line.AuxText.Padding = new Thickness(8, 0);
            line.AuxText.VerticalOptions = LayoutOptions.Fill;
            line.AuxText.VerticalTextAlignment = TextAlignment.Center;
            var auxTap = new TapGestureRecognizer();
            auxTap.Tapped += (_, _) => ShowAuxiliaryDialog(line, ct);
            line.AuxText.GestureRecognizers.Add(auxTap);
            SemanticProperties.SetDescription(line.AuxText, "编辑辅助核算");
            EntryCell(row, line.AuxText, 2);

            line.Debit.Margin = new Thickness(6, 0);
            SemanticProperties.SetDescription(line.Debit, $"第 {line.Number} 条分录借方金额");
            line.Debit.Completed += (_, _) => MoveNext(line);
            EntryCell(row, line.Debit, 3);
            line.Credit.Margin = new Thickness(6, 0);
            SemanticProperties.SetDescription(line.Credit, $"第 {line.Number} 条分录贷方金额");
            line.Credit.Completed += (_, _) => MoveNext(line);
            EntryCell(row, line.Credit, 4);

            var remove = new Button
            {
                Text = "✕",
                FontSize = 13,
                WidthRequest = 30,
                HeightRequest = 30,
                MinimumHeightRequest = 30,
                Padding = 0,
                CornerRadius = 15,
                BackgroundColor = Colors.Transparent,
                TextColor = EntryMutedColor,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                AutomationId = $"VoucherRemoveLine{line.Number}"
            };
            remove.Clicked += (_, _) => Remove(line);
            ToolTipProperties.SetText(remove, "删除这条分录");
            SemanticProperties.SetDescription(remove, $"删除第 {line.Number} 条分录");
            EntryCell(row, remove, 5);
            return row;
        }

        async Task SaveAsync(CancellationToken token)
        {
            error.IsVisible = false;
            try
            {
                var active = lines.Where(line => !line.IsBlank).ToList();
                var entries = active.Select(line => line.Input()).ToArray();
                if (entries.Length < 2)
                    throw new HelpValidationException(HelpKeys.VoucherUnbalanced, "凭证至少需要两条有效分录，每行选择一个科目并填写借方或贷方金额。");
                var debit = entries.Sum(entry => entry.Debit);
                var credit = entries.Sum(entry => entry.Credit);
                if (debit != credit)
                    throw new HelpValidationException(HelpKeys.VoucherUnbalanced,
                        $"凭证借贷不平：借方合计 {VoucherEntryAmount.Total(debit)}，贷方合计 {VoucherEntryAmount.Total(credit)}，" +
                        $"相差 {VoucherEntryAmount.Total(Math.Abs(debit - credit))}。请补平后再保存。");
                if (date.Date is not DateTime pickedDate)
                    throw new FormatException("请选择凭证日期。");
                var input = new ShopVoucherDraft(Guid.Empty, DateOnly.FromDateTime(pickedDate), entries, Clean(memo));
                var fingerprint = ShopRegistrationService.OperationFingerprint(input);
                if (_draftFingerprint != fingerprint)
                {
                    _draftFingerprint = fingerprint;
                    _draftKey = Guid.NewGuid();
                }
                await Post<ShopVoucherDraft, ShopVoucherDetail>(Root + "/vouchers", input with { VoucherKey = _draftKey }, null, token);
                token.ThrowIfCancellationRequested();
                // Keep the request fingerprint until the list refresh succeeds: a retry replays the
                // same idempotency key instead of creating a second draft when the refresh is interrupted.
                await RefreshAsync(token);
                _draftFingerprint = null;
                CloseEntryPage();
                Message("草稿已保存，尚未过账。可在凭证列表打开核对，补充原单资料后确认过账。");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
                if (_entryScroll is { } scroll)
                    await scroll.ScrollToAsync(0, 0, true);
                throw;
            }
        }

        // ---- page head ---------------------------------------------------
        async Task BackAsync()
        {
            if (lines.Any(line => !line.IsBlank)
                && !await DisplayAlertAsync("放弃填制凭证", "当前凭证尚未保存，返回后将丢失已录入的分录。", "放弃并返回", "继续填制"))
                return;
            CloseEntryPage();
        }

        var back = new Button
        {
            Text = "‹ 返回会计凭证",
            FontSize = 13,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            TextColor = Color.FromArgb("#0F766E"),
            Padding = new Thickness(0, 6),
            AutomationId = "VoucherEntryBack"
        };
        back.Clicked += async (_, _) => await BackAsync();
        var backToList = new Button { Text = "返回凭证列表", FontSize = 13, AutomationId = "VoucherDraftCancel", Margin = new Thickness(0, 0, 8, 0) };
        backToList.Clicked += async (_, _) => await BackAsync();
        var head = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        head.Add(back);
        head.Add(new Label
        {
            Text = $"{Month:yyyy-MM} · {PeriodLabel(period)} · 当前角色：{RoleName(Role)}",
            FontSize = 12,
            TextColor = EntryMutedColor,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center
        }, 2, 0);
        var title = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                BusinessPageTypography.Title("填制凭证", "VoucherEntryTitle"),
                new Border
                {
                    Padding = new Thickness(8, 2),
                    StrokeThickness = 1,
                    Stroke = Color.FromArgb("#F2D59B"),
                    BackgroundColor = Color.FromArgb("#FFFBEB"),
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 99 },
                    Content = new Label { Text = "尚未保存", FontSize = 11, TextColor = Color.FromArgb("#B45309") }
                }
            }
        };

        var save = new Button
        {
            Text = "保存草稿",
            FontSize = 14,
            AutomationId = "VoucherSaveDraft",
            BackgroundColor = Color.FromArgb("#00857D"),
            TextColor = Colors.White,
            Padding = new Thickness(16, 6),
            CornerRadius = 6
        };
        var add = Action("＋ 插入分录", "VoucherAddLine", _ =>
        {
            var line = AddLine(null, lines.Count == 0 ? null : lines[^1].Summary.Text);
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(60), () => line.Summary.Focus());
            return Task.CompletedTask;
        });
        add.FontSize = 13;
        add.Margin = new Thickness(0, 0, 8, 0);

        Button bottomSave = null;
        Button bottomBack = null;
        var saving = false;
        void SetBusy(bool busy)
        {
            saving = busy;
            add.IsEnabled = !busy;
            back.IsEnabled = !busy;
            backToList.IsEnabled = !busy;
            save.IsEnabled = !busy;
            if (bottomSave is not null)
                bottomSave.IsEnabled = !busy;
            if (bottomBack is not null)
                bottomBack.IsEnabled = !busy;
        }
        save.Clicked += async (_, _) =>
        {
            if (saving)
                return;
            SetBusy(true);
            try { await RunAsync(SaveAsync); }
            finally
            {
                if (_entryPage is not null)
                    SetBusy(false);
            }
        };

        var toolbar = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            AlignItems = FlexAlignItems.Center,
            JustifyContent = FlexJustify.SpaceBetween
        };
        toolbar.Children.Add(title);
        var actions = new FlexLayout { Direction = FlexDirection.Row, Wrap = FlexWrap.Wrap, AlignItems = FlexAlignItems.Center };
        actions.Children.Add(add);
        actions.Children.Add(backToList);
        actions.Children.Add(save);
        toolbar.Children.Add(actions);

        var hint = new Label
        {
            Text = "操作提示　填写摘要后按 Enter 选择科目；金额精确到分，最多两位小数；借方和贷方只填一侧，另一侧自动清空；合计与大写金额随录入更新。",
            FontSize = 12,
            TextColor = EntryMutedColor,
            LineBreakMode = LineBreakMode.WordWrap
        };

        // ---- sheet -------------------------------------------------------
        var sheet = new VerticalStackLayout { Spacing = 0 };
        sheet.Children.Add(new Label
        {
            Text = "记账凭证",
            FontSize = BusinessPageTypography.TitleSize,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10)
        });

        var meta = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            AlignItems = FlexAlignItems.Start,
            JustifyContent = FlexJustify.Start,
            Margin = new Thickness(0, 0, 0, 10)
        };
        meta.Children.Add(MetaBlock("凭证字号", new Label { Text = "手工草稿 · 待编号", FontSize = 14, VerticalOptions = LayoutOptions.Center }));
        meta.Children.Add(MetaBlock("凭证日期", date));
        meta.Children.Add(MetaBlock("原单资料", new Label { Text = "保存后可补，最多 5 份", FontSize = 12, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center }));
        meta.Children.Add(MetaBlock("凭证备注", memo));
        meta.Children.Add(MetaBlock("制单人", new Label { Text = RoleName(Role), FontSize = 14, VerticalOptions = LayoutOptions.Center }));
        sheet.Children.Add(meta);

        table.Children.Add(BuildEntryHeader());
        table.Children.Add(BuildEntryTotalRow(debitTotal, creditTotal));
        sheet.Children.Add(new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Default,
            Content = table,
            AutomationId = "VoucherEntryTable"
        });

        var balanceStrip = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            AlignItems = FlexAlignItems.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        balanceStrip.Children.Add(differenceFrame);
        words.Margin = new Thickness(12, 6, 12, 6);
        words.VerticalOptions = LayoutOptions.Center;
        balanceStrip.Children.Add(words);
        count.Margin = new Thickness(12, 6, 0, 6);
        balanceStrip.Children.Add(count);
        sheet.Children.Add(balanceStrip);

        var signature = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Margin = new Thickness(0, 12, 0, 4) };
        signature.Add(new Label { Text = $"制单人：{RoleName(Role)}", FontSize = 12, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center });
        signature.Add(new Label { Text = "草稿 · 未过账", FontSize = 12, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center }, 1, 0);
        sheet.Children.Add(signature);

        var paper = new Border
        {
            Content = sheet,
            Padding = new Thickness(14, 6),
            StrokeThickness = 1,
            Stroke = EntryLineColor,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            AutomationId = "VoucherEntrySheet"
        };
        paper.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#141D29"));

        var note = new Label
        {
            Text = "保存只生成草稿，不会自动过账。过账后生成凭证号并计入账簿；原单图片、PDF 在保存后从凭证详情补充。借贷不平、科目非明细或期间已结账时，保存会被拒绝并说明原因。",
            FontSize = 12,
            TextColor = EntryMutedColor,
            LineBreakMode = LineBreakMode.WordWrap
        };

        bottomSave = new Button
        {
            Text = "保存草稿",
            FontSize = 14,
            AutomationId = "VoucherSaveDraftBottom",
            BackgroundColor = Color.FromArgb("#00857D"),
            TextColor = Colors.White,
            Padding = new Thickness(16, 6),
            CornerRadius = 6
        };
        bottomSave.Clicked += async (_, _) =>
        {
            if (saving)
                return;
            SetBusy(true);
            try { await RunAsync(SaveAsync); }
            finally
            {
                if (_entryPage is not null)
                    SetBusy(false);
            }
        };
        bottomBack = new Button { Text = "返回凭证列表", FontSize = 13, AutomationId = "VoucherDraftCancelBottom", Margin = new Thickness(0, 0, 8, 0) };
        bottomBack.Clicked += async (_, _) => await BackAsync();
        var bottom = new FlexLayout { Direction = FlexDirection.Row, Wrap = FlexWrap.Wrap, JustifyContent = FlexJustify.End, AlignItems = FlexAlignItems.Center };
        bottom.Children.Add(bottomBack);
        bottom.Children.Add(bottomSave);

        var content = new VerticalStackLayout { Spacing = 10 };
        content.Children.Add(head);
        content.Children.Add(toolbar);
        content.Children.Add(hint);
        content.Children.Add(error);
        content.Children.Add(paper);
        content.Children.Add(note);
        content.Children.Add(bottom);

        AddLine();
        AddLine();
        RefreshTotals();
        OpenEntryPage(content, ct);
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(150), () =>
        {
            if (_entryPage is not null && lines.Count > 0)
                lines[0].Summary.Focus();
        });
    }

    private DateTime DefaultVoucherDate()
    {
        var today = DateTime.UtcNow.AddHours(8).Date;
        return today.Year == Month.Year && today.Month == Month.Month ? today : Month.ToDateTime(TimeOnly.MinValue);
    }

    private static string RoleName(string role) => role switch
    {
        "Owner" => "店主",
        "Accountant" => "会计",
        "Cashier" => "收银员",
        "Viewer" => "只读人员",
        _ => role ?? "当前操作员"
    };

    private static View MetaBlock(string caption, View value) => new VerticalStackLayout
    {
        Spacing = 2,
        MinimumWidthRequest = 150,
        Margin = new Thickness(0, 0, 16, 8),
        Children =
        {
            new Label { Text = caption, FontSize = 12, TextColor = EntryMutedColor },
            value
        }
    };

    private static Label AmountTotalLabel() => new()
    {
        Text = "0.00",
        FontSize = BusinessPageTypography.BodySize,
        FontAttributes = FontAttributes.Bold,
        HorizontalTextAlignment = TextAlignment.End,
        VerticalOptions = LayoutOptions.Center,
        Margin = new Thickness(8, 0)
    };

    private static Grid EntryRowGrid()
    {
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0, WidthRequest = EntryTableWidth };
        foreach (var width in EntryColumns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(width)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1)));
        }
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(46)));
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(1)));
        var border = new BoxView { Color = EntryLineColor };
        grid.Add(border, 0, 1);
        Grid.SetColumnSpan(border, grid.ColumnDefinitions.Count);
        for (var column = 1; column < grid.ColumnDefinitions.Count; column += 2)
            grid.Add(new BoxView { Color = EntryLineColor }, column, 0);
        return grid;
    }

    private static void EntryCell(Grid grid, View view, int column) => grid.Add(view, column * 2, 0);

    private static Grid BuildEntryHeader()
    {
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0, WidthRequest = EntryTableWidth };
        foreach (var width in EntryColumns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(width)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1)));
        }
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(34)));
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(24)));
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(1)));
        grid.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#EEF5F3"), Color.FromArgb("#21313C"));

        for (var column = 1; column < grid.ColumnDefinitions.Count; column += 2)
        {
            var separator = new BoxView { Color = EntryLineColor };
            grid.Add(separator, column, 0);
            Grid.SetRowSpan(separator, 2);
        }
        var bottom = new BoxView { Color = EntryLineColor };
        grid.Add(bottom, 0, 2);
        Grid.SetColumnSpan(bottom, grid.ColumnDefinitions.Count);

        HeaderCell(grid, "摘要", 0);
        HeaderCell(grid, "会计科目", 1);
        HeaderCell(grid, "辅助核算", 2);
        HeaderCell(grid, "借方金额", 3, TextAlignment.Center, 1);
        HeaderCell(grid, "贷方金额", 4, TextAlignment.Center, 1);
        HeaderCell(grid, "", 5);

        grid.Add(AmountRuler(), 6, 1);
        grid.Add(AmountRuler(), 8, 1);
        return grid;
    }

    private static void HeaderCell(Grid grid, string text, int column, TextAlignment alignment = TextAlignment.Start, int rowSpan = 2)
    {
        var label = new Label
        {
            Text = text,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = alignment,
            Padding = new Thickness(8, 0)
        };
        grid.Add(label, column * 2, 0);
        if (rowSpan > 1)
            Grid.SetRowSpan(label, rowSpan);
    }

    private static View AmountRuler()
    {
        var ruler = new Grid { ColumnSpacing = 0, HorizontalOptions = LayoutOptions.Fill };
        foreach (var _ in "亿千百十万千百十元角分")
            ruler.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        var index = 0;
        foreach (var unit in "亿千百十万千百十元角分")
            ruler.Add(new Label
            {
                Text = unit.ToString(),
                FontSize = 11,
                TextColor = EntryMutedColor,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalOptions = LayoutOptions.Center
            }, index++, 0);
        SemanticProperties.SetDescription(ruler, "金额数位：亿 千 百 十 万 千 百 十 元 角 分");
        return ruler;
    }

    private static Grid BuildEntryTotalRow(Label debit, Label credit)
    {
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0, WidthRequest = EntryTableWidth };
        foreach (var width in EntryColumns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(width)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1)));
        }
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(42)));
        grid.RowDefinitions.Add(new RowDefinition(new GridLength(1)));
        grid.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#F8FAFC"), Color.FromArgb("#1D2938"));
        for (var column = 1; column < grid.ColumnDefinitions.Count; column += 2)
            grid.Add(new BoxView { Color = EntryLineColor }, column, 0);
        var border = new BoxView { Color = EntryLineColor };
        grid.Add(border, 0, 1);
        Grid.SetColumnSpan(border, grid.ColumnDefinitions.Count);

        var label = new Label
        {
            Text = "合计",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            Padding = new Thickness(8, 0)
        };
        grid.Add(label, 0, 0);
        grid.Add(debit, 6, 0);
        grid.Add(credit, 8, 0);
        return grid;
    }

    private static string AuxiliaryName(string auxiliary)
    {
        if (string.IsNullOrWhiteSpace(auxiliary))
            return "";
        var names = auxiliary.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part switch
            {
                "Customer" => "客户",
                "Supplier" => "供应商",
                "Product" => "商品",
                "Warehouse" => "仓库",
                "FundAccount" => "资金账户",
                "Platform" => "平台",
                "PlatformOrBank" => "平台／银行",
                "Employee" => "员工",
                "EmployeeOrCounterparty" => "员工／往来方",
                "Asset" => "资产",
                "Department" => "部门",
                "Tax" => "税项",
                "Order" => "订单",
                _ => part
            });
        return string.Join("／", names);
    }

    private async Task<ShopAccountingAccount> ShowAccountPickerAsync(ShopAccountingAccount[] accounts, ShopAccountingAccount current, CancellationToken ct)
    {
        var chosen = new TaskCompletionSource<ShopAccountingAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new SearchBar { Placeholder = "输入科目编码或名称", AutomationId = "VoucherAccountSearch" };
        var list = new VerticalStackLayout { Spacing = 0 };
        var hint = new Label { Text = "仅显示本店启用且可记账的明细科目。", FontSize = 12, TextColor = EntryMutedColor };
        var panel = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            HeightRequest = 540,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(BusinessPageTypography.Section("选择会计科目"));
        var close = new Button
        {
            Text = "×",
            FontSize = 20,
            WidthRequest = 38,
            HeightRequest = 34,
            MinimumHeightRequest = 34,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            AutomationId = "VoucherAccountClose"
        };
        header.Add(close, 1, 0);
        panel.Add(header);
        panel.Add(search, 0, 1);
        panel.Add(new ScrollView { Content = list }, 0, 2);
        panel.Add(hint, 0, 3);

        var modal = new VoucherModal(PageSurface, panel, ct, () => chosen.TrySetResult(null));
        void Finish(ShopAccountingAccount account)
        {
            chosen.TrySetResult(account);
            modal.Close();
        }
        close.Clicked += (_, _) => modal.Close();

        void Render(string term)
        {
            list.Children.Clear();
            var matches = accounts
                .Where(account => string.IsNullOrWhiteSpace(term)
                    || account.AccountCode.StartsWith(term, StringComparison.OrdinalIgnoreCase)
                    || account.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            hint.Text = matches.Length == 0
                ? "没有匹配的启用明细科目，请调整关键词。"
                : $"共 {matches.Length} 个科目；输入编码或名称可缩小范围。";
            foreach (var account in matches.Take(200))
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(10, 9) };
                row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(78)));
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                row.Add(new Label { Text = account.AccountCode, FontSize = 13, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center }, 0, 0);
                row.Add(new Label { Text = account.Name, FontSize = 14, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 }, 1, 0);
                if (account.Auxiliary is { Length: > 0 } auxiliary)
                    row.Add(new Label { Text = AuxiliaryName(auxiliary), FontSize = 11, TextColor = EntryMutedColor, VerticalOptions = LayoutOptions.Center }, 2, 0);
                if (current?.Id == account.Id)
                    row.Add(new Label { Text = "✓ 当前", FontSize = 11, TextColor = Color.FromArgb("#00857D"), VerticalOptions = LayoutOptions.Center }, 2, 0);
                var item = new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = EntryLineColor } } };
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => Finish(account);
                item.GestureRecognizers.Add(tap);
                SemanticProperties.SetDescription(item, $"选择科目 {account.AccountCode} {account.Name}");
                list.Children.Add(item);
            }
            if (matches.Length > 200)
                list.Children.Add(new Label { Text = "仅显示前 200 个科目，请输入编码或名称继续筛选。", FontSize = 12, TextColor = EntryMutedColor, Padding = new Thickness(8, 10) });
        }

        search.TextChanged += (_, _) => Render(search.Text?.Trim() ?? "");
        search.SearchButtonPressed += (_, _) => Render(search.Text?.Trim() ?? "");
        Render("");
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(120), () => search.Focus());
        var result = await chosen.Task;
        modal.Close();
        return result;
    }

    private void ShowAuxiliaryDialog(VoucherEntryLine line, CancellationToken ct)
    {
        var key = new Entry { Text = line.AuxiliaryKey ?? "", Placeholder = "例如 fund:3；一般留空", MaxLength = 200 };
        var supplier = new Entry { Text = line.SupplierId ?? "", Keyboard = Keyboard.Numeric, Placeholder = "可留空" };
        var customer = new Entry { Text = line.CustomerId ?? "", Keyboard = Keyboard.Numeric, Placeholder = "可留空" };
        var product = new Entry { Text = line.ProductId ?? "", Keyboard = Keyboard.Numeric, Placeholder = "可留空" };
        var warehouse = new Entry { Text = line.WarehouseId ?? "", Keyboard = Keyboard.Numeric, Placeholder = "可留空" };
        var error = new Label { FontSize = 12, TextColor = EntryRedColor, IsVisible = false };
        var requirement = line.Account?.Auxiliary is { Length: > 0 } auxiliary
            ? $"本科目辅助核算：{AuxiliaryName(auxiliary)}。辅助项通常由采购、销售等原单生成，手工凭证可以留空。"
            : "本科目未配置辅助核算，一般无需填写。";

        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(new Label { Text = line.Account is null ? "请先选择科目。" : $"{line.Account.AccountCode}  {line.Account.Name}", FontSize = 14, FontAttributes = FontAttributes.Bold });
        body.Children.Add(new Label { Text = requirement, FontSize = 12, TextColor = EntryMutedColor, LineBreakMode = LineBreakMode.WordWrap });
        body.Children.Add(Field("辅助项", key));
        body.Children.Add(Pair(Field("供应商编号", supplier), Field("客户编号", customer)));
        body.Children.Add(Pair(Field("商品编号", product), Field("仓库编号", warehouse)));
        body.Children.Add(error);

        var save = new Button { Text = "确定", BackgroundColor = Color.FromArgb("#00857D"), TextColor = Colors.White, HorizontalOptions = LayoutOptions.End };
        var cancel = new Button { Text = "取消", HorizontalOptions = LayoutOptions.End };
        var buttons = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End, Children = { cancel, save } };
        var panel = new VerticalStackLayout { Padding = 18, Spacing = 12, WidthRequest = 520 };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(BusinessPageTypography.Section("辅助核算"));
        var close = new Button { Text = "×", FontSize = 20, WidthRequest = 38, HeightRequest = 34, MinimumHeightRequest = 34, Padding = 0, BackgroundColor = Colors.Transparent };
        header.Add(close, 1, 0);
        panel.Children.Add(header);
        panel.Children.Add(body);
        panel.Children.Add(buttons);

        var modal = new VoucherModal(PageSurface, panel, ct, maxWidth: 560, maxHeight: 640);
        close.Clicked += (_, _) => modal.Close();
        cancel.Clicked += (_, _) => modal.Close();
        save.Clicked += (_, _) =>
        {
            if (!TryAuxiliaryId(supplier, "供应商") || !TryAuxiliaryId(customer, "客户")
                || !TryAuxiliaryId(product, "商品") || !TryAuxiliaryId(warehouse, "仓库"))
                return;
            line.AuxiliaryKey = Trim(key.Text);
            line.SupplierId = Trim(supplier.Text);
            line.CustomerId = Trim(customer.Text);
            line.ProductId = Trim(product.Text);
            line.WarehouseId = Trim(warehouse.Text);
            line.RefreshAuxiliary();
            modal.Close();
        };

        bool TryAuxiliaryId(Entry entry, string caption)
        {
            var text = Trim(entry.Text);
            if (text is null)
                return true;
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                error.Text = $"{caption}编号应为正整数，或留空。";
                error.IsVisible = true;
                return false;
            }
            return true;
        }
    }

    private static string Trim(string text)
    {
        var value = text?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private sealed class VoucherEntryLine
    {
        private readonly Action _changed;
        private bool _syncing;

        internal VoucherEntryLine(int number, Action changed)
        {
            Number = number;
            _changed = changed;
            Summary = new Entry
            {
                Placeholder = "填写业务摘要",
                FontSize = 14,
                MaxLength = 500,
                BackgroundColor = Colors.Transparent,
                HeightRequest = 38,
                VerticalOptions = LayoutOptions.Center,
                ReturnType = ReturnType.Next,
                ClassId = "VoucherCellEntry",
                AutomationId = $"VoucherSummary{number}"
            };
            Debit = AmountEntry(number, "VoucherDebit");
            Credit = AmountEntry(number, "VoucherCredit");
            AccountText = new Label
            {
                Text = "请选择科目",
                FontSize = 14,
                TextColor = EntryPlaceholderColor,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            };
            AccountHint = new Label
            {
                Text = "",
                FontSize = 11,
                TextColor = EntryMutedColor,
                IsVisible = false,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            };
            AuxText = new Label
            {
                Text = "—",
                FontSize = 12,
                TextColor = EntryMutedColor,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            };

            Debit.TextChanged += (_, _) => OnAmount(Debit, Credit);
            Credit.TextChanged += (_, _) => OnAmount(Credit, Debit);
            Debit.Unfocused += (_, _) => Normalize(Debit);
            Credit.Unfocused += (_, _) => Normalize(Credit);
        }

        internal int Number { get; }
        internal Entry Summary { get; }
        internal Entry Debit { get; }
        internal Entry Credit { get; }
        internal Label AccountText { get; }
        internal Label AccountHint { get; }
        internal Label AuxText { get; }
        internal Grid Row { get; set; }
        internal ShopAccountingAccount Account { get; private set; }
        internal string AuxiliaryKey { get; set; }
        internal string SupplierId { get; set; }
        internal string CustomerId { get; set; }
        internal string ProductId { get; set; }
        internal string WarehouseId { get; set; }

        internal decimal DebitAmount => VoucherEntryAmount.TryParse(Debit.Text, out var value) ? value : 0;
        internal decimal CreditAmount => VoucherEntryAmount.TryParse(Credit.Text, out var value) ? value : 0;

        internal bool IsBlank =>
            Account is null && DebitAmount == 0 && CreditAmount == 0
            && string.IsNullOrWhiteSpace(Summary.Text)
            && string.IsNullOrWhiteSpace(AuxiliaryKey) && string.IsNullOrWhiteSpace(SupplierId)
            && string.IsNullOrWhiteSpace(CustomerId) && string.IsNullOrWhiteSpace(ProductId)
            && string.IsNullOrWhiteSpace(WarehouseId);

        internal void SetAccount(ShopAccountingAccount account)
        {
            Account = account;
            AccountText.Text = account is null ? "请选择科目" : $"{account.AccountCode}  {account.Name}";
            AccountText.ClearValue(Label.TextColorProperty);
            if (account is null)
                AccountText.TextColor = EntryPlaceholderColor;
            var auxiliary = account?.Auxiliary;
            AccountHint.IsVisible = !string.IsNullOrWhiteSpace(auxiliary);
            AccountHint.Text = string.IsNullOrWhiteSpace(auxiliary) ? "" : $"辅助：{AuxiliaryName(auxiliary)}（可选）";
            RefreshAuxiliary();
        }

        internal void RefreshAuxiliary()
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(AuxiliaryKey))
                parts.Add(AuxiliaryKey.Trim());
            if (!string.IsNullOrWhiteSpace(SupplierId))
                parts.Add($"供应商 {SupplierId.Trim()}");
            if (!string.IsNullOrWhiteSpace(CustomerId))
                parts.Add($"客户 {CustomerId.Trim()}");
            if (!string.IsNullOrWhiteSpace(ProductId))
                parts.Add($"商品 {ProductId.Trim()}");
            if (!string.IsNullOrWhiteSpace(WarehouseId))
                parts.Add($"仓库 {WarehouseId.Trim()}");
            if (parts.Count > 0)
            {
                AuxText.Text = string.Join(" · ", parts);
                AuxText.ClearValue(Label.TextColorProperty);
                return;
            }
            AuxText.Text = "—";
            AuxText.TextColor = EntryMutedColor;
        }

        internal ShopVoucherLineInput Input()
        {
            if (Account is null)
                throw new FormatException($"第 {Number} 条分录还没有选择会计科目。");
            if (!VoucherEntryAmount.TryParse(Debit.Text, out var debit) || !VoucherEntryAmount.TryParse(Credit.Text, out var credit))
                throw new FormatException($"第 {Number} 条分录的金额格式不正确：请填写非负数，精确到分（最多两位小数）。");
            if ((debit == 0) == (credit == 0))
                throw new FormatException($"第 {Number} 条分录只能在借方或贷方填写一个正金额。");
            return new(Account.AccountCode, debit, credit,
                Id(SupplierId, "供应商"), Id(CustomerId, "客户"), Id(ProductId, "商品"), Id(WarehouseId, "仓库"),
                Trim(AuxiliaryKey), Trim(Summary.Text));
        }

        private long? Id(string text, string caption)
        {
            var value = Trim(text);
            if (value is null)
                return null;
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                throw new FormatException($"第 {Number} 条分录的{caption}编号应为正整数。");
            return id;
        }

        private void OnAmount(Entry source, Entry other)
        {
            if (_syncing)
                return;
            if (!string.IsNullOrWhiteSpace(source.Text) && !string.IsNullOrWhiteSpace(other.Text))
            {
                _syncing = true;
                other.Text = "";
                _syncing = false;
            }
            _changed();
        }

        private static void Normalize(Entry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.Text) && VoucherEntryAmount.TryParse(entry.Text, out var value))
                entry.Text = VoucherEntryAmount.Format(value);
        }

        private static Entry AmountEntry(int number, string id) => new()
        {
            Placeholder = "0.00",
            Keyboard = Keyboard.Numeric,
            FontSize = 14,
            HorizontalTextAlignment = TextAlignment.End,
            BackgroundColor = Colors.Transparent,
            HeightRequest = 38,
            VerticalOptions = LayoutOptions.Center,
            ReturnType = ReturnType.Done,
            ClassId = "VoucherCellEntry",
            ClearButtonVisibility = ClearButtonVisibility.Never,
            AutomationId = $"{id}{number}"
        };
    }
}
