using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Finds out whether the app lets a caller use a tool, for the tool list: a request like the one the tool's call sends, but
/// without the call's arguments, runs through the app's pipeline up to the tool's endpoint. The app signs the caller in and
/// checks the endpoint's rules itself, as the request already has an endpoint with the metadata of the tool's. That one
/// runs in place of the tool's, which is never reached.
/// </summary>
internal sealed class ToolRehearsal
{
    /// <summary>
    /// Ends the path of the request, by which the app's logs tell it from a call.
    /// </summary>
    public const string PathSegment = "mcp-tool-list";

    private static readonly HttpRequestOptionsKey<ToolRehearsal> OptionKey = new("Api.ToMcp.ToolRehearsal");
    private static readonly RequestDelegate Answer = AnswerAsync;

    /// <summary>
    /// The endpoint that stands in for each of the app's, kept as ASP.NET Core keeps what it works out of an endpoint's
    /// metadata.
    /// </summary>
    private static readonly ConditionalWeakTable<RouteEndpoint, RouteEndpoint> StandIns = new();

    /// <summary>
    /// Keeps the request out of the app's output cache, where its answer could become that of another request, or another
    /// request's answer its own.
    /// </summary>
    private static readonly OutputCacheAttribute NoOutputCache = new() { NoStore = true };

    /// <summary>
    /// Ends a request the app routes elsewhere, as to an error page: it did not let the caller through.
    /// </summary>
    private static readonly Endpoint Elsewhere = new(RefuseAsync, new EndpointMetadataCollection(NoOutputCache), PathSegment);

    private readonly string _toolName;
    private readonly RouteEndpoint _endpoint;

    /// <param name="toolName">The tool's name.</param>
    /// <param name="httpMethod">The method of the tool's request.</param>
    /// <param name="route">The route template of the tool's request.</param>
    /// <param name="endpoint">The endpoint the tool's request reaches.</param>
    public ToolRehearsal(string toolName, string httpMethod, string route, RouteEndpoint endpoint)
    {
        _toolName = toolName;
        _endpoint = endpoint;
        Method = new HttpMethod(httpMethod);
        Path = GetPath(route);
    }

    public HttpMethod Method { get; }

    /// <summary>
    /// The path of the request, as a URL has it: the tool's route, with the name of each route value in place of the value,
    /// and <see cref="PathSegment"/>.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Whether the app let the caller through to the endpoint.
    /// </summary>
    public bool IsAllowed { get; private set; }

    /// <summary>
    /// The rehearsal the request was sent for; null for a tool call's.
    /// </summary>
    public static ToolRehearsal? Find(HttpRequestMessage request)
    {
        return request.Options.TryGetValue(OptionKey, out var rehearsal) ? rehearsal : null;
    }

    /// <summary>
    /// Whether the request is a rehearsal's and can run no endpoint of the app's.
    /// </summary>
    public static bool IsRehearsed(HttpContext context)
    {
        return context.Features.Get<IEndpointFeature>() is EndpointGuard;
    }

    /// <summary>
    /// Whether a redirect leaves the request at its path, whichever case it is in and with or without a slash at its end.
    /// One that leads elsewhere, as to a sign-in page, refuses the caller.
    /// </summary>
    public static bool IsRedirectedToItself(Uri requestUri, Uri target)
    {
        return string.Equals(
            requestUri.AbsolutePath.TrimEnd(RouteTokens.PathSeparator),
            target.AbsolutePath.TrimEnd(RouteTokens.PathSeparator),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Makes the request this rehearsal's.
    /// </summary>
    public void SendWith(HttpRequestMessage request)
    {
        request.Options.Set(OptionKey, this);
    }

    /// <summary>
    /// Gives the request its endpoint before the app sees it, as routing leaves alone a request that has one.
    /// </summary>
    public void Prepare(HttpContext context)
    {
        context.Features.Set(this);
        context.Features.Set<IMcpToolRequestFeature>(new McpToolRequestFeature(_toolName));
        context.Features.Set<IEndpointFeature>(new EndpointGuard());
        context.SetEndpoint(StandIns.GetValue(_endpoint, CreateStandIn));
        context.Request.RouteValues = new RouteValueDictionary(_endpoint.RoutePattern.Defaults);
    }

    /// <summary>
    /// The endpoint with everything of the app's own but what it runs. A rate limiter does not count it.
    /// </summary>
    private static RouteEndpoint CreateStandIn(RouteEndpoint endpoint)
    {
        var metadata = new EndpointMetadataCollection([.. endpoint.Metadata, new DisableRateLimitingAttribute(), NoOutputCache]);

        return new RouteEndpoint(Answer, endpoint.RoutePattern, endpoint.Order, metadata, endpoint.DisplayName);
    }

    private static async Task AnswerAsync(HttpContext context)
    {
        var rehearsal = context.Features.GetRequiredFeature<ToolRehearsal>();
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ActionDescriptor>();
        rehearsal.IsAllowed = action is null || await MvcAuthorizationFilters.LetInAsync(context, action);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = rehearsal.IsAllowed ? StatusCodes.Status204NoContent : StatusCodes.Status403Forbidden;
        }
    }

    /// <summary>
    /// Refuses the caller, unless the app shows its page for an error, whose status says more.
    /// </summary>
    private static Task RefuseAsync(HttpContext context)
    {
        if (!context.Response.HasStarted && context.Response.StatusCode < StatusCodes.Status400BadRequest)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        }

        return Task.CompletedTask;
    }

    private static string GetPath(string route)
    {
        var segments = RoutePatternFactory.Parse(route).PathSegments
            .Select(x => Uri.EscapeDataString(string.Concat(x.Parts.Select(GetText))))
            .Append(PathSegment);

        return RouteTokens.PathSeparator + string.Join(RouteTokens.PathSeparator, segments);
    }

    private static string GetText(RoutePatternPart part)
    {
        return part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart parameter => $"{RouteTokens.RouteValueStart}{parameter.Name}{RouteTokens.RouteValueEnd}",
            _ => string.Empty
        };
    }

    /// <summary>
    /// The endpoint of the request, which is never one of the app's, not even when the app takes the request's off and has
    /// routing find another, as it does after it rewrites the path.
    /// </summary>
    private sealed class EndpointGuard : IEndpointFeature
    {
        private Endpoint? _endpoint;

        public Endpoint? Endpoint
        {
            get => _endpoint;
            set => _endpoint = value is null || ReferenceEquals(value.RequestDelegate, Answer) ? value : Elsewhere;
        }
    }
}
