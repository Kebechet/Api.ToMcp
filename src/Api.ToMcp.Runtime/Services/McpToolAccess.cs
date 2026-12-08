using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Decides which tools a caller is listed: every hand-written one, and each generated one the app lets the caller use, as a
/// <see cref="ToolRehearsal"/> finds out.
/// </summary>
internal sealed class McpToolAccess
{
    private readonly Func<IServiceProvider, McpHttpInvoker> _createInvoker;
    private readonly ILogger<McpToolAccess> _logger;
    private readonly Dictionary<string, GeneratedTool> _generatedTools = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _warnedTools = new(StringComparer.Ordinal);
    private volatile FoundEndpoints? _foundEndpoints;

    /// <param name="createInvoker">Creates the package's invoker, also where the app registered its own, which may call
    /// another API.</param>
    /// <param name="generatedTools">The tools the generator wrote.</param>
    /// <param name="logger">The logger.</param>
    public McpToolAccess(Func<IServiceProvider, McpHttpInvoker> createInvoker, IEnumerable<GeneratedTool> generatedTools, ILogger<McpToolAccess> logger)
    {
        _createInvoker = createInvoker;
        _logger = logger;
        foreach (var tool in generatedTools.Where(x => x.Name is not null))
        {
            _generatedTools.TryAdd(tool.Name!, tool);
        }
    }

    /// <summary>
    /// The tools of <paramref name="tools"/> the sender of <paramref name="message"/> is listed, in their order.
    /// </summary>
    public async Task<IList<Tool>> SelectListedAsync(IList<Tool> tools, MessageContext message, IServiceProvider services, CancellationToken cancellationToken)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var guardedTools = new List<GuardedTool>();
        foreach (var toolName in tools.Select(x => x.Name))
        {
            var isGenerated = TryGetGeneratedTool(toolName, message.Server, out var toolEndpoint);
            var endpoints = toolEndpoint is null ? [] : FindEndpoints(toolEndpoint, services);
            if (toolEndpoint is not null && endpoints.Count > 0)
            {
                guardedTools.Add(new GuardedTool(toolName, toolEndpoint, endpoints));
            }
            else if (!isGenerated || IsListedWithoutEndpoint(toolName, toolEndpoint, services))
            {
                listed.Add(toolName);
            }
        }

        if (guardedTools.Count > 0)
        {
            var allowedTools = await FindAllowedToolsAsync(guardedTools, _createInvoker(services), cancellationToken);
            listed.UnionWith(allowedTools);
        }

        return tools.Where(x => listed.Contains(x.Name)).ToList();
    }

    /// <summary>
    /// Whether the generator wrote the tool, and the endpoint the tool calls; null for a tool of a generator that did not
    /// say. The tool is the server's own rather than the app's, which may rename one for a session.
    /// </summary>
    private bool TryGetGeneratedTool(string toolName, McpServer server, out McpToolEndpointAttribute? toolEndpoint)
    {
        McpServerTool? tool = null;
        server.ServerOptions.ToolCollection?.TryGetPrimitive(toolName, out tool);
        _generatedTools.TryGetValue(toolName, out var generatedTool);
        toolEndpoint = tool?.Metadata.OfType<McpToolEndpointAttribute>().FirstOrDefault() ?? generatedTool?.Endpoint;

        return toolEndpoint is not null || generatedTool is not null || tool?.Metadata.OfType<McpRequiredScopeAttribute>().Any() == true;
    }

    /// <summary>
    /// The endpoints the tool's request can reach, looked up again only when the app's endpoints change. There are none for
    /// an app on the routing MVC had before endpoints, <c>UseMvc</c>: it would run the actions themselves in a
    /// <see cref="ToolRehearsal"/>.
    /// </summary>
    private IReadOnlyList<RouteEndpoint> FindEndpoints(McpToolEndpointAttribute toolEndpoint, IServiceProvider services)
    {
        if (!HasEndpointRouting(services))
        {
            return [];
        }

        var served = services.GetRequiredService<EndpointDataSource>().Endpoints;
        var found = _foundEndpoints;
        if (found is null || !ReferenceEquals(found.Served, served))
        {
            found = new FoundEndpoints(served);
            _foundEndpoints = found;
        }

        var key = (toolEndpoint.HttpMethod, toolEndpoint.Route, toolEndpoint.Controller, toolEndpoint.Action);

        return found.ByTool.GetOrAdd(key, _ => ToolEndpoints.Find(served, toolEndpoint));
    }

    private static bool HasEndpointRouting(IServiceProvider services)
    {
        return services.GetRequiredService<IOptions<MvcOptions>>().Value.EnableEndpointRouting;
    }

    /// <summary>
    /// Whether to list a tool whose endpoint the app does not serve. The app's own invoker may call an API elsewhere, whose
    /// rules cannot be read here. In any other app, a rule that cannot be found must not open the tool to everyone.
    /// </summary>
    private bool IsListedWithoutEndpoint(string toolName, McpToolEndpointAttribute? toolEndpoint, IServiceProvider services)
    {
        var hasEndpointRouting = HasEndpointRouting(services);
        if (toolEndpoint is not null && hasEndpointRouting && services.GetService<IMcpHttpInvoker>() is not McpHttpInvoker)
        {
            return true;
        }

        if (!_warnedTools.TryAdd(toolName, true))
        {
            return false;
        }

        if (toolEndpoint is null)
        {
            _logger.LogWarning(
                "The tool {ToolName} is not listed: an older version of Api.ToMcp generated it, which does not say which endpoint it calls, so who may use it is not known. Rebuild the project it is in with this version.",
                toolName);
        }
        else if (!hasEndpointRouting)
        {
            _logger.LogWarning(
                "The tool {ToolName} is not listed: the app sets MvcOptions.EnableEndpointRouting to false, as app.UseMvc() needs, and with it who may use the tool cannot be found out without running its action. Remove the setting, and replace app.UseMvc() with app.MapControllers().",
                toolName);
        }
        else
        {
            _logger.LogWarning(
                "The tool {ToolName} is not listed: the app serves no endpoint at {Method} {Route}, so who may use the tool is not known, and its calls would fail. Map the endpoint, as with app.MapControllers().",
                toolName,
                toolEndpoint.HttpMethod,
                toolEndpoint.Route);
        }

        return false;
    }

    private async Task<IReadOnlyList<string>> FindAllowedToolsAsync(IReadOnlyList<GuardedTool> tools, McpHttpInvoker invoker, CancellationToken cancellationToken)
    {
        var probe = new ToolRequestHeaderProbe();
        Exception? failure = null;
        try
        {
            await invoker.SendAsync(probe, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            failure = exception;
        }

        if (probe.Headers is null)
        {
            _logger.LogWarning(
                failure,
                "The tools {ToolNames} are not listed: a message handler of the HttpClient {HttpClientName} failed, or did not pass the request on, as it would not at their calls.",
                string.Join(", ", tools.Select(x => x.Name)),
                nameof(IMcpHttpInvoker));

            return [];
        }

        var allowedTools = new List<string>();
        foreach (var tool in tools)
        {
            var isAllowed = await IsAllowedAsync(tool, invoker, probe.Headers, cancellationToken);
            if (isAllowed)
            {
                allowedTools.Add(tool.Name);
            }
        }

        return allowedTools;
    }

    /// <summary>
    /// Whether every endpoint the tool's request can reach lets the caller in.
    /// </summary>
    private async Task<bool> IsAllowedAsync(GuardedTool tool, McpHttpInvoker invoker, IReadOnlyList<KeyValuePair<string, string[]>> headers, CancellationToken cancellationToken)
    {
        foreach (var endpoint in tool.Endpoints)
        {
            HttpStatusCode? statusCode = null;
            Exception? failure = null;
            var isAllowed = false;
            try
            {
                var rehearsal = new ToolRehearsal(tool.Name, tool.Endpoint.HttpMethod, tool.Endpoint.Route, endpoint);
                statusCode = await invoker.SendAsync(rehearsal, headers, cancellationToken);
                isAllowed = rehearsal.IsAllowed;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failure = exception;
            }

            if (!isAllowed)
            {
                LogRefusal(tool, statusCode, failure);
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Logs why the caller is not listed the tool: at Warning the first time, unless the app just refuses the caller or
    /// sends the caller to sign in.
    /// </summary>
    private void LogRefusal(GuardedTool tool, HttpStatusCode? statusCode, Exception? failure)
    {
        var isRefusal = statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Redirect;
        var isWarned = !isRefusal && _warnedTools.TryAdd(tool.Name, true);
        _logger.Log(
            isWarned ? LogLevel.Warning : LogLevel.Debug,
            failure,
            "The tool {ToolName} is not listed: whether the caller may use its endpoint, {Method} {Route}, could not be found out, as the app did not let the request through. Status: {StatusCode}.",
            tool.Name,
            tool.Endpoint.HttpMethod,
            tool.Endpoint.Route,
            (int?)statusCode);
    }

    /// <summary>
    /// A tool the generator wrote, and the endpoints its request can reach.
    /// </summary>
    private sealed record GuardedTool(string Name, McpToolEndpointAttribute Endpoint, IReadOnlyList<RouteEndpoint> Endpoints);

    /// <summary>
    /// The endpoints found for each tool among those the app served at the time.
    /// </summary>
    private sealed class FoundEndpoints
    {
        public FoundEndpoints(IReadOnlyList<Endpoint> served)
        {
            Served = served;
        }

        public IReadOnlyList<Endpoint> Served { get; }

        // By what the attribute says rather than the attribute, which compares itself by reflection.
        public ConcurrentDictionary<(string HttpMethod, string Route, string? Controller, string? Action), IReadOnlyList<RouteEndpoint>> ByTool { get; } = new();
    }
}
