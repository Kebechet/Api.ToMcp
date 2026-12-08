namespace Api.ToMcp.Abstractions;

/// <summary>
/// The toolsets a tool belongs to: named groups of tools, each of which an MCP endpoint can serve on its own, as
/// <c>app.MapMcpEndpoint("mcp-admin", toolset: "admin")</c> does. An endpoint mapped without a toolset serves every tool.
/// It goes on a controller or an action, on a Minimal API handler or the class that declares it, and on a hand-written
/// tool or its class. On an action or a tool it replaces the one on the class, so <c>[McpToolset]</c> without a name takes
/// one action out of its controller's toolsets. It exposes nothing by itself: <see cref="McpExposeAttribute"/> and
/// <c>generator.json</c> still decide which actions get a tool.
/// </summary>
/// <remarks>
/// A toolset keeps a client's list of tools short; it is no security boundary. Protect the endpoint that serves it with
/// authorization, as in <c>app.MapMcpEndpoint("mcp-admin", toolset: "admin").RequireAuthorization("AdminOnly")</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class McpToolsetAttribute : Attribute
{
    /// <param name="names">The toolsets' names, compared ignoring case.</param>
    public McpToolsetAttribute(params string[] names)
    {
        Names = names ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> Names { get; }
}
