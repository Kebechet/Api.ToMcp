using System.Reflection;
using ModelContextProtocol.Server;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// A tool the generator wrote, as its method says, whatever the app makes of the tool itself, such as a wrapper.
/// </summary>
/// <param name="Name">The tool's name.</param>
/// <param name="Endpoint">The endpoint it calls; null for a tool of a generator that did not say.</param>
internal sealed record GeneratedTool(string? Name, McpToolEndpointAttribute? Endpoint)
{
    public static GeneratedTool Of(MethodInfo toolMethod)
    {
        return new GeneratedTool(toolMethod.GetCustomAttribute<McpServerToolAttribute>()?.Name, toolMethod.GetCustomAttribute<McpToolEndpointAttribute>());
    }
}
