namespace Api.ToMcp.Runtime;

/// <summary>
/// The characters a route is written with, which the runtime reads and builds the paths of requests with.
/// </summary>
internal static class RouteTokens
{
    /// <summary>
    /// Separates the segments of a path, and starts one at the app's root.
    /// </summary>
    public const char PathSeparator = '/';

    /// <summary>
    /// Starts a route at the app's root as its first segment, where routing drops it.
    /// </summary>
    public const string AppRoot = "~";

    /// <summary>
    /// Starts the place of a route value.
    /// </summary>
    public const char RouteValueStart = '{';

    /// <summary>
    /// Ends the place of a route value.
    /// </summary>
    public const char RouteValueEnd = '}';
}
