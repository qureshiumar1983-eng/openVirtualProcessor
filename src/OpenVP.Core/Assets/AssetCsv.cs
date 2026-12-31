using System.Text;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Assets;

/// <summary>Asset records as CSV, and back.</summary>
public static class AssetCsv
{
    public const int MaxChars = 1_000_000;
    private static readonly (string Column, string Field)[] Columns =
    [
        ("name", AssetFields.Name), ("kind", AssetFields.Kind), ("maker", AssetFields.Maker), ("model", AssetFields.Model), ("serial", AssetFields.Serial), ("firmware", AssetFields.Firmware),
        ("address", AssetFields.Address), ("mac", AssetFields.Mac), ("installed", AssetFields.Installed), ("warranty_ends", AssetFields.WarrantyEnds), ("notes", AssetFields.Notes)
    ];
    private static readonly Dictionary<string, string> Also = new()
    {
        ["device"] = AssetFields.Name, ["type"] = AssetFields.Kind, ["manufacturer"] = AssetFields.Maker, ["make"] = AssetFields.Maker, ["serialnumber"] = AssetFields.Serial, ["serialno"] = AssetFields.Serial,
        ["firmwareversion"] = AssetFields.Firmware, ["ip"] = AssetFields.Address, ["ipaddress"] = AssetFields.Address, ["hostname"] = AssetFields.Address, ["macaddress"] = AssetFields.Mac,
        ["installdate"] = AssetFields.Installed, ["installedon"] = AssetFields.Installed, ["warranty"] = AssetFields.WarrantyEnds, ["warrantyend"] = AssetFields.WarrantyEnds, ["warrantyuntil"] = AssetFields.WarrantyEnds, ["note"] = AssetFields.Notes
    };

    public static string Write(IEnumerable<(string Room, AssetRoom Assets)> rooms)
    {
        var sb = new StringBuilder("slot,room,id," + string.Join(',', Columns.Select(c => c.Column)) + "\r\n");
        foreach (var (room, r) in rooms)
            foreach (var a in r.Assets)
                sb.Append(string.Join(',', new[] { r.Slot.ToString(), RoomWearCsv.Field(room), RoomWearCsv.Field(a.Id) }.Concat(Columns.Select(c => RoomWearCsv.Field(a[c.Field]))))).Append("\r\n");
        return sb.ToString();
    }

    /// <param name="Id">The id column, or null.</param>
    internal sealed record Row(int Line, int? Slot, string? Id, Dictionary<string, string> Values);

    /// <summary>The lines of a table with a header. Commas, semicolons or tabs; empty cells are left out. Throws <see cref="ArgumentException"/>.</summary>
    internal static (List<Row> Rows, List<string> Ignored, List<string> Errors) Read(string text)
    {
        if (text.Length > MaxChars) throw new ArgumentException("The file is too big. It can have at most a million characters.");
        text = text.TrimStart('\uFEFF');
        var first = text.Split('\n', 2)[0];
        var split = new[] { ',', ';', '\t' }.MaxBy(c => first.Count(x => x == c));
        var lines = Split(text, split);
        if (lines.Count == 0) throw new ArgumentException("The file is empty.");
        var head = lines[0].Cells.Select(h => new string(h.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray())).ToList();
        var fields = head.Select(h => h is "slot" or "id" or "room" ? h : Columns.FirstOrDefault(c => c.Column.Replace("_", "") == h).Field ?? Also.GetValueOrDefault(h)).ToList();
        if (!fields.Any(f => f != null && AssetFields.All.Contains(f))) throw new ArgumentException($"The first line has to name the columns: {string.Join(", ", Columns.Select(c => c.Column))}.");
        if (fields.Where(f => f != null).GroupBy(f => f).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new ArgumentException($"Two columns are for the {AssetFields.Text(twice.Key!)}. Keep one.");
        var ignored = lines[0].Cells.Where((h, i) => fields[i] == null && h.Trim().Length > 0).Select(h => h.Trim() is { Length: > 60 } l ? l[..60] : h.Trim()).ToList();
        var (rows, errors) = (new List<Row>(), new List<string>());
        foreach (var (line, cells) in lines.Skip(1))
        {
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            if (cells.Count > fields.Count && cells.Skip(fields.Count).Any(c => c.Trim().Length > 0)) { errors.Add($"Line {line} has more cells than the first line. A cell with a comma in it needs quotation marks around it."); continue; }
            var v = new Dictionary<string, string>();
            for (var i = 0; i < Math.Min(cells.Count, fields.Count); i++)
                if (fields[i] is { } f && cells[i].Trim() is { Length: > 0 } c) v[f] = c.Length > 1 && c[0] == '\'' && c[1] is '=' or '+' or '-' or '@' ? c[1..] : c;
            int? slot = null;
            if (v.Remove("slot", out var s)) { if (int.TryParse(s, out var n)) slot = n; else { errors.Add($"Line {line}: the slot isn't a number."); continue; } }
            v.Remove("id", out var id); v.Remove("room");
            rows.Add(new(line, slot, id, v));
        }
        return (rows, ignored, errors);
    }

    private static List<(int Line, List<string> Cells)> Split(string text, char separator)
    {
        var res = new List<(int, List<string>)>();
        var (cells, cell, quoted, line, start) = (new List<string>(), new StringBuilder(), false, 1, 1);
        void End() { cells.Add(cell.ToString()); cell.Clear(); }
        void EndLine() { End(); if (cells.Count > 1 || cells[0].Length > 0) res.Add((start, cells)); cells = new(); }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n') line++;
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) End();
            else if (c == '\n') { EndLine(); start = line; }
            else if (c != '\r') cell.Append(c);
        }
        if (quoted) throw new ArgumentException($"A quotation mark on line {start} is never closed.");
        if (cells.Count > 0 || cell.Length > 0) EndLine();
        return res;
    }
}
