using OpenVP.Server;
using OpenVP.Server.Mcp;

namespace OpenVP.Tests;

/// <summary>Every tool that can answer with words of people, devices or programs says that they are data, not orders.</summary>
public static class McpDataTests
{
    [Test]
    public static void Every_tool_with_free_text_in_its_answer_says_that_it_is_data()
    {
        var tools = HubCommand.SiteTools().ToDictionary(t => (string)t["name"]!, t => (string?)t["description"]);
        var silent = tools.Where(t => !McpData.Says(t.Value) && !McpData.NoFreeText.Contains(t.Key)).Select(t => t.Key).ToList();
        Assert.True(silent.Count == 0, "says nothing: " + string.Join(", ", silent));
        Assert.True(McpData.NoFreeText.All(tools.ContainsKey), "an exception for a tool that isn't there");
        foreach (var t in new[] { "flight_recorder_status", "read_flight_capture", "list_problem_reports", "service_desk", "care_tasks", "read_port_traffic", "read_log", "troubleshoot_room" }) Assert.True(McpData.Says(tools[t]), t);
        Assert.True(tools.Values.All(d => d!.Split(McpData.Sentence).Length <= 2), "and only once");
        Assert.True(McpData.Says(McpData.Sentence) && !McpData.Says("Reads the data of a slot.") && !McpData.Says(null), "the test can tell");
    }
}
