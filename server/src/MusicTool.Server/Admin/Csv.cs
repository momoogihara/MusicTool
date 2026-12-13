using System.Globalization;
using System.Text;

namespace MusicTool.Server.Admin;

/// <summary>
/// CSV for Excel / Power Query. Every text cell is quoted; a text that starts with = + - @ (or tab / CR) gets a ' in front,
/// so a place name like "=HYPERLINK(...)" typed on a device can never run as a formula when someone opens the file (CSV injection).
/// </summary>
public static class Csv
{
    public static string Cell(object? v) => v switch
    {
        null => "",
        string s => Quote(s.Length > 0 && "=+-@\t\r".Contains(s[0]) ? "'" + s : s),
        bool b => b ? "1" : "0",
        DateTime d => Quote(d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
        DateOnly d => Quote(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Quote(v.ToString() ?? "")
    };

    private static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    /// <summary>UTF-8 with BOM (Excel shows Indian names / ₹ / emoji correctly), CRLF lines.</summary>
    public static byte[] File(IEnumerable<string> header, IEnumerable<IEnumerable<object?>> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", header)).Append("\r\n");
        foreach (var r in rows) sb.Append(string.Join(",", r.Select(Cell))).Append("\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    /// <summary>Reads CSV text (quotes, "" inside quotes, CRLF or LF). Small and strict on purpose: only for the Places import.</summary>
    public static List<string[]> Parse(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false, any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else cell.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"': quoted = true; any = true; break;
                case ',': row.Add(cell.ToString()); cell.Clear(); any = true; break;
                case '\r': break;
                case '\n': row.Add(cell.ToString()); cell.Clear(); if (any || row.Count > 1 || row[0].Length > 0) rows.Add([.. row]); row.Clear(); any = false; break;
                default: cell.Append(ch); any = true; break;
            }
        }
        if (any || cell.Length > 0) { row.Add(cell.ToString()); rows.Add([.. row]); }
        if (rows.Count > 0 && rows[0].Length > 0) rows[0][0] = rows[0][0].TrimStart('\uFEFF');
        return rows;
    }
}
