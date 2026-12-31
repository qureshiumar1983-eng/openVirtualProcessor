using System.Globalization;
using System.Net;
using System.Text;

namespace OpenVP.Core.Reports;

/// <summary>What a colour stands for. The word next to it always says the same, for people who print in black and white.</summary>
public enum ReportTone { Plain, Good, Unsure, Bad }

/// <summary>A cell of a report's table: text, an optional smaller second line, a tone (shown as a badge), or a monospace value.</summary>
public sealed record ReportCell(string? Text, string? Detail = null, ReportTone? Badge = null, bool Mono = false)
{
    public static implicit operator ReportCell(string? text) => new(text);
}

/// <summary>
/// Writes a report as one HTML file that needs nothing else: no scripts, no links, pictures inside. It reads on a phone, prints on paper and can be kept for
/// years. Add blocks from top to bottom, then <see cref="Build"/>. It knows nothing about tests or rooms, so any feature can use it.
/// <para>Every text is escaped here, so callers pass plain text and never markup. The file stays under <c>maxBytes</c>: a block or table row that doesn't fit is
/// left out and the report says so, but the sign-off block always fits.</para>
/// </summary>
public sealed class HtmlReport
{
    public const int DefaultMaxBytes = 16 * 1024 * 1024;
    /// <summary>The longest single text; the rest is cut off with a mark.</summary>
    public const int MaxText = 4000;
    private const int Reserve = 16 * 1024; // for the head, the notes about what is missing and the end

    private readonly StringBuilder _body = new();
    private readonly string _title;
    private readonly int _max;
    private readonly int _signOffRoom;
    private long _bytes;
    private int _leftOut;

    /// <param name="title">The heading and the browser's title.</param>
    /// <param name="subtitle">A line under it, such as the room and the date.</param>
    public HtmlReport(string title, string? subtitle = null, int maxBytes = DefaultMaxBytes)
    {
        _title = title;
        _max = Math.Max(maxBytes, 64 * 1024) - Reserve;
        _signOffRoom = 8 * 1024;
        Add($"<header><h1>{E(title)}</h1>{(string.IsNullOrWhiteSpace(subtitle) ? "" : $"<p class=\"sub\">{E(subtitle)}</p>")}</header>\n");
    }

    /// <summary>How many blocks and rows didn't fit.</summary>
    public int LeftOut => _leftOut;

    /// <summary>The answer in a word and a sentence, large, at the top.</summary>
    public HtmlReport Verdict(ReportTone tone, string word, string? reason = null)
    {
        Add($"<section class=\"verdict {Class(tone)}\"><strong>{E(word)}</strong>{(string.IsNullOrWhiteSpace(reason) ? "" : $"<p>{E(reason)}</p>")}</section>\n");
        return this;
    }

    /// <summary>Names and values, such as the program and who ran it. Those without a value are left out.</summary>
    public HtmlReport Facts(params (string Name, string? Value)[] facts)
    {
        var rows = string.Concat(facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => $"<div><dt>{E(f.Name)}</dt><dd>{E(f.Value)}</dd></div>"));
        if (rows.Length > 0) Add($"<dl class=\"facts\">{rows}</dl>\n");
        return this;
    }

    /// <summary>A heading: level 2 for a part of the report, 3 for something in it.</summary>
    public HtmlReport Heading(string text, int level = 2, string? badge = null, ReportTone tone = ReportTone.Plain)
    {
        var h = level <= 2 ? "h2" : "h3";
        Add($"<{h}>{E(text)}{(badge == null ? "" : " " + Badge(badge, tone))}</{h}>\n");
        return this;
    }

    public HtmlReport Text(string? text) { if (!string.IsNullOrWhiteSpace(text)) Add($"<p>{E(text)}</p>\n"); return this; }

    /// <summary>A sentence that stands out: something to know before trusting the rest.</summary>
    public HtmlReport Note(string? text, ReportTone tone = ReportTone.Unsure) { if (!string.IsNullOrWhiteSpace(text)) Add($"<p class=\"note {Class(tone)}\">{E(text)}</p>\n"); return this; }

    /// <summary>A table. Rows that don't fit are left out, and a last row says how many.</summary>
    public HtmlReport Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<ReportCell>> rows)
    {
        if (!Add($"<div class=\"tbl\"><table{(headers.Count > 4 ? " class=\"wide\"" : "")}><thead><tr>{string.Concat(headers.Select(h => $"<th>{E(h)}</th>"))}</tr></thead><tbody>\n")) return this;
        var missing = 0;
        foreach (var row in rows)
            if (missing > 0 || !Add($"<tr>{string.Concat(row.Select(Cell))}</tr>\n")) missing++;
        Always($"{(missing == 0 ? "" : $"<tr><td colspan=\"{headers.Count}\">{missing} more rows didn't fit in this file.</td></tr>")}</tbody></table></div>\n");
        return this;
    }

    /// <summary>Lines as they were written, such as a log.</summary>
    public HtmlReport Lines(string caption, IEnumerable<string> lines)
    {
        var text = string.Join("\n", lines.Select(E));
        if (text.Length > 0) Add($"<figure class=\"log\"><figcaption>{E(caption)}</figcaption><pre>{text}</pre></figure>\n");
        return this;
    }

    /// <summary>A PNG, JPEG or WebP picture with what it shows. Anything else is left out, with a sentence instead.</summary>
    public HtmlReport Picture(byte[] image, string caption)
    {
        var type = image.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "png" : image.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "jpeg" : image.Length > 12 && image.AsSpan(8).StartsWith("WEBP"u8) ? "webp" : null;
        if (type == null) return Note($"The picture “{caption}” couldn't be read.");
        if (_bytes + image.Length * 4L / 3 > _max - _signOffRoom) { _leftOut++; return Note($"The picture “{caption}” didn't fit in this file."); }
        Add($"<figure class=\"pic\"><img alt=\"{E(caption)}\" src=\"data:image/{type};base64,{Convert.ToBase64String(image)}\"><figcaption>{E(caption)}</figcaption></figure>\n");
        return this;
    }

    /// <summary>What follows starts on a new sheet of paper.</summary>
    public HtmlReport PageBreak() { Add("<div class=\"break\"></div>\n"); return this; }

    /// <summary>
    /// Room for a person to sign: name, date and notes, to fill in on the screen before printing or by hand on paper. The browser doesn't save what is typed; print
    /// it to PDF to keep it.
    /// </summary>
    /// <param name="statement">What the person signs for.</param>
    /// <param name="roles">One block per person, such as "Tested by" and "Accepted by". None: one block.</param>
    public HtmlReport SignOff(string statement, params string[] roles)
    {
        var sb = new StringBuilder($"<section class=\"sign\"><h2>Sign-off</h2><p>{E(statement)}</p>");
        foreach (var r in roles.Length == 0 ? ["Signed by"] : roles.Take(6))
            sb.Append($"<fieldset><legend>{E(r)}</legend><label>Name<input type=\"text\" autocomplete=\"off\"></label><label>Date<input type=\"text\" autocomplete=\"off\"></label>"
                + "<label>Signature<input type=\"text\" class=\"hand\" autocomplete=\"off\"></label></fieldset>");
        Always(sb.Append("<label>Notes<textarea rows=\"5\"></textarea></label></section>\n").ToString());
        return this;
    }

    public string Build()
    {
        var missing = _leftOut == 0 ? "" : $"<p class=\"note unsure\">This report is not complete: {_leftOut} {(_leftOut == 1 ? "part" : "parts")} didn't fit in the file.</p>\n";
        return "<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n"
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"" + Csp + "\">\n"
            + $"<title>{E(_title)}</title>\n<style>{Css}</style></head>\n<body><main>\n{missing}{_body}</main></body></html>\n";
    }

    /// <summary>What the file may do in a browser: show itself. A server that hands it out sends this too.</summary>
    public const string Csp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";

    /// <summary>A length of time for a person: "85 ms", "2.4 s", "3 min 10 s".</summary>
    public static string Duration(long ms) => ms < 1000 ? $"{ms} ms" : ms < 60_000 ? (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s" : $"{ms / 60_000} min {ms % 60_000 / 1000} s";

    /// <summary>A moment in the reader's time zone, with the zone.</summary>
    public static string When(DateTimeOffset t, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(t, zone).ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ inside

    private bool Add(string html)
    {
        var n = Encoding.UTF8.GetByteCount(html);
        if (_bytes + n > _max - _signOffRoom) { _leftOut++; return false; }
        _bytes += n;
        _body.Append(html);
        return true;
    }

    private void Always(string html) { _bytes += Encoding.UTF8.GetByteCount(html); _body.Append(html); }

    private static string Cell(ReportCell c) =>
        $"<td{(c.Mono ? " class=\"mono\"" : "")}>{(c.Badge is { } t ? Badge(c.Text ?? "", t) : E(c.Text))}{(string.IsNullOrEmpty(c.Detail) ? "" : $"<small>{E(c.Detail)}</small>")}</td>";

    private static string Badge(string text, ReportTone tone) => $"<span class=\"badge {Class(tone)}\">{E(text)}</span>";

    private static string Class(ReportTone t) => t switch { ReportTone.Good => "good", ReportTone.Bad => "bad", ReportTone.Unsure => "unsure", _ => "plain" };

    /// <summary>Escaped for HTML. Characters that can't be seen, or that turn the text around, are written out so that they can't hide anything.</summary>
    private static string E(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Length > MaxText) text = text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)] + "… (cut)";
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) sb.Append(c).Append(text[++i]);
            else if (c is '\n' or '\t') sb.Append(c);
            else if (c == '\r') sb.Append(i + 1 < text.Length && text[i + 1] == '\n' ? "" : "\\r");
            else if (char.IsControl(c)) sb.Append($"\\x{(int)c:X2}");
            else if (char.IsSurrogate(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) sb.Append('\uFFFD');
            else sb.Append(c);
        }
        return WebUtility.HtmlEncode(sb.ToString());
    }

    private const string Css = """
        :root{color-scheme:light}*{box-sizing:border-box}
        body{margin:0;background:#eef0f3;color:#1b1f24;font:15px/1.5 system-ui,"Segoe UI",Roboto,Helvetica,Arial,sans-serif}
        main{max-width:960px;margin:24px auto;padding:32px 40px;background:#fff;border:1px solid #d5d9df}
        h1{font-size:26px;line-height:1.25;margin:0}h2{font-size:19px;margin:32px 0 8px;padding-bottom:4px;border-bottom:1px solid #d5d9df}h3{font-size:16px;margin:24px 0 6px}
        h1,h2,h3,p,dd,td,legend,figcaption{overflow-wrap:anywhere}p{margin:6px 0}.sub{color:#565e69}
        .verdict{margin:20px 0;padding:14px 18px;border:1px solid;border-left-width:8px}.verdict strong{font-size:21px}.verdict p{white-space:pre-line}
        .good{color:#14602c;border-color:#2f8f4e;background:#eef8f0}.bad{color:#96150f;border-color:#c9352c;background:#fdf0ef}.unsure{color:#704800;border-color:#c48a12;background:#fdf6e4}.plain{color:#3d444d;border-color:#aab1bb;background:#f3f4f6}
        .badge{display:inline-block;padding:0 8px;border:1px solid;border-radius:10px;font-size:12px;font-weight:600;line-height:1.6;white-space:nowrap}
        .note{padding:8px 12px;border-left:4px solid}
        .facts{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:8px 24px;margin:16px 0}.facts dt{font-size:12px;color:#565e69}.facts dd{margin:0}
        .tbl{overflow-x:auto;margin:8px 0 14px}table{width:100%;border-collapse:collapse;font-size:13.5px}th,td{text-align:left;vertical-align:top;padding:6px 8px;border-bottom:1px solid #e2e5ea}th{font-size:12px;color:#565e69;border-bottom-color:#aab1bb}
        td{min-width:64px}td small{display:block;color:#565e69;white-space:pre-line}.mono,pre{font-family:ui-monospace,Consolas,Menlo,monospace;font-size:12.5px}
        figure{margin:10px 0 16px}figcaption{font-size:12.5px;color:#565e69;margin:0 0 4px}pre{margin:0;padding:10px 12px;background:#f6f7f9;border:1px solid #e2e5ea;white-space:pre-wrap;overflow-wrap:anywhere}
        .pic img{display:block;max-width:100%;height:auto;border:1px solid #d5d9df}.pic figcaption{margin:4px 0 0}
        .sign label{display:block;font-size:12px;color:#565e69}.sign fieldset{display:grid;grid-template-columns:2fr 1fr 2fr;gap:16px;margin:14px 0;padding:10px 14px 16px;border:1px solid #aab1bb}.sign legend{font-weight:600}
        .sign input,.sign textarea{display:block;width:100%;margin-top:4px;padding:6px 4px;border:0;border-bottom:1px solid #565e69;border-radius:0;background:#fff;color:#1b1f24;font:16px system-ui,"Segoe UI",Arial,sans-serif}.sign textarea{border:1px solid #aab1bb;resize:vertical;field-sizing:content;min-height:120px}
        @media (max-width:600px){main{margin:0;padding:18px 14px;border:0}.sign fieldset{grid-template-columns:1fr}.wide{min-width:640px}}
        @media print{@page{margin:15mm}body{background:#fff;font-size:11pt}main{max-width:none;margin:0;padding:0;border:0}.tbl{overflow:visible}tr,.pic,.verdict,.sign,.facts div{break-inside:avoid}h2,h3,figcaption{break-after:avoid}.pic figcaption{break-before:avoid}thead{display:table-header-group}.break{break-before:page}.verdict,.badge,.note,pre{print-color-adjust:exact;-webkit-print-color-adjust:exact}.pic img{max-height:230mm}}
        """;
}
