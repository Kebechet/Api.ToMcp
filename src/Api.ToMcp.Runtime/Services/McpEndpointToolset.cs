using Microsoft.AspNetCore.Http;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// The metadata <c>MapMcpEndpoint</c> gives an MCP endpoint that serves one toolset.
/// </summary>
internal sealed class McpEndpointToolset
{
    public McpEndpointToolset(string name)
    {
        Name = name;
    }

    public string Name { get; }

    /// <summary>
    /// The toolset of the endpoint that serves the request, or <see langword="null"/> when that endpoint serves every tool.
    /// </summary>
    public static string? Find(HttpContext context)
    {
        return context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointToolset>()?.Name;
    }
}
