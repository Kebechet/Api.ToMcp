namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Finds out the headers a tool's request reaches the app with, by a request that goes through the invoker's client, for
/// its default headers and those its handlers add, but not into the app. Every <see cref="ToolRehearsal"/> of a list takes
/// them from one such request, so the client's handlers run, and log, once for the list rather than once for each tool.
/// </summary>
internal sealed class ToolRequestHeaderProbe
{
    private static readonly HttpRequestOptionsKey<ToolRequestHeaderProbe> OptionKey = new("Api.ToMcp.ToolRequestHeaderProbe");

    /// <summary>
    /// The headers; null as long as no request of the probe's has come through the client.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string[]>>? Headers { get; private set; }

    /// <summary>
    /// The probe the request was sent for; null for any other request.
    /// </summary>
    public static ToolRequestHeaderProbe? Find(HttpRequestMessage request)
    {
        return request.Options.TryGetValue(OptionKey, out var probe) ? probe : null;
    }

    /// <summary>
    /// Makes the request this probe's.
    /// </summary>
    public void SendWith(HttpRequestMessage request)
    {
        request.Options.Set(OptionKey, this);
    }

    /// <summary>
    /// Takes the headers of the request, which has come through the client.
    /// </summary>
    public void Take(HttpRequestMessage request)
    {
        Headers = request.Headers.Select(x => KeyValuePair.Create(x.Key, x.Value.ToArray())).ToList();
    }
}
