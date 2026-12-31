using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenVP.Hub;
using OpenVP.Server.Mcp;

namespace OpenVP.Server;

/// <summary><c>openvp hub</c>: runs the OpenVP Hub (docs/hub.md) instead of a processor. The hub itself is in OpenVP.Hub; this adds its MCP endpoint, which needs the MCP SDK and OpenVP's own tool list.</summary>
public static class HubCommand
{
    public static int Run(string[] args) { Create(args).Run(); return 0; }

    /// <summary>OpenVP's MCP tools as clients see them, read from this program's code. No processor is made.</summary>
    public static IReadOnlyList<JsonObject> SiteTools()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddMcpServer().WithTools<OpenVpTools>();
        using var sp = services.BuildServiceProvider();
        McpData.Mark(sp.GetServices<McpServerTool>());
        return sp.GetServices<McpServerTool>().Select(t => JsonSerializer.SerializeToNode(t.ProtocolTool, McpJsonUtilities.DefaultOptions)!.AsObject()).OrderBy(t => (string)t["name"]!, StringComparer.Ordinal).ToList();
    }

    public static WebApplication Create(string[] args)
    {
        HubRouter? router = null;
        static (OpenVP.Core.Hub.HubPerson Person, string Ip) Caller() => HubCaller.Current ?? throw new McpException("The hub couldn't tell who is calling.");
        var app = HubServer.Create(args, SiteTools(), services => services.AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "openvp-hub", Version = typeof(HubCommand).Assembly.GetName().Version?.ToString(3) ?? "0.1.0" };
                o.ServerInstructions = HubRouter.Instructions + McpInstructions.Tools;
            })
            .WithHttpTransport(o => o.Stateless = true)   // each call runs inside its own HTTP request, so HubCaller.Current is its caller
            .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult { Tools = router!.Tools(Caller().Person).Select(t => t.Deserialize<Tool>(McpJsonUtilities.DefaultOptions)!).ToList() }))
            .WithCallToolHandler(async (r, ct) =>
            {
                var (person, ip) = Caller();
                var a = new JsonObject();
                foreach (var (k, v) in r.Params?.Arguments ?? new Dictionary<string, JsonElement>()) a[k] = JsonSerializer.SerializeToNode(v);
                var result = await router!.CallAsync(person, ip, r.Params?.Name ?? "", a, ct);
                return result.Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions)!;
            }), app => app.MapMcp("/mcp"));
        router = app.Services.GetRequiredService<HubServices>().Router;
        return app;
    }
}
