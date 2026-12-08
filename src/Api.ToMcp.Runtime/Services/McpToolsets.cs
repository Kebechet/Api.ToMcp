using System.Reflection;
using Api.ToMcp.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// The toolsets the tools name in their <see cref="McpToolsetAttribute"/>, and the ones MCP endpoints serve.
/// </summary>
internal sealed class McpToolsets
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private readonly IOptions<McpServerOptions> _serverOptions;
    private readonly IOptions<HttpServerTransportOptions> _transportOptions;
    private readonly HashSet<string> _servedToolsets = new(NameComparer);

    public McpToolsets(IOptions<McpServerOptions> serverOptions, IOptions<HttpServerTransportOptions> transportOptions)
    {
        _serverOptions = serverOptions;
        _transportOptions = transportOptions;
    }

    public static bool IsInToolset(McpServerTool tool, string toolset)
    {
        return GetToolsets(tool).Contains(toolset, NameComparer);
    }

    /// <summary>
    /// Has the endpoints that carry <see cref="McpEndpointToolset"/> serve the tools of their toolset only.
    /// </summary>
    /// <exception cref="InvalidOperationException">No tool belongs to the toolset, as when its name is mistyped.</exception>
    public void Serve(string toolset, string pattern)
    {
        var toolNamesByToolset = GetToolNamesByToolset();
        if (!toolNamesByToolset.ContainsKey(toolset))
        {
            var fix = toolNamesByToolset.Count > 0
                ? $"The tools' toolsets are: {string.Join(", ", toolNamesByToolset.Keys)}. Fix the name, or mark"
                : "No tool names a toolset. Mark";
            throw new InvalidOperationException(
                $"No MCP tool belongs to the toolset '{toolset}' that {nameof(McpExtensions.MapMcpEndpoint)}(\"{pattern}\") serves. {fix} tools with [McpToolset(\"{toolset}\")]. The attribute gives an action no tool by itself: generator.json or [McpExpose] has to select it. Of tools that share a name, the MCP SDK keeps only one.");
        }

        if (_servedToolsets.Count == 0)
        {
            LimitSessionsToTheirToolset(_transportOptions.Value);
        }

        _servedToolsets.Add(toolset);
    }

    /// <summary>
    /// The toolsets tools name and no endpoint serves, with the names of those tools; none while every endpoint serves
    /// every tool, so a toolset makes no difference yet.
    /// </summary>
    public IEnumerable<(string Toolset, IReadOnlyList<string> ToolNames)> GetUnservedToolsets()
    {
        if (_servedToolsets.Count == 0)
        {
            return [];
        }

        return GetToolNamesByToolset()
            .Where(x => !_servedToolsets.Contains(x.Key))
            .Select(x => (x.Key, (IReadOnlyList<string>)x.Value));
    }

    /// <summary>
    /// Takes the tools outside an endpoint's toolset out of the options the SDK creates for each session started there, or
    /// for each request of a client without one, so it neither lists them nor finds them when called. Set here rather than
    /// for every app, because in a stateful mode the SDK lets all sessions share one <see cref="McpServerOptions"/>, and so
    /// the tools an app adds to it later, only while there is no callback.
    /// </summary>
    private static void LimitSessionsToTheirToolset(HttpServerTransportOptions transportOptions)
    {
        var configureSessionOptions = transportOptions.ConfigureSessionOptions;
        transportOptions.ConfigureSessionOptions = async (context, serverOptions, cancellationToken) =>
        {
            if (configureSessionOptions is not null)
            {
                await configureSessionOptions(context, serverOptions, cancellationToken);
            }

            var toolset = McpEndpointToolset.Find(context);
            if (toolset is null || serverOptions.ToolCollection is null)
            {
                return;
            }

            // A collection of its own: one the app set on the options is the same for every session.
            var tools = new McpServerPrimitiveCollection<McpServerTool>();
            foreach (var tool in serverOptions.ToolCollection.Where(x => IsInToolset(x, toolset)))
            {
                tools.Add(tool);
            }

            serverOptions.ToolCollection = tools;
        };
    }

    private SortedDictionary<string, List<string>> GetToolNamesByToolset()
    {
        var toolNamesByToolset = new SortedDictionary<string, List<string>>(NameComparer);
        IEnumerable<McpServerTool> tools = _serverOptions.Value.ToolCollection ?? [];
        foreach (var tool in tools.OrderBy(x => x.ProtocolTool.Name, StringComparer.Ordinal))
        {
            foreach (var toolset in GetToolsets(tool).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(NameComparer))
            {
                toolNamesByToolset.TryAdd(toolset, []);
                toolNamesByToolset[toolset].Add(tool.ProtocolTool.Name);
            }
        }

        return toolNamesByToolset;
    }

    /// <summary>
    /// The SDK lists the attributes of a tool's class before those of its method, so the last one is the method's own, if
    /// it has one. Its class is the one that declares the method, so for a method the tool's class inherits, the class's own
    /// attribute is read here.
    /// </summary>
    private static IReadOnlyList<string> GetToolsets(McpServerTool tool)
    {
        var method = tool.Metadata.OfType<MethodInfo>().FirstOrDefault();
        if (method is not null && method.ReflectedType != method.DeclaringType && !method.IsDefined(typeof(McpToolsetAttribute)))
        {
            return method.ReflectedType?.GetCustomAttribute<McpToolsetAttribute>()?.Names ?? [];
        }

        return tool.Metadata.OfType<McpToolsetAttribute>().LastOrDefault()?.Names ?? [];
    }
}
