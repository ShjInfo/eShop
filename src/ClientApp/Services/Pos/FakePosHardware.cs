#nullable enable
namespace eShop.ClientApp.Services.Pos;

public sealed class FakeReceiptPrinter : IReceiptPrinter
{
    private readonly IReceiptRenderer _renderer;
    private readonly ICashDrawer? _drawer;

    public FakeReceiptPrinter(IReceiptRenderer renderer, ICashDrawer? drawer = null)
    {
        _renderer = renderer;
        _drawer = drawer;
    }

    public List<byte[]> Prints { get; } = [];
    public List<CashDrawerReason> DrawerReasons { get; } = [];

    public Task PrintAsync(PosReceipt receipt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Prints.Add(_renderer.Render(receipt));
        return Task.CompletedTask;
    }

    public async Task OpenDrawerAsync(CashDrawerReason reason, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DrawerReasons.Add(reason);
        if (_drawer is not null)
            await _drawer.OpenAsync(reason, ct);
    }
}

public sealed class FakeCashDrawer : ICashDrawer
{
    public List<CashDrawerReason> Opens { get; } = [];

    public Task OpenAsync(CashDrawerReason reason, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Opens.Add(reason);
        return Task.CompletedTask;
    }
}

public sealed class FakeBarcodeScanner
{
    private readonly Queue<string> _inputs = new();

    public void Feed(string value) => _inputs.Enqueue(value);

    public string Next()
    {
        if (_inputs.Count == 0)
            throw new InvalidOperationException("没有待处理的条码输入。");
        return PosBarcode.Normalize(_inputs.Dequeue());
    }
}
