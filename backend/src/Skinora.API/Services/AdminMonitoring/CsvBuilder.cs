using System.Globalization;
using System.Text;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary>
/// RFC 4180 text that a spreadsheet opens safely (T172s): a cell starting with
/// a formula character gets a leading apostrophe, because names, error texts and
/// browser strings come from outside and would otherwise run on the admin's
/// computer.
/// </summary>
public sealed class CsvBuilder
{
    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\t', '\r'];
    private static readonly char[] QuoteTriggers = [',', '"', '\r', '\n'];

    private readonly StringBuilder _text = new();

    public CsvBuilder Row(params string?[] cells)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            if (i > 0) _text.Append(',');
            _text.Append(Cell(cells[i]));
        }
        _text.Append("\r\n");
        return this;
    }

    /// <summary>UTF-8 with a byte order mark, without which Excel misreads Turkish letters.</summary>
    public byte[] ToBytes() => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(_text.ToString())];

    public static string Time(DateTime value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var safe = FormulaStarts.Contains(value[0]) ? $"'{value}" : value;
        return safe.IndexOfAny(QuoteTriggers) < 0
            ? safe
            : $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
