namespace eShop.ClientApp.Services.Pos;

internal sealed record PosBluetoothDevice(string Name,string Address)
{
    public string DisplayName=>$"{Name} · {Address[^5..]}";
}
