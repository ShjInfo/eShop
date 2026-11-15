using System.Globalization;

namespace eShop.ClientApp.Services.Shops;

public static class MessageTextEditing
{
    // Cursor offsets are UTF-16. Keep complete graphemes, including emoji modifiers and ZWJ sequences.
    public static (string Text,int Cursor) Insert(string text,string symbol,int cursor,int selectionLength,int maxLength=4000)
    {
        text??="";symbol??="";
        cursor=Math.Clamp(cursor,0,text.Length);
        var boundaries=StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
        var start=boundaries.Last(x=>x<=cursor);
        var end=selectionLength<=0?start:boundaries.First(x=>x>=Math.Min(text.Length,(long)cursor+selectionLength));
        var updated=text[..start]+symbol+text[end..];
        if(updated.Length>maxLength)throw new InvalidOperationException($"内容最多 {maxLength} 字，表情须完整保留。");
        return(updated,start+symbol.Length);
    }
}
