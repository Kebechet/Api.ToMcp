using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Finds the endpoint a generated tool calls among those the app serves.
/// </summary>
internal static class ToolEndpoints
{
    /// <summary>
    /// The endpoints the tool's request can reach: usually one, and several when the app serves the same action or route
    /// more than once, as under two hosts or two API versions.
    /// </summary>
    public static IReadOnlyList<RouteEndpoint> Find(IEnumerable<Endpoint> endpoints, McpToolEndpointAttribute tool)
    {
        var served = endpoints
            .OfType<RouteEndpoint>()
            .Where(x => IsMatched(x) && IsServedFor(x, tool.HttpMethod));
        if (tool.Controller is null)
        {
            return served.Where(x => IsAtRoute(x, tool)).ToList();
        }

        // The app may serve the action at another route than the generator reads, as with a route convention, but never
        // lets another action decide who may use this one.
        var ofAction = served.Where(x => IsOfAction(x, tool)).ToList();
        var atRoute = ofAction.Where(x => IsAtRoute(x, tool)).ToList();

        return atRoute.Count > 0 ? atRoute : ofAction;
    }

    private static bool IsMatched(RouteEndpoint endpoint)
    {
        return endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true;
    }

    private static bool IsServedFor(RouteEndpoint endpoint, string httpMethod)
    {
        var httpMethods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;

        return httpMethods is null || httpMethods.Count == 0 || httpMethods.Contains(httpMethod, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsOfAction(RouteEndpoint endpoint, McpToolEndpointAttribute tool)
    {
        var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();

        return action is not null && action.ControllerTypeInfo.FullName == tool.Controller && action.MethodInfo.Name == tool.Action;
    }

    private static bool IsAtRoute(RouteEndpoint endpoint, McpToolEndpointAttribute tool)
    {
        var template = endpoint.RoutePattern.RawText;

        return template is not null && string.Equals(Normalize(template), Normalize(tool.Template ?? tool.Route), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The template without what routing ignores: the slashes at its ends and the <c>~/</c> it may start with, which a
    /// route in a route group keeps after the group's prefix.
    /// </summary>
    private static string Normalize(string route)
    {
        var segments = route.Split(RouteTokens.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Where(x => x != RouteTokens.AppRoot);

        return string.Join(RouteTokens.PathSeparator, segments);
    }
}
