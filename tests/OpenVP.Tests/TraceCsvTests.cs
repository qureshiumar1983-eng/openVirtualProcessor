using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>What a device sent can't become a formula when a trace is opened in a spreadsheet, and reading the file gives the same values back.</summary>
public static class TraceCsvTests
{
    [Test]
    public static void Formulas_are_kept_out_and_every_value_comes_back()
    {
        string[] texts = ["=HYPERLINK(\"http://x\",\"a\")", "+1+1", "-1+cmd|' /C calc'!A0", "@SUM(A1)", "\t=1", "\r=1", "'=1", "''@x", "'plain", "'", "", "-5", "-5.5", "-", "--", "'-5", "+5", " =1", "a=b", "=", "-1\n"];
        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var rows = texts.Select(t => new TraceRow(at, "Rx$", "Serial", t, "=src", "@sym", "+cause")).Append(new TraceRow(at, "=Level", "Analog", -40L, "logic")).Append(new TraceRow(at, "-On", "Digital", true, "")).ToList();
        var csv = TraceIo.ToCsv(rows);
        Assert.True(csv.Contains(",Analog,-40,") && csv.Contains(",Serial,-5,") && csv.Contains(",Serial,-5.5,"), "plain negative numbers stay numbers");
        foreach (var c in new[] { ",\"=", ",=", ",+", ",@", ",\t", ",\"\r", ",-1+", ",\"-1", "\n=", ",-,", ",--" }) Assert.True(!csv.Contains(c), "a cell that a spreadsheet takes for a formula: " + c);
        var back = TraceIo.FromCsv(csv).Rows;
        Assert.Equal(rows.Count, back.Count, "rows");
        for (var i = 0; i < rows.Count; i++) Assert.Equal(rows[i], back[i], "row " + i);
    }
}
