namespace eShop.ClientApp.Services.Pos;

public static class PosPickupCode
{
    public static bool IsPickup(string? code)=>code?.Trim().StartsWith("PICKUP:",StringComparison.OrdinalIgnoreCase)==true;
    public static string Normalize(string code)
    {
        var normalized=PosBarcode.Normalize(code);var parts=normalized.Split(':');
        if(parts.Length!=3||!parts[0].Equals("PICKUP",StringComparison.OrdinalIgnoreCase)||
            !int.TryParse(parts[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var shop)||shop<=0||
            parts[2].Length!=32||parts[2].Any(ch=>!char.IsAsciiHexDigit(ch)))
            throw new FormatException("提货码格式无效，请扫描客户订单中的提货码。");
        return $"PICKUP:{shop}:{parts[2].ToLowerInvariant()}";
    }
}

/// <summary>One active pickup preview; scanner repeats never confirm delivery.</summary>
public sealed class PosPickupScanSession
{
    public int Version{get;private set;}
    public string? Code{get;private set;}
    public bool Confirming{get;private set;}
    public bool TryOpen(string code)
    {
        if(Code is not null)return false;
        Code=PosPickupCode.Normalize(code);Version++;return true;
    }
    public bool TryConfirm(int version)
    {
        if(version!=Version||Code is null||Confirming)return false;
        Confirming=true;return true;
    }
    public void Clear(){Version++;Code=null;Confirming=false;}
}
