namespace eShop.ClientApp.Services.Pos;

public static class PosMemberCode
{
    public static string Normalize(string? raw)
    {
        var code=PosBarcode.Normalize(raw).ToUpperInvariant();
        if(code.Length>40||code.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch!='-'))
            throw new FormatException("会员码仅支持 40 位以内的英文字母、数字和短横线，请出示本店会员码。");
        return code;
    }

    public static bool IsLinked(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return false;
        var code=raw.Trim();
        return code.Length==32&&code.StartsWith("M-",StringComparison.OrdinalIgnoreCase)&&
            code.AsSpan(2).IndexOfAnyExcept("0123456789abcdefABCDEF")<0;
    }
    public static bool IsPlatform(string? raw)=>raw is {Length:34}&&raw.StartsWith("P-",StringComparison.OrdinalIgnoreCase)&&raw.AsSpan(2).IndexOfAnyExcept("0123456789abcdefABCDEF")<0;

    public static string Mask(string code)=>code.Length<=4?"****":"***"+code[^4..];
}

public readonly record struct PosScanFrame(string Code,bool MemberOnly=false)
{
    public bool IsMember=>MemberOnly||PosMemberCode.IsLinked(Code)||PosMemberCode.IsPlatform(Code);
    public bool IsMemberFor(string? currentMemberCode)=>IsMember||
        !string.IsNullOrEmpty(currentMemberCode)&&string.Equals(Code.Trim(),currentMemberCode,StringComparison.OrdinalIgnoreCase);
}
