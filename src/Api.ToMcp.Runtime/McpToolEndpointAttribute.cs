using System.ComponentModel;

namespace Api.ToMcp.Runtime;

/// <summary>
/// Emitted by the Api.ToMcp source generator on every generated tool; not meant to be written by hand. It names the
/// endpoint the tool calls, whose access rules decide which callers the tool is listed for.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class McpToolEndpointAttribute : Attribute
{
    public McpToolEndpointAttribute(string httpMethod, string route)
    {
        HttpMethod = httpMethod;
        Route = route;
    }

    public string HttpMethod { get; }

    /// <summary>
    /// The route template the tool calls the endpoint at.
    /// </summary>
    public string Route { get; }

    /// <summary>
    /// The endpoint's own route template where it differs from <see cref="Route"/>, which then has an API version in place
    /// of the template's placeholder.
    /// </summary>
    public string? Template { get; set; }

    /// <summary>
    /// The full name of the controller that serves the endpoint; null for a Minimal API endpoint.
    /// </summary>
    public string? Controller { get; set; }

    /// <summary>
    /// The name of the controller's method; null for a Minimal API endpoint.
    /// </summary>
    public string? Action { get; set; }
}
