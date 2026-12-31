using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The last limit on how much text one tool call returns. The tools have limits of their own (max, maxChars); this one is for the slot with thousands of
/// everything. It cuts and says so. It isn't an error, because the tool may have done something.
/// </summary>
public static class McpOutput
{
    public const int MaxChars = 400_000;

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Limit(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancel) => Cut(await next(context, cancel), MaxChars);

    public static CallToolResult Cut(CallToolResult r, int max)
    {
        var total = r.Content.OfType<TextContentBlock>().Sum(b => (long)b.Text.Length);
        if (total <= max) return r;
        var left = max;
        var kept = new List<ContentBlock> { new TextContentBlock { Text = $"[This answer had {total} characters. OpenVP cut it after {max}, so what follows is not complete. Ask for less: one slot, a smaller max, a search or a shorter time.]\n" } };
        foreach (var b in r.Content)
        {
            if (b is not TextContentBlock t) { kept.Add(b); continue; }
            var n = Math.Min(left, t.Text.Length);
            if (n > 0 && n < t.Text.Length && char.IsHighSurrogate(t.Text[n - 1])) n--;
            if (n > 0) kept.Add(new TextContentBlock { Text = t.Text[..n], Annotations = t.Annotations });
            left = n < t.Text.Length ? 0 : left - n; // nothing after the cut
        }
        r.Content = kept;
        r.StructuredContent = null;
        return r;
    }
}
