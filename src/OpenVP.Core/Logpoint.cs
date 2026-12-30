using System.Globalization;
using System.Text;

namespace OpenVP.Core;

/// <summary>What makes a logpoint write its line.</summary>
public static class LogpointKinds
{
    /// <summary>A signal changes (a serial: every time it is sent).</summary>
    public const string Signal = "signal";
    /// <summary>An expression (see <see cref="SignalExpression"/>) becomes true.</summary>
    public const string Expression = "expression";
    /// <summary>A logic symbol changes one of its outputs.</summary>
    public const string Symbol = "symbol";
    /// <summary>A SIMPL+ event handler or Function Main starts.</summary>
    public const string Function = "function";
    public static readonly IReadOnlyList<string> All = [Signal, Expression, Symbol, Function];
}

/// <summary>A log line attached to a running program: when to write it, and its text with <c>{Signal_Name}</c> in it.</summary>
public sealed record LogpointDef
{
    public const int MaxText = 500, MaxTarget = 300, MaxName = 100, MaxPerMinuteLimit = 600, MaxMinutes = 7 * 24 * 60;

    public string Id { get; init; } = "";
    /// <summary>One of <see cref="LogpointKinds"/>.</summary>
    public string On { get; init; } = LogpointKinds.Signal;
    /// <summary>The signal, expression, symbol id, or SIMPL+ function (<c>NAME</c> in any module, or <c>module path NAME</c>).</summary>
    public string Target { get; init; } = "";
    /// <summary>The line; empty for a standard one.</summary>
    public string Text { get; init; } = "";
    public string? Name { get; init; }
    /// <summary>Info, Notice or Warning.</summary>
    public string Level { get; init; } = "Info";
    /// <summary>At most this many lines a minute; the rest is only counted.</summary>
    public int MaxPerMinute { get; init; } = 60;
    /// <summary>How long it stays on each time it is switched on.</summary>
    public int Minutes { get; init; } = 60;
    public bool Enabled { get; init; } = true;
    /// <summary>When it switches itself off. Set by OpenVP from <see cref="Minutes"/>.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>What the log line starts with after "Logpoint": the name, else the target.</summary>
    public string Title => string.IsNullOrEmpty(Name) ? Target : Name;

    /// <summary>Checked and tidied. Throws ArgumentException that says what is wrong.</summary>
    public LogpointDef Validated()
    {
        var d = this with
        {
            On = (On ?? "").Trim().ToLowerInvariant(), Target = (Target ?? "").Trim(), Text = (Text ?? "").Trim(),
            Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(), Level = (Level ?? "").Trim()
        };
        if (!LogpointKinds.All.Contains(d.On)) throw new ArgumentException("A logpoint is on a signal, an expression, a symbol or a function.");
        if (d.Target.Length == 0) throw new ArgumentException(d.On switch
        {
            LogpointKinds.Signal => "Give the signal to watch.",
            LogpointKinds.Expression => "Give the expression to watch, like Room_On=1 && Proj_Power=0.",
            LogpointKinds.Symbol => "Give the id of the logic symbol.",
            _ => "Give the name of the SIMPL+ function."
        });
        if (d.On == LogpointKinds.Expression)
        {
            if (!SignalExpression.TryParse(d.Target, out _, out var err)) throw new ArgumentException(err);
        }
        else if (d.Target.Length > MaxTarget) throw new ArgumentException($"The name to watch can be at most {MaxTarget} characters.");
        if (d.Text.Length > MaxText) throw new ArgumentException($"The text can be at most {MaxText} characters.");
        if (d.Name is { Length: > MaxName }) throw new ArgumentException($"The name can be at most {MaxName} characters.");
        if ((d.Target + d.Text + d.Name).Any(char.IsControl)) throw new ArgumentException("A logpoint can't have line breaks or control characters in it.");
        d = d with
        {
            Level = new[] { "Info", "Notice", "Warning" }.FirstOrDefault(l => l.Equals(d.Level, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException("The level is Info, Notice or Warning.")
        };
        if (d.MaxPerMinute is < 1 or > MaxPerMinuteLimit) throw new ArgumentException($"The limit is 1 to {MaxPerMinuteLimit} lines a minute.");
        if (d.Minutes is < 1 or > MaxMinutes) throw new ArgumentException($"A logpoint stays on for 1 to {MaxMinutes} minutes (a week).");
        LogpointText.Parse(d);
        return d;
    }
}

/// <summary>What one logpoint has done. Counts start again when OpenVP restarts or the logpoint gets another target.</summary>
/// <param name="Problem">Why it can't work with the program in the slot now, or null.</param>
/// <param name="Hits">Times it fired.</param>
/// <param name="Written">Lines it wrote; the others were over a limit.</param>
public sealed record LogpointStatus(LogpointDef Point, string? Problem, long Hits, long Written, long Skipped, DateTimeOffset? LastHit, string? LastLine);

/// <summary>What made a logpoint fire, for <c>{$signal}</c>, <c>{$value}</c>, <c>{$module}</c> and <c>{$function}</c>.</summary>
internal readonly record struct LogpointCause(string? Signal, object? Value, string? Module = null, string? Function = null);

/// <summary>
/// A logpoint's text, taken apart once. <c>{Name}</c> is a signal's value, <c>{{</c> and <c>}}</c> are braces. It is only ever filled in, never run,
/// and a value can't fake a second log line: control characters in it are written as <c>\x0D</c>.
/// </summary>
internal sealed class LogpointText
{
    private const int MaxValue = 200, MaxLine = 2000;
    private static readonly string[] Special = ["$signal", "$value", "$module", "$function"];
    private readonly List<(bool Value, string Text)> _parts = new();

    /// <summary>The signals it shows.</summary>
    public IEnumerable<string> Signals => _parts.Where(p => p.Value && !Special.Contains(p.Text)).Select(p => p.Text);

    public static LogpointText Parse(LogpointDef d)
    {
        var t = new LogpointText();
        if (d.Text.Length > 0) { t.Read(d.Text); return t; }
        switch (d.On)
        {
            case LogpointKinds.Expression:
                t._parts.Add((false, d.Target + " ["));
                var first = true;
                foreach (var s in SignalExpression.Parse(d.Target).Signals)
                {
                    t._parts.Add((false, (first ? "" : ", ") + s + "="));
                    t._parts.Add((true, s));
                    first = false;
                }
                t._parts.Add((false, "]"));
                break;
            case LogpointKinds.Function: t.Read("{$module} {$function} ran"); break;
            default: t.Read("{$signal} = {$value}"); break;
        }
        return t;
    }

    private void Read(string s)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '{' or '}' && i + 1 < s.Length && s[i + 1] == c) { sb.Append(c); i++; continue; }
            if (c != '{') { sb.Append(c); continue; }
            var end = s.IndexOf('}', i);
            if (end < 0) throw new ArgumentException("The text has a { without a }. Write {{ for a plain brace.");
            var name = s[(i + 1)..end].Trim();
            if (name.Length == 0) throw new ArgumentException("The text has { } with no signal name in it.");
            if (sb.Length > 0) { _parts.Add((false, sb.ToString())); sb.Clear(); }
            var special = Special.FirstOrDefault(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
            _parts.Add((true, special ?? name));
            i = end;
        }
        if (sb.Length > 0) _parts.Add((false, sb.ToString()));
    }

    public string Fill(in LogpointCause cause, Func<string, object?> value)
    {
        var sb = new StringBuilder();
        foreach (var (isValue, text) in _parts)
        {
            if (!isValue) sb.Append(text);
            else sb.Append(Show(text switch
            {
                "$signal" => cause.Signal, "$value" => cause.Value, "$module" => cause.Module, "$function" => cause.Function, _ => value(text)
            }));
            if (sb.Length > MaxLine) { sb.Length = MaxLine; sb.Append('…'); break; }
        }
        return sb.ToString();
    }

    /// <summary>1 and 0, a number, or text with its control characters spelled out. A value nobody knows is a question mark.</summary>
    private static string Show(object? v)
    {
        if (v is null) return "?";
        if (v is bool b) return b ? "1" : "0";
        if (v is not string s) return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "?";
        var sb = new StringBuilder();
        foreach (var c in s.Length > MaxValue ? s.AsSpan(0, MaxValue) : s)
            if (char.IsControl(c)) sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else if (c is '\u2028' or '\u2029') sb.Append(' ');
            else sb.Append(c);
        if (s.Length > MaxValue) sb.Append('…');
        return sb.ToString();
    }
}

/// <summary>A runtime that can say which SIMPL+ functions a logpoint can catch: the event handlers of its compiled modules, and Function Main.</summary>
public interface ISplusFunctionSource
{
    IReadOnlyList<SplusFunction> GetSplusFunctions();
}

/// <param name="Module">The module instance's place in the program.</param>
/// <param name="File">The module's compiled file.</param>
public sealed record SplusFunction(string Module, string File, string Name);

/// <summary>Something a logpoint can be put on, as a search shows it.</summary>
/// <param name="Target">What to put in <see cref="LogpointDef.Target"/>.</param>
/// <param name="Label">What it is, for a person.</param>
public sealed record LogpointTarget(string Target, string Label);
