using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Backdoor.Mcp;

/// <summary>
/// The only tools <c>tools/list</c> shows; every other tool is found and run through them, so what an agent carries in
/// its context stays the same size however many tools Humans grows. Reads and writes run through separate tools so a
/// client's permission prompt still tells them apart. A tool the caller may not use answers exactly as an unknown one.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class McpGateway(IEnumerable<McpServerTool> tools)
{
    internal static readonly IReadOnlySet<string> Names =
        new HashSet<string>(["find_tools", "describe_tool", "read", "write"], StringComparer.Ordinal);

    internal const string Instructions =
        "Humans lists only its gateway tools. Call find_tools to see what you may use, describe_tool for the arguments of one or more tools, then read or write to run one. Results are Markdown.";

    /// <summary>
    /// Leaves only the gateway in the server's own collection, so <c>tools/list</c> shows nothing else and a direct
    /// call to any other name is refused as unknown by the SDK itself.
    /// </summary>
    internal static void Install(McpServerOptions options)
    {
        options.ServerInstructions = Instructions;
        var gateway = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in options.ToolCollection ?? [])
        {
            if (Names.Contains(tool.ProtocolTool.Name))
                gateway.Add(tool);
        }

        options.ToolCollection = gateway;
    }

    [McpServerTool(Name = "find_tools", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Start here: the Humans tools you may use, read or write, and what each does.")]
    public async Task<string> FindAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Words to match. Empty lists all.")] string? query = null,
        CancellationToken ct = default)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = new List<(McpServerTool Tool, int Hits)>();
        foreach (var tool in Inner())
        {
            var text = $"{tool.ProtocolTool.Name.Replace('_', ' ')} {tool.ProtocolTool.Description}";
            var hits = words.Count(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            if ((words.Length == 0 || hits > 0) && await AdmitsAsync(context, tool, ct))
                found.Add((tool, hits));
        }

        if (found.Count == 0)
            return "No tools match.";

        return McpMarkdown.Table(
            ["tool", "kind", "does"],
            found.OrderByDescending(f => f.Hits).ThenBy(f => f.Tool.ProtocolTool.Name, StringComparer.Ordinal)
                .Select(f => (IReadOnlyList<string>)[f.Tool.ProtocolTool.Name, Kind(f.Tool), FirstLine(f.Tool.ProtocolTool.Description)]));
    }

    [McpServerTool(Name = "describe_tool", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What tools from find_tools do, and their arguments.")]
    public async Task<string> DescribeAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Tool name, or several separated by spaces.")] string tool,
        CancellationToken ct = default)
    {
        var described = new List<string>();
        foreach (var name in tool.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            described.Add(Describe(await FindAdmittedAsync(context, name, ct)));
        return string.Join("\n\n", described);
    }

    [McpServerTool(Name = "read", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Runs a read tool.")]
    public Task<CallToolResult> ReadAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Tool name.")] string tool,
        [Description("Its arguments, per describe_tool.")] Dictionary<string, JsonElement>? args = null,
        CancellationToken ct = default) =>
        RunAsync(context, tool, args, read: true, ct);

    [McpServerTool(Name = "write", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Runs a write tool: one that changes data.")]
    public Task<CallToolResult> WriteAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Tool name.")] string tool,
        [Description("Its arguments, per describe_tool.")] Dictionary<string, JsonElement>? args = null,
        CancellationToken ct = default) =>
        RunAsync(context, tool, args, read: false, ct);

    /// <summary>What <c>describe_tool</c> answers for <paramref name="tool"/>.</summary>
    internal static string Describe(McpServerTool tool)
    {
        var protocol = tool.ProtocolTool;
        var text = new StringBuilder($"**{protocol.Name}** ({Kind(tool)}): {protocol.Description}\n\n");
        var schema = protocol.InputSchema;
        if (!schema.TryGetProperty("properties", out var properties) || !properties.EnumerateObject().Any())
            return text.Append("No arguments.").ToString();

        var required = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(n => n.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        return text.Append(McpMarkdown.Table(
            ["argument", "type", "required", "about"],
            properties.EnumerateObject().Select(p => (IReadOnlyList<string>)
            [
                p.Name,
                TypeOf(p.Value),
                required.Contains(p.Name) ? "yes" : string.Empty,
                p.Value.TryGetProperty("description", out var about) ? about.GetString() ?? string.Empty : string.Empty,
            ]))).ToString();
    }

    private async Task<CallToolResult> RunAsync(
        RequestContext<CallToolRequestParams> context, string name, Dictionary<string, JsonElement>? args, bool read,
        CancellationToken ct)
    {
        var tool = await FindAdmittedAsync(context, name, ct);
        if (IsRead(tool) != read)
            throw new McpProtocolException(
                read ? $"'{name}' changes data: run it with write." : $"'{name}' only reads: run it with read.",
                McpErrorCode.InvalidParams);

        if (tool.ProtocolTool.InputSchema.TryGetProperty("required", out var required))
        {
            foreach (var parameter in required.EnumerateArray())
            {
                var parameterName = parameter.GetString()!;
                if (args?.ContainsKey(parameterName) != true)
                    throw new McpProtocolException(
                        $"Missing required argument '{parameterName}' for tool '{name}'.", McpErrorCode.InvalidParams);
            }
        }

        return McpMarkdown.Render(await DispatchAsync(context, tool, args, tool.InvokeAsync, ct));
    }

    private IEnumerable<McpServerTool> Inner() => tools.Where(t => !Names.Contains(t.ProtocolTool.Name));

    private async Task<McpServerTool> FindAdmittedAsync(
        RequestContext<CallToolRequestParams> context, string name, CancellationToken ct) =>
        Inner().FirstOrDefault(t => string.Equals(t.ProtocolTool.Name, name, StringComparison.Ordinal)) is { } tool
        && await AdmitsAsync(context, tool, ct)
            ? tool
            : throw new McpProtocolException($"Unknown tool: '{name}'", McpErrorCode.InvalidParams);

    /// <summary>
    /// Runs every tool-call filter the server has, with a stand-in for the tool: admitted means no filter refused.
    /// A filter must therefore only admit or refuse before calling on, never act, or discovery would act too.
    /// </summary>
    private static async Task<bool> AdmitsAsync(
        RequestContext<CallToolRequestParams> context, McpServerTool tool, CancellationToken ct)
    {
        try
        {
            await DispatchAsync(context, tool, null, static (_, _) => ValueTask.FromResult(new CallToolResult()), ct);
            return true;
        }
        catch (McpProtocolException)
        {
            return false;
        }
    }

    /// <summary>
    /// The SDK's own <c>tools/call</c> pipeline, rebuilt around <paramref name="tool"/> from the server's filter lists
    /// (the SDK keeps its built pipeline private), so an inner call meets the same scope gate and <c>[Authorize]</c>
    /// filters as a direct call would, as the same caller.
    /// </summary>
    private static async Task<CallToolResult> DispatchAsync(
        RequestContext<CallToolRequestParams> context, McpServerTool tool, IDictionary<string, JsonElement>? args,
        McpRequestHandler<CallToolRequestParams, CallToolResult> run, CancellationToken ct)
    {
        var filters = context.Server.ServerOptions.Filters.Request;
        var inner = new RequestContext<CallToolRequestParams>(
            context.Server, context.JsonRpcRequest, new CallToolRequestParams { Name = tool.ProtocolTool.Name, Arguments = args })
        {
            MatchedPrimitive = tool,
            Services = context.Services,
        };

        var call = run;
        for (var i = filters.CallToolFilters.Count - 1; i >= 0; i--)
            call = filters.CallToolFilters[i](call);

#pragma warning disable MCPEXP002 // The SDK's [Authorize] check for tools/call lives only in these filters.
        McpRequestHandler<CallToolRequestParams, ResultOrAlternate<CallToolResult>> outer = async (c, t) => await call(c, t);
        for (var i = filters.CallToolWithAlternateFilters.Count - 1; i >= 0; i--)
        {
            var next = outer;
            var filter = filters.CallToolWithAlternateFilters[i];
            outer = (c, t) => filter(c, next, t);
        }

        var result = await outer(inner, ct);
        return result.Result ?? throw new InvalidOperationException("A tool-call filter answered with an alternate result.");
#pragma warning restore MCPEXP002
    }

    private static bool IsRead(McpServerTool tool) => tool.ProtocolTool.Annotations?.ReadOnlyHint == true;

    private static string Kind(McpServerTool tool) => IsRead(tool) ? "read" : "write";

    private static string FirstLine(string? text) => (text ?? string.Empty).Split('\n')[0].Trim();

    private static string TypeOf(JsonElement schema)
    {
        if (schema.TryGetProperty("enum", out var values))
            return "one of: " + string.Join(", ", values.EnumerateArray().Where(v => v.ValueKind != JsonValueKind.Null).Select(v => v.ToString()));
        if (schema.TryGetProperty("format", out var format))
            return format.GetString() ?? string.Empty;
        if (!schema.TryGetProperty("type", out var type))
            return schema.GetRawText();

        var name = type.ValueKind == JsonValueKind.Array
            ? string.Join(" or ", type.EnumerateArray().Select(t => t.GetString()).Where(t => !string.Equals(t, "null", StringComparison.Ordinal)))
            : type.GetString() ?? string.Empty;
        return string.Equals(name, "array", StringComparison.Ordinal) && schema.TryGetProperty("items", out var items)
            ? "list of " + TypeOf(items)
            : string.Equals(name, "object", StringComparison.Ordinal) && schema.TryGetProperty("properties", out _)
                ? schema.GetRawText()
                : name;
    }
}
