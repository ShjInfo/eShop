#nullable enable
using System.Globalization;
using System.Text;

namespace eShop.ClientApp.Services.Pos;

public sealed class EscPosReceiptRenderer : IReceiptRenderer
{
    private static readonly byte[] Initialise = [0x1B, 0x40];
    private static readonly byte[] Cut = [0x1D, 0x56, 0x00];
    private static readonly byte[] DrawerPulse = [0x1B, 0x70, 0x00, 0x19, 0xFA];
    private readonly PosHardwareOptions _options;
    private readonly Encoding _encoding;

    public EscPosReceiptRenderer(PosHardwareOptions options)
    {
        options.Validate();
        _options = options;
        _encoding = Encoding.GetEncoding(options.EncodingName);
    }

    public byte[] Render(PosReceipt receipt)
    {
        var layout=PosReceiptPrintLayout.Create(receipt,_options);
        return Render(layout);
    }

    public byte[] Render(PosReceiptPrintLayout layout)
    {
        if(layout.PaperWidth!=_options.PaperWidth||layout.EncodingName!=_options.EncodingName)
            throw new ArgumentException("打印预览与设备纸宽或编码不一致。");
        using var output=new MemoryStream();Write(output,Initialise);
        foreach(var element in layout.Elements)
        {
            if(element.Kind==PosReceiptElementKind.Qr)WriteClaimQr(output,element.Text,element.QrModuleSize);
            else WriteTextLine(output,element);
        }
        Write(output,[0x1B,0x64,3]); // Feed below the final line before cutting.
        Write(output,Cut);return output.ToArray();
    }
    private static void WriteClaimQr(Stream output, string code,int moduleSize)
    {
        var payload = Encoding.UTF8.GetBytes(code);
        var size = payload.Length + 3;
        Write(output, [0x1B, 0x61, 1]); // Center the QR symbol.
        Write(output, [0x1D, 0x28, 0x6B, 4, 0, 49, 65, 50, 0]); // QR model 2.
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 67, (byte)moduleSize]); // Module size.
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 69, 49]); // ECC M.
        Write(output, [0x1D, 0x28, 0x6B, (byte)size, (byte)(size >> 8), 49, 80, 48]);
        Write(output, payload);
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 81, 48, 0x0A, 0x1B, 0x61, 0]);
    }

    public static byte[] OpenCashDrawer() => DrawerPulse;

    private void WriteTextLine(Stream output,PosReceiptPrintElement element)
    {
        Write(output,[0x1B,0x61,(byte)element.Alignment]);
        Write(output,[0x1B,0x45,(byte)(element.Bold?1:0)]);
        Write(output,[0x1D,0x21,(byte)((element.DoubleHeight?1:0)|(element.DoubleWidth?16:0))]);
        Write(output,_encoding.GetBytes(element.Text));Write(output,[0x0A]);
        Write(output,[0x1D,0x21,0,0x1B,0x45,0,0x1B,0x61,0]);
    }
    private static void Write(Stream output, ReadOnlySpan<byte> bytes) => output.Write(bytes);

    internal static string[] Wrap(string text, int columns,Encoding? encoding=null)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        var width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text.Replace("\r\n", "\n").Replace('\r', '\n'));
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (element == "\n")
            {
                lines.Add(line.ToString());
                line.Clear();
                width = 0;
                continue;
            }
            var elementWidth = DisplayWidth(element,encoding);
            if (width > 0 && width + elementWidth > columns)
            {
                lines.Add(line.ToString());
                line.Clear();
                width = 0;
            }
            line.Append(element);
            width += elementWidth;
        }
        if (line.Length > 0 || lines.Count == 0)
            lines.Add(line.ToString());
        return lines.ToArray();
    }

    internal static int DisplayWidth(string text,Encoding? encoding=null)
    {
        var width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            width += encoding?.CodePage is 936 or 54936 ? (encoding.GetByteCount(element)>1?2:1) : element.Any(character => character is >= '\u1100' and <= '\uFFEF' or >= '\u2E80' and <= '\u9FFF')
                ? 2
                : 1;
        }
        return width;
    }
}
