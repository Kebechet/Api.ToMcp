using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Leaves out of the tool list every generated tool whose endpoint refuses the caller, as <see cref="McpToolAccess"/>
/// finds it. The call of such a tool is refused by the API itself.
/// </summary>
internal static class McpToolListFilter
{
    public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> Create(McpRequestHandler<ListToolsRequestParams, ListToolsResult> next)
    {
        return async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken);
            var services = context.Services ?? throw new InvalidOperationException("The tool list cannot be made for its caller: the MCP request has no services.");
            var tools = await services.GetRequiredService<McpToolAccess>().SelectListedAsync(result.Tools, context, services, cancellationToken);

            // A result of its own, as a filter of the app's may keep the one it returned for the next caller. Cached for
            // everyone, as it may ask, one caller's list would be shown to another.
            return new ListToolsResult
            {
                Tools = tools,
                NextCursor = result.NextCursor,
                TimeToLive = result.TimeToLive,
                CacheScope = result.CacheScope == CacheScope.Public ? CacheScope.Private : result.CacheScope,
                Meta = result.Meta,
                ResultType = result.ResultType
            };
        };
    }
}
