using System.Globalization;
using System.Text;

namespace eShop.Shop.API;

internal static class CsvReportWriter
{
    internal static async Task WriteAsync(Stream destination, ReportDocument document, CancellationToken ct)
    {
        await using var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true)
        {
            NewLine = "\r\n"
        };
        await writer.WriteLineAsync(string.Join(',', document.Columns.Select(Escape)).AsMemory(), ct);
        foreach (var row in document.TableRows())
            await writer.WriteLineAsync(string.Join(',', row.Select(Format)).AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    private static string Format(object? value) => value switch
    {
        decimal amount => amount.ToString("0.0000", CultureInfo.InvariantCulture),
        string text => Escape(text),
        null => "",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
    };

    private static string Escape(string text)
    {
        var start = text.AsSpan().TrimStart();
        if ((!start.IsEmpty && start[0] is '=' or '+' or '-' or '@') ||
            (text.Length > 0 && text[0] is '\t' or '\r' or '\n'))
            text = "'" + text;
        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}
