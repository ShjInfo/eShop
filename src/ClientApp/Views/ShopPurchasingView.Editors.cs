using System.Globalization;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPurchasingView
{
    private async Task EditPurchaseAsync(ShopPurchaseOrder order, CancellationToken ct)
    {
        var suppliers = await OptionsAsync("suppliers", "", ct);
        var products = await OptionsAsync("products", "", ct);
        ct.ThrowIfCancellationRequested();
        var attempt = new ShopPurchasingAttempt();
        StartEditor(order is null ? "新建采购单" : $"编辑 {order.OrderNumber}");
        var supplier = OptionPicker("选择供应商", suppliers, order is null ? null : new(order.SupplierId, order.SupplierName));
        _editor.Children.Add(supplier);
        AddLookup("suppliers", supplier);
        var warehouse = WarehousePicker("选择收货仓", order?.WarehouseId);
        _editor.Children.Add(warehouse);
        var orderDate = new DatePicker { Date = (order?.OrderDate ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue) };
        AddField("下单日期", orderDate);
        var expected = Field("预计到货 yyyy-MM-dd（可选）", order?.ExpectedDate?.ToString("yyyy-MM-dd"));
        var remark = Field("备注（可选）", order?.Remark);
        var lines = new List<PurchaseFields>();
        var items = new VerticalStackLayout { Spacing = 10 };
        _editor.Children.Add(items);
        var nextLineIndex = 0;
        var preview = new Label { Text = "金额由服务端按四位小数计算。" };
        void AddLine(ShopPurchaseOrderLine original)
        {
            if (lines.Count >= 200) return;
            var panel = new VerticalStackLayout { Spacing = 4 };
            var product = OptionPicker("选择商品", products, original is null ? null : new(original.ProductId, original.ProductName));
            panel.Children.Add(product);
            AddLookup("products", product, panel);
            var index = nextLineIndex++;
            var qty = AddNumericField(panel, $"PurchaseQuantity{index}", "采购数量", original?.Quantity);
            var price = AddNumericField(panel, $"PurchaseUnitPrice{index}", "含税单价", original?.UnitPrice);
            var tax = AddNumericField(panel, $"PurchaseTaxRate{index}", "税率（%，例如 13 表示 13%）", original is null ? 0 : original.TaxRate * 100);
            var discount = AddNumericField(panel, $"PurchaseDiscount{index}", "折扣金额", original?.DiscountAmount ?? 0);
            var lineDate = new Entry { Placeholder = "行预计到货 yyyy-MM-dd", Text = original?.ExpectedDate?.ToString("yyyy-MM-dd") };
            panel.Children.Add(lineDate);
            var row = new PurchaseFields(product, qty, price, tax, discount, lineDate);
            lines.Add(row);
            items.Children.Add(panel);
            var remove = new Button { Text = "删除此行" };
            remove.Clicked += (_, _) => { lines.Remove(row); items.Children.Remove(panel); UpdatePreview(); };
            panel.Children.Add(remove);
            foreach (var field in new[] { qty, price, tax, discount })
                field.TextChanged += (_, _) => UpdatePreview();
            UpdatePreview();
        }

        void UpdatePreview()
        {
            decimal gross = 0, taxTotal = 0;
            foreach (var row in lines)
            {
                if (!TryDecimal(row.Quantity.Text, out var quantity) || !TryDecimal(row.Price.Text, out var price) ||
                    !TryDecimal(row.Tax.Text, out var tax) || !TryDecimal(row.Discount.Text, out var discount) ||
                    tax is < 0 or > 100 || quantity is <= 0 or >= 100_000_000_000_000m ||
                    price is < 0 or >= 100_000_000_000_000m)
                    continue;
                var raw = quantity * price - discount;
                if (raw is < 0 or >= 100_000_000_000_000m) continue;
                gross += Math.Round(raw, 4, MidpointRounding.AwayFromZero);
                taxTotal += Math.Round(raw * tax / (100 + tax), 4, MidpointRounding.AwayFromZero);
            }
            preview.Text = $"预计未税 {gross - taxTotal:N2} · 税 {taxTotal:N2} · 含税 {gross:N2}";
        }

        foreach (var line in order?.Lines ?? []) AddLine(line);
        if (lines.Count == 0) AddLine(null);
        var add = new Button { Text = "添加采购行" };
        add.Clicked += (_, _) => AddLine(null);
        _editor.Children.Add(add);
        _editor.Children.Add(preview);
        AddWrite(_editor, "保存采购草稿", async token =>
        {
            if (lines.Count == 0) throw new InvalidOperationException("至少填写一条采购明细。");
            var selectedSupplier = SelectedOption(supplier, "供应商");
            var selectedWarehouse = SelectedWarehouse(warehouse);
            var parsed = lines.Select(row => new ShopPurchaseOrderLineInput(SelectedOption(row.Product, "商品"),
                Number(row.Quantity), Number(row.Price), Number(row.Tax) / 100, Number(row.Discount), OptionalDate(row.Expected.Text))).ToArray();
            var date = DateOnly.FromDateTime(orderDate.Date ?? DateTime.Today);
            var due = OptionalDate(expected.Text);
            ShopPurchaseOrder saved;
            if (order is null)
            {
                var request = new ShopPurchaseOrderCreateRequest(Guid.Empty, selectedSupplier, selectedWarehouse, date, due, remark.Text, parsed);
                var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
                saved = await Post<ShopPurchaseOrderCreateRequest, ShopPurchaseOrder>("/purchases", request with { PurchaseOrderKey = key }, null, token);
            }
            else
            {
                var request = new ShopPurchaseOrderUpdateRequest(order.RowVersion, selectedSupplier, selectedWarehouse, date, due, remark.Text, parsed);
                var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
                saved = await _service.PutOperationAsync<ShopPurchaseOrderUpdateRequest, ShopPurchaseOrder>(
                    _shop, $"/purchases/{order.Id}", request, key.ToString("D"), token);
            }
            token.ThrowIfCancellationRequested();
            await LoadPageAsync(_page, token);
            await ShowPurchaseAsync(saved.Id, token);
            _message.Text = "采购草稿已保存。";
        });
    }

    private async Task OpenReceiptEditorAsync(ShopPurchaseOrder order, CancellationToken ct)
    {
        var orderLines = order.Lines.Where(line => line.ReceivedQuantity < line.Quantity).ToArray();
        var settings = new Dictionary<long, ShopProductExpirySettings>();
        if (_capabilities?.FeatureVersion >= 21)
        {
            foreach (var productId in orderLines.Select(line => line.ProductId).Distinct())
                settings[productId] = await Get<ShopProductExpirySettings>($"/inventory/expiry/products/{productId}", ct);
        }
        ct.ThrowIfCancellationRequested();
        var attempt = new ShopPurchasingAttempt();
        StartEditor("新建收货草稿");
        SetPurchasingHelp(HelpKeys.Receiving);
        AddPurchasingFieldHelp(HelpKeys.ReceiptFields);
        var lines = orderLines.Select(line =>
        {
            var qty = AddNumericField(_editor, $"ReceiptQuantity{line.Id}", $"收货数量 · {line.ProductName} · 剩余 {line.Quantity - line.ReceivedQuantity:0.####}", null);
            var batch = new Entry { Placeholder = $"{line.ProductName} 批次（可选）" };
            var production = new Entry { Placeholder = "生产日期 yyyy-MM-dd（可选）" };
            var setting = settings.GetValueOrDefault(line.ProductId);
            var expiry = new Entry { Placeholder = setting?.IsPerishable == true
                ? "有效期 yyyy-MM-dd（必填，可按保质期计算）" : "有效期 yyyy-MM-dd（可选）" };
            var shelfLife = new Entry { Placeholder = "保质期天数", Keyboard = Keyboard.Numeric,
                Text = setting?.ShelfLifeDays?.ToString(CultureInfo.InvariantCulture) };
            _editor.Children.Add(batch);
            _editor.Children.Add(production);
            if (setting?.IsPerishable == true)
            {
                _editor.Children.Add(shelfLife);
                var preview = new Label();
                _editor.Children.Add(preview);
                void ShowCalculatedExpiry()
                {
                    preview.Text = DateOnly.TryParseExact(production.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) && int.TryParse(shelfLife.Text, out var days) &&
                        days is >= 1 and <= 3650 && date <= DateOnly.MaxValue.AddDays(-days)
                        ? $"计算有效期：{date.AddDays(days):yyyy-MM-dd}" : "";
                }
                production.TextChanged += (_, _) => ShowCalculatedExpiry();
                shelfLife.TextChanged += (_, _) => ShowCalculatedExpiry();
            }
            _editor.Children.Add(expiry);
            return new ReceiptFields(line.Id, qty, batch, production, expiry, shelfLife, setting?.IsPerishable == true);
        }).ToArray();
        AddWrite(_editor, "保存收货草稿", async ct =>
        {
            var input = lines.Where(row => !string.IsNullOrWhiteSpace(row.Quantity.Text))
                .Select(row =>
                {
                    var productionDate = OptionalDate(row.Production.Text);
                    var expiryDate = OptionalDate(row.Expiry.Text);
                    int? days = null;
                    if (!string.IsNullOrWhiteSpace(row.ShelfLife.Text))
                        days = int.TryParse(row.ShelfLife.Text, out var parsed) && parsed is >= 1 and <= 3650
                            ? parsed : throw new FormatException("保质期须为 1 至 3650 天。");
                    if (row.Perishable && expiryDate is null && (productionDate is null || days is null))
                        throw new FormatException("生鲜商品须填写有效期，或填写生产日期和保质期天数。");
                    return new ShopGoodsReceiptLineInput(row.Id, Number(row.Quantity), row.Batch.Text, productionDate, expiryDate, days);
                }).ToArray();
            var request = new ShopGoodsReceiptCreateRequest(Guid.Empty, input);
            var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
            var saved = await Post<ShopGoodsReceiptCreateRequest, ShopGoodsReceipt>($"/purchases/{order.Id}/receipts",
                request with { GoodsReceiptKey = key }, null, ct);
            ct.ThrowIfCancellationRequested();
            await ShowReceiptAsync(saved.Id, ct);
            _message.Text = "收货草稿已保存。";
        });
    }

    private void OpenReturnEditor(ShopGoodsReceipt receipt)
    {
        var attempt = new ShopPurchasingAttempt();
        var receiptReason = _documentHelp.Text;
        StartEditor("按原收货行创建退货", () => SetPurchasingHelp(HelpKeys.Receiving, receiptReason));
        SetPurchasingHelp(HelpKeys.PurchaseReturns);
        AddPurchasingFieldHelp(HelpKeys.ReturnFields);
        var lines = receipt.Lines.Select(line =>
        {
            var qty = AddNumericField(_editor, $"ReturnQuantity{line.Id}", $"退货数量 · 商品 #{line.ProductId} · 原收货 {line.Quantity:0.####}", null);
            return (line.Id, Quantity: qty);
        }).ToArray();
        AddWrite(_editor, "保存退货草稿", async ct =>
        {
            var input = lines.Where(row => !string.IsNullOrWhiteSpace(row.Quantity.Text))
                .Select(row => new ShopPurchaseReturnLineInput(row.Id, Number(row.Quantity))).ToArray();
            var request = new ShopPurchaseReturnCreateRequest(Guid.Empty, input, SupplierId: receipt.SupplierId);
            var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
            var saved = await Post<ShopPurchaseReturnCreateRequest, ShopPurchaseReturn>($"/purchase-receipts/{receipt.Id}/returns",
                request with { PurchaseReturnKey = key }, null, ct);
            ct.ThrowIfCancellationRequested();
            await ShowReturnAsync(saved.Id, ct);
            _message.Text = "采购退货草稿已保存。";
        });
    }

    private async Task EditStockAsync(bool stocktake, CancellationToken ct)
    {
        var products = await OptionsAsync("products", "", ct);
        ct.ThrowIfCancellationRequested();
        var attempt = new ShopPurchasingAttempt();
        StartEditor(stocktake ? "新建盘点草稿" : "新建调拨草稿");
        SetPurchasingHelp(stocktake ? HelpKeys.Stocktake : HelpKeys.Transfer);
        AddPurchasingFieldHelp(stocktake ? HelpKeys.StocktakeFields : HelpKeys.TransferFields);
        var source = WarehousePicker(stocktake ? "选择盘点仓库" : "选择源仓", (_warehouse.SelectedItem as ShopWarehouseDto)?.Id);
        _editor.Children.Add(source);
        var target = WarehousePicker("选择目标仓", null);
        if (!stocktake) _editor.Children.Add(target);
        if (stocktake)
            _editor.Children.Add(new Label { Text = "盘盈建议填写单位成本，尤其是首次入库或账面均价为零时。留空会使用当前均价。" });
        var lines = new List<(Picker Product, Entry Quantity, Entry Cost)>();
        var nextLineIndex = 0;
        var items = new VerticalStackLayout { Spacing = 8 };
        _editor.Children.Add(items);
        void AddLine()
        {
            if (lines.Count >= 200) return;
            var panel = new VerticalStackLayout { Spacing = 4 };
            var product = OptionPicker("选择商品", products, null);
            panel.Children.Add(product);
            AddLookup("products", product, panel);
            var index = nextLineIndex++;
            var quantity = AddNumericField(panel, stocktake ? $"StocktakeQuantity{index}" : $"TransferQuantity{index}",
                stocktake ? "实盘数量" : "调拨数量", null);
            var cost = stocktake ? AddNumericField(panel, $"StocktakeGainCost{index}", "盘盈单位成本（建议填写）", null) : null;
            var line = (product, quantity, cost);
            lines.Add(line);
            items.Children.Add(panel);
            var remove = new Button { Text = "删除此行" };
            remove.Clicked += (_, _) => { lines.Remove(line); items.Children.Remove(panel); };
            panel.Children.Add(remove);
        }
        AddLine();
        var add = new Button { Text = "添加库存行" };
        add.Clicked += (_, _) => AddLine();
        _editor.Children.Add(add);
        AddWrite(_editor, stocktake ? "保存盘点草稿" : "保存调拨草稿", async token =>
        {
            if (lines.Count == 0) throw new FormatException("至少填写一条库存明细。");
            var warehouse = SelectedWarehouse(source);
            if (stocktake)
            {
                var request = new ShopStocktakeCreateRequest(Guid.Empty, warehouse, lines.Select(line =>
                    new ShopStocktakeLineInput(SelectedOption(line.Product, "商品"), Number(line.Quantity),
                        string.IsNullOrWhiteSpace(line.Cost.Text) ? null : Number(line.Cost))).ToArray());
                var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
                var saved = await Post<ShopStocktakeCreateRequest, ShopStocktakeDocument>("/inventory/stocktakes",
                    request with { StocktakeKey = key }, null, token);
                token.ThrowIfCancellationRequested();
                await LoadPageAsync(_page, token);
                await ShowStocktakeAsync(saved.Id, token);
            }
            else
            {
                var request = new ShopStockTransferCreateRequest(Guid.Empty, warehouse, SelectedWarehouse(target),
                    lines.Select(line => new ShopStockTransferLineInput(SelectedOption(line.Product, "商品"), Number(line.Quantity))).ToArray());
                var key = attempt.KeyFor(ShopRegistrationService.OperationFingerprint(request));
                var saved = await Post<ShopStockTransferCreateRequest, ShopStockTransferDocument>("/inventory/transfers",
                    request with { StockTransferKey = key }, null, token);
                token.ThrowIfCancellationRequested();
                await LoadPageAsync(_page, token);
                await ShowTransferAsync(saved.Id, token);
            }
            _message.Text = "库存草稿已保存。";
        });
    }

    private void StartEditor(string title, System.Action onClose = null)
    {
        _editor.Children.Clear();
        _editor.Children.Add(new Label { Text = title, FontAttributes = FontAttributes.Bold });
        var cancel = new Button { Text = "关闭编辑" };
        cancel.Clicked += (_, _) =>
        {
            _editor.Children.Clear();
            onClose?.Invoke();
        };
        _editor.Children.Add(cancel);
        _editor.Children.Add(_editorWriteHelp);
        ScrollTo(_editor);
    }

    private void AddLookup(string kind, Picker picker, Layout layout = null)
    {
        layout ??= _editor;
        var search = new Entry { Placeholder = kind == "products" ? "按名称或条码搜索商品" : "搜索供应商" };
        layout.Children.Add(search);
        layout.Children.Add(Action("查找选项", async ct =>
        {
            var options = await OptionsAsync(kind, search.Text, ct);
            ct.ThrowIfCancellationRequested();
            var selected = picker.SelectedItem as ShopPurchasingOption;
            SetOptions(picker, options, selected);
            if (options.Length == 0) _message.Text = "没有符合条件的选项。";
        }));
    }

    private async Task<ShopPurchasingOption[]> OptionsAsync(string kind, string search, CancellationToken ct) =>
        (await Get<ShopInventoryReportPage<ShopPurchasingOption>>($"/purchasing/{kind}?pageSize=100" + Parameter("search", search), ct))
            .Data.ToArray();

    private static Picker OptionPicker(string title, ShopPurchasingOption[] rows, ShopPurchasingOption selected)
    {
        var picker = new Picker { Title = title, ItemDisplayBinding = new Binding(nameof(ShopPurchasingOption.Name)) };
        SetOptions(picker, rows, selected);
        return picker;
    }

    private static void SetOptions(Picker picker, ShopPurchasingOption[] rows, ShopPurchasingOption selected)
    {
        if (selected is not null && !rows.Any(row => row.Id == selected.Id))
            rows = [selected, .. rows];
        picker.ItemsSource = rows;
        picker.SelectedItem = selected is null ? (rows.Length == 1 ? rows[0] : null) :
            rows.FirstOrDefault(row => row.Id == selected.Id);
    }

    private Picker WarehousePicker(string title, long? id)
    {
        var rows = _warehouses.Where(row => row.IsActive).ToArray();
        return new Picker
        {
            Title = title, ItemDisplayBinding = new Binding(nameof(ShopWarehouseDto.Name)), ItemsSource = rows,
            SelectedItem = rows.FirstOrDefault(row => row.Id == id) ?? (rows.Length == 1 ? rows[0] : null)
        };
    }

    private static long SelectedOption(Picker picker, string name) => picker.SelectedItem is ShopPurchasingOption option
        ? option.Id : throw new FormatException($"请选择{name}。");
    private static long SelectedWarehouse(Picker picker) => picker.SelectedItem is ShopWarehouseDto warehouse
        ? warehouse.Id : throw new FormatException("请选择仓库。");

    private void AddField(string label, View field)
    {
        _editor.Children.Add(new Label { Text = label });
        _editor.Children.Add(field);
    }

    private Entry Field(string label, string value)
    {
        var entry = new Entry { Placeholder = label, Text = value };
        AddField(label, entry);
        return entry;
    }

    private static Entry AddNumericField(Layout parent, string id, string title, decimal? value)
    {
        var label = new Label { Text = title, AutomationId = id + "Label" };
        var entry = new Entry
        {
            AutomationId = id, Placeholder = title, Keyboard = Keyboard.Numeric,
            Text = value?.ToString("0.####", CultureInfo.CurrentCulture)
        };
        SemanticProperties.SetDescription(entry, title);
        parent.Children.Add(label);
        parent.Children.Add(entry);
        return entry;
    }
    private static bool TryDecimal(string value, out decimal number) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out number) ||
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
    private static decimal Number(Entry field) => TryDecimal(field.Text, out var number) ? number :
        throw new FormatException($"请输入有效的{field.Placeholder}。");
    private static DateOnly? OptionalDate(string text) => string.IsNullOrWhiteSpace(text) ? null :
        DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date :
            throw new FormatException("日期格式应为 yyyy-MM-dd。");

    private sealed record PurchaseFields(Picker Product, Entry Quantity, Entry Price, Entry Tax, Entry Discount, Entry Expected);
    private sealed record ReceiptFields(long Id, Entry Quantity, Entry Batch, Entry Production, Entry Expiry,
        Entry ShelfLife, bool Perishable);
}
