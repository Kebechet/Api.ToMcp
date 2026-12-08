using Api.ToMcp.Runtime.Services;
using Microsoft.AspNetCore.Http;

namespace Api.ToMcp.Runtime;

/// <summary>
/// Tells a tool's request apart from a client's.
/// </summary>
public static class McpToolRequestExtensions
{
    /// <summary>
    /// Whether the request is a tool's, run through the app's request pipeline in process: whether it carries
    /// <see cref="IMcpToolRequestFeature"/>, which no client can send. Use it where the app has to tell a tool's request
    /// from a client's, such as a rate limiter's partition: the tool's request carries the connection of the MCP request
    /// it was made for, whose client still holds that request.
    /// </summary>
    /// <param name="context">The request's context.</param>
    public static bool IsMcpToolRequest(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Features.Get<IMcpToolRequestFeature>() is not null;
    }

    /// <summary>
    /// Whether the tool list asks, with this request, whether the caller may use a tool. The request runs through the app as
    /// the tool's call does, but has none of its arguments and never runs the endpoint. An authorization handler that needs
    /// the arguments, such as one that lets in the owner of the record whose id the route holds, refuses it, and the tool is
    /// hidden. Such a handler can let this request in to show the tool to a caller who is signed in, as every call is still
    /// checked. A middleware that does something about each request, such as to count or record it, can leave this one out.
    /// </summary>
    /// <param name="context">The request's context.</param>
    public static bool IsMcpToolListing(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return ToolRehearsal.IsRehearsed(context);
    }
}
