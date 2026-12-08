using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Serves a generated tool's API request inside this process, through the request pipeline the host built for the
/// server: every middleware a request the server receives passes, the startup filters' included, with no socket and no
/// address to call. The request carries the connection of the MCP request it is made for, as the same client's next
/// request would, and <see cref="IMcpToolRequestFeature"/>, by which the app tells it from that client's own requests.
/// </summary>
/// <remarks>
/// The request gets the logs, the span and the metrics hosting gives a request the server receives, through
/// <see cref="InProcessRequestDiagnostics"/>, and its span is a child of the tool call's <see cref="Activity"/>. The
/// server's limits of a request hold it, as <see cref="ServerRequestLimits"/> says; a request they refuse never reaches
/// hosting, as with Kestrel, so it gets no log, span or metric. What the server does on the connection before the pipeline,
/// such as Kestrel's connection middleware and the TLS handshake, does not apply, as the request runs on the MCP request's
/// connection, which passed them. Nor does an IIS module.
/// </remarks>
internal sealed class InProcessApiPipeline
{
    /// <summary>
    /// The default of <see cref="HttpClientHandler.MaxAutomaticRedirections"/>.
    /// </summary>
    internal const int MaxAutomaticRedirections = 50;

    /// <summary>
    /// The header in which the ASP.NET Core Module passes its pairing token to an app behind IIS out of process, which
    /// ASP.NET Core names only privately.
    /// </summary>
    private const string IisPairingTokenHeader = "MS-ASPNETCORE-TOKEN";

    private readonly IHttpContextFactory _httpContextFactory;
    private readonly ILogger<InProcessApiPipeline> _logger;
    private readonly InProcessRequestDiagnostics _diagnostics;
    private RequestDelegate? _application;
    private ServerRequestLimits _serverLimits = ServerRequestLimits.None;

    public InProcessApiPipeline(IHttpContextFactory httpContextFactory, ILogger<InProcessApiPipeline> logger, InProcessRequestDiagnostics diagnostics)
    {
        _httpContextFactory = httpContextFactory;
        _logger = logger;
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Whether the host has built the pipeline, which it does when it starts, before the server takes requests.
    /// </summary>
    public bool IsCaptured => _application is not null;

    /// <param name="application">The pipeline the host built for the server.</param>
    /// <param name="serverLimits">The limits of the server the pipeline was built for, which hold every request.</param>
    public void Capture(RequestDelegate application, ServerRequestLimits serverLimits)
    {
        _serverLimits = serverLimits;
        _application = application;
    }

    /// <summary>
    /// Serves the request and returns the response the app wrote, as an <see cref="HttpClient"/> would have received it
    /// from the server. A redirect is followed as <see cref="HttpClientHandler"/> follows one when it points to an address
    /// the app serves itself; any other is returned as it is.
    /// </summary>
    /// <param name="request">
    /// The request, whose absolute URI is the address a client would call: the scheme and host the app sees, then the MCP
    /// request's path base, the path and the query.
    /// </param>
    /// <param name="caller">The MCP request the tool call came in, whose path base and connection the request carries.</param>
    /// <param name="cancellationToken">
    /// Aborts the request, as a client that goes away does, and stops waiting for the app at once.
    /// </param>
    /// <exception cref="HttpRequestException">
    /// The app aborted the request, or threw after its response started, which a server answers by dropping the
    /// connection.
    /// </exception>
    /// <exception cref="InvalidOperationException">The host has not built the pipeline.</exception>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpContext? caller, CancellationToken cancellationToken)
    {
        var headerProbe = ToolRequestHeaderProbe.Find(request);
        if (headerProbe is not null)
        {
            headerProbe.Take(request);
            return new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request };
        }

        var application = _application ?? throw new InvalidOperationException(
            $"The tool's API request {request.Method} {request.RequestUri} cannot run: a tool runs its API request in process, through the app's request pipeline, " +
            "and the host has not built it. An ASP.NET Core web host builds it when it starts, so call a tool only once the app has started, with app.Run(), " +
            "app.StartAsync() or WebApplicationFactory, and register no IApplicationBuilderFactory of your own after AddMcpTools.");
        var forwardedPathBase = GetForwardedPathBase(caller);
        var rehearsal = ToolRehearsal.Find(request);

        var response = await ServeAsync(application, request, caller, forwardedPathBase, cancellationToken);
        for (var redirections = 0; redirections < MaxAutomaticRedirections; redirections++)
        {
            var target = GetRedirectTarget(response, request.RequestUri!, forwardedPathBase);
            if (target is null)
            {
                return response;
            }

            var isRedirectedAsGet = IsRedirectedAsGet((int)response.StatusCode, request.Method);
            var isRehearsalSentElsewhere = rehearsal is not null && (isRedirectedAsGet || !ToolRehearsal.IsRedirectedToItself(request.RequestUri!, target));
            if (isRehearsalSentElsewhere)
            {
                return response;
            }

            // HttpClientHandler drops Authorization on every redirect, as it may lead to another server. Here it leads only
            // back into the app that served the request, so the hop keeps it, as the same user's next request.
            if (isRedirectedAsGet)
            {
                request.Method = HttpMethod.Get;
                request.Content = null;
            }

            request.RequestUri = target;
            response.Dispose();
            response = await ServeAsync(application, request, caller, forwardedPathBase, cancellationToken);
        }

        return response;
    }

    /// <summary>
    /// The part of the MCP request's path base that did not come out of its path: one the server gave it, as IIS gives the
    /// application's path, or one a middleware took from a header, as the forwarded-headers middleware takes
    /// <c>X-Forwarded-Prefix</c>. The rest of it is what <c>Map</c> or <c>UsePathBase</c> moved from its path.
    /// </summary>
    private static PathString GetForwardedPathBase(HttpContext? caller)
    {
        if (caller is null)
        {
            return PathString.Empty;
        }

        var entry = caller.Features.Get<PipelineEntryFeature>();
        if (entry is null)
        {
            return caller.Request.PathBase;
        }

        var pathBase = caller.Request.PathBase.Value ?? string.Empty;
        var path = caller.Request.Path.Value ?? string.Empty;
        var entryPath = entry.Path.Value ?? string.Empty;
        if (!entryPath.EndsWith(path, StringComparison.Ordinal))
        {
            return caller.Request.PathBase;
        }

        var movedFromPath = entryPath[..^path.Length];
        return pathBase.EndsWith(movedFromPath, StringComparison.Ordinal)
            ? new PathString(pathBase[..^movedFromPath.Length])
            : caller.Request.PathBase;
    }

    /// <summary>
    /// Where a redirect sends the request, when <see cref="HttpClientHandler"/> would follow it and the app serves that
    /// address itself: at the request's scheme, host and port, under the path base the server or a proxy gave the MCP
    /// request. Any other redirect is left to the caller, so a <c>Location</c> the app built from a <c>Host</c> header
    /// sends nothing anywhere.
    /// </summary>
    internal static Uri? GetRedirectTarget(HttpResponseMessage response, Uri requestUri, PathString forwardedPathBase)
    {
        var location = response.Headers.Location;
        if (!IsRedirect((int)response.StatusCode) || location is null)
        {
            return null;
        }

        var target = location.IsAbsoluteUri ? location : new Uri(requestUri, location);
        var isSameOrigin = Uri.Compare(target, requestUri, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
        if (!isSameOrigin)
        {
            return null;
        }

        var isUnderForwardedPathBase = PathString.FromUriComponent(target).StartsWithSegments(forwardedPathBase, StringComparison.OrdinalIgnoreCase);
        return isUnderForwardedPathBase ? target : null;
    }

    private static bool IsRedirect(int statusCode)
    {
        return statusCode is StatusCodes.Status300MultipleChoices
            or StatusCodes.Status301MovedPermanently
            or StatusCodes.Status302Found
            or StatusCodes.Status303SeeOther
            or StatusCodes.Status307TemporaryRedirect
            or StatusCodes.Status308PermanentRedirect;
    }

    /// <summary>
    /// Whether <see cref="HttpClientHandler"/> sends the redirected request as a GET without a body: after a 303 any
    /// request but a GET or HEAD, and after a 300, 301 or 302 a POST. A 307 or 308 keeps the method and the body.
    /// </summary>
    internal static bool IsRedirectedAsGet(int statusCode, HttpMethod method)
    {
        return statusCode switch
        {
            StatusCodes.Status303SeeOther => method != HttpMethod.Get && method != HttpMethod.Head,
            StatusCodes.Status300MultipleChoices or StatusCodes.Status301MovedPermanently or StatusCodes.Status302Found => method == HttpMethod.Post,
            _ => false
        };
    }

    /// <summary>
    /// Serves one request, without following a redirect, unless the server's limits refuse it before the app sees it.
    /// </summary>
    private async Task<HttpResponseMessage> ServeAsync(
        RequestDelegate application,
        HttpRequestMessage request,
        HttpContext? caller,
        PathString forwardedPathBase,
        CancellationToken cancellationToken)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var serverLimits = _serverLimits;
        var exchange = await InProcessExchange.CreateAsync(request, caller, forwardedPathBase, serverLimits.MaxRequestBodySize, cancellationToken);
        var refusal = serverLimits.GetRefusal(exchange.Request);
        if (refusal is not null)
        {
            exchange.Dispose();
            return AnswerRefusal(request, refusal);
        }

        var callerActivity = Activity.Current;
        var rehearsal = ToolRehearsal.Find(request);

        Task<Exception?> serving;

        // A request the server receives starts in an execution context of its own. Flowing the caller's would also flow
        // the IHttpContextAccessor's holder of the MCP request's context, which the context factory clears when it sets
        // the request's own, so the MCP request would lose its context.
        using (ExecutionContext.SuppressFlow())
        {
            serving = Task.Run(() => RunAsync(application, exchange, callerActivity, rehearsal));
        }

        // Canceling the call stops the wait at once, as it stops HttpClient's, even when the app does not watch the abort.
        // The app's request then ends in the background, where it still completes and disposes of the exchange.
        var unhandledException = await serving.WaitAsync(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (exchange.Lifetime.IsAborted)
        {
            throw new HttpRequestException("The app aborted the tool's in-process API request.");
        }

        if (unhandledException is not null && !exchange.Response.IsAnsweredWithUnhandledException)
        {
            throw new HttpRequestException("The app threw after the response of the tool's in-process API request started.", unhandledException);
        }

        _logger.Log(
            rehearsal is null ? LogLevel.Information : LogLevel.Debug,
            "Served the tool's API request {Method} {Url} in process with {StatusCode} in {ElapsedMilliseconds} ms.",
            request.Method.Method,
            request.RequestUri,
            exchange.Response.Feature.StatusCode,
            Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

        return exchange.CreateResponseMessage(request);
    }

    /// <summary>
    /// Answers a request the server's limits refuse as Kestrel answers it: with the status and no body, logged at the level
    /// Kestrel logs its own refusal at, under this category rather than Kestrel's.
    /// </summary>
    private HttpResponseMessage AnswerRefusal(HttpRequestMessage request, ServerRequestLimits.Refusal refusal)
    {
        _logger.LogDebug(
            "Refused the tool's API request {Method} {Url} in process with {StatusCode}, as the server refuses a request over its limits: {Reason}",
            request.Method.Method,
            request.RequestUri,
            refusal.StatusCode,
            refusal.Reason);

        // Kestrel writes ASP.NET Core's reason phrase, which for 414 is not the one HttpResponseMessage gives itself.
        return new HttpResponseMessage((HttpStatusCode)refusal.StatusCode)
        {
            RequestMessage = request,
            Version = HttpVersion.Version11,
            ReasonPhrase = ReasonPhrases.GetReasonPhrase(refusal.StatusCode),
            Content = new ByteArrayContent([])
        };
    }

    /// <summary>
    /// Runs the request through the pipeline as the server's hosting runs one it receives, and returns the exception the
    /// app let escape, if any. A request of <paramref name="rehearsal"/> gets no telemetry of hosting's: it is no request to
    /// the endpoint, whose counts of requests and failures it would change.
    /// </summary>
    private async Task<Exception?> RunAsync(RequestDelegate application, InProcessExchange exchange, Activity? callerActivity, ToolRehearsal? rehearsal)
    {
        using (exchange)
        {
            Activity.Current = callerActivity;

            var context = _httpContextFactory.Create(exchange.Features);
            rehearsal?.Prepare(context);
            var diagnostics = rehearsal is null ? _diagnostics.BeginRequest(context) : null;
            Exception? unhandledException = null;
            Exception? reportedException = null;
            var hasAppStartedTheResponse = false;
            try
            {
                try
                {
                    try
                    {
                        await application(context);
                    }
                    finally
                    {
                        // Read before StartAsync below starts it: Kestrel gives an aborted request 499 unless the app
                        // itself started the response.
                        hasAppStartedTheResponse = exchange.Response.Feature.HasStarted;
                    }

                    // A response without a body has not started yet. Like a server, run its OnStarting callbacks only
                    // when the app succeeded; one that throws fails the request as the app would.
                    await exchange.Response.Feature.StartAsync();

                    // Response.BodyWriter holds what the app wrote until a flush, and a server flushes it once the
                    // app ends.
                    await exchange.ResponseBody.CompleteAsync();
                }
                catch (Exception exception)
                {
                    unhandledException = exception;
                }

                reportedException = AnswerTheEnd(exchange, context, unhandledException, hasAppStartedTheResponse);
                await exchange.Response.Feature.CompleteAsync(_logger);
            }
            finally
            {
                if (diagnostics is not null)
                {
                    _diagnostics.EndRequest(context, diagnostics, reportedException);
                }

                _httpContextFactory.Dispose(context);
            }

            return unhandledException;
        }
    }

    /// <summary>
    /// Answers the end of the request as Kestrel does, and returns the exception it reports to hosting for the request's
    /// telemetry, if any. An aborted request whose app had not started the response when it returned or threw gets 499,
    /// as the request of a client that went away, though its <c>OnStarting</c> callbacks ran since, and its cancellation
    /// is no error. Any other exception the app let escape is logged, and answered with 500 or the status of a
    /// <see cref="BadHttpRequestException"/> when the request was not aborted.
    /// </summary>
    private Exception? AnswerTheEnd(InProcessExchange exchange, HttpContext context, Exception? unhandledException, bool hasAppStartedTheResponse)
    {
        var isAborted = exchange.Lifetime.IsRequestAborted;
        if (isAborted && !hasAppStartedTheResponse)
        {
            exchange.Response.AnswerAbort();
        }

        if (unhandledException is null)
        {
            return null;
        }

        if (isAborted && unhandledException is OperationCanceledException or IOException)
        {
            _logger.LogDebug("The tool's in-process API request {Method} {Path} was canceled.", context.Request.Method, context.Request.Path);
            return null;
        }

        _logger.LogError(
            unhandledException,
            "An unhandled exception was thrown by the app while serving the tool's API request {Method} {Path} in process.",
            context.Request.Method,
            context.Request.Path);
        if (!isAborted)
        {
            exchange.Response.AnswerUnhandledException(unhandledException);
        }

        return unhandledException;
    }

    /// <summary>
    /// The features a server would give the request, and the response the app writes into them.
    /// </summary>
    private sealed class InProcessExchange : IDisposable
    {
        private InProcessExchange(FeatureCollection features, InProcessResponse response, StreamResponseBodyFeature responseBody, RequestLifetimeFeature lifetime)
        {
            Features = features;
            Response = response;
            ResponseBody = responseBody;
            Lifetime = lifetime;
        }

        public FeatureCollection Features { get; }

        public IHttpRequestFeature Request => Features.Get<IHttpRequestFeature>()!;

        public InProcessResponse Response { get; }

        public StreamResponseBodyFeature ResponseBody { get; }

        public RequestLifetimeFeature Lifetime { get; }

        public static async Task<InProcessExchange> CreateAsync(
            HttpRequestMessage request,
            HttpContext? caller,
            PathString forwardedPathBase,
            long? maxRequestBodySize,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new ArgumentException("The request has no URI.", nameof(request));
            var body = request.Content is null
                ? []
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);

            // The part of the path base a server or proxy gave the MCP request starts the request as its path base, as the
            // app may have taken it from a header such as X-Forwarded-Prefix rather than from the path. The rest stays in
            // the path, for the Map or UsePathBase that took it from the MCP request's path to take it again.
            var fullPath = PathString.FromUriComponent(uri);
            var isUnderForwardedPathBase = fullPath.StartsWithSegments(forwardedPathBase, StringComparison.OrdinalIgnoreCase, out var pathBase, out var path);
            if (!isUnderForwardedPathBase)
            {
                pathBase = forwardedPathBase;
                path = fullPath;
            }

            var bodyControl = new BodyControlFeature
            {
                AllowSynchronousIO = caller?.Features.Get<PipelineEntryFeature>()?.AllowSynchronousIO ?? false
            };
            var requestBody = new InProcessRequestBodyStream(body, bodyControl, maxRequestBodySize);
            var requestFeature = new HttpRequestFeature
            {
                Protocol = HttpProtocol.Http11,
                Method = request.Method.Method,
                Scheme = uri.Scheme,
                PathBase = pathBase.Value ?? string.Empty,
                Path = path.Value ?? string.Empty,
                QueryString = uri.Query,
                RawTarget = GetRawTarget(uri, isUnderForwardedPathBase ? pathBase : PathString.Empty),
                Body = requestBody
            };
            requestFeature.Headers.Host = request.Headers.Host ?? uri.Authority;
            foreach (var (name, values) in request.Headers.Where(x => !string.Equals(x.Key, HeaderNames.Host, StringComparison.OrdinalIgnoreCase)))
            {
                requestFeature.Headers[name] = values.ToArray();
            }

            if (request.Content is not null)
            {
                foreach (var (name, values) in request.Content.Headers)
                {
                    requestFeature.Headers[name] = values.ToArray();
                }

                requestFeature.Headers.ContentLength = body.Length;
            }

            // Behind IIS out of process, the ASP.NET Core Module puts its pairing token on every request it forwards, and
            // UseIISIntegration refuses a request without it. The tool's request came in with the MCP request, so it carries
            // that token. Not the module's MS-ASPNETCORE-WINAUTHTOKEN: the middleware closes that handle once it has read it.
            if (caller is not null && caller.Request.Headers.TryGetValue(IisPairingTokenHeader, out var pairingToken))
            {
                requestFeature.Headers[IisPairingTokenHeader] = pairingToken;
            }

            var response = new InProcessResponse();
            var responseBody = new StreamResponseBodyFeature(new InProcessResponseBodyStream(response.Body, response.Feature, bodyControl));
            var lifetime = new RequestLifetimeFeature(cancellationToken);
            var features = new FeatureCollection();
            features.Set<IHttpRequestFeature>(requestFeature);
            features.Set<IHttpMaxRequestBodySizeFeature>(requestBody);
            features.Set<IHttpRequestBodyDetectionFeature>(new RequestBodyDetectionFeature(body.Length > 0));
            features.Set<IHttpBodyControlFeature>(bodyControl);
            features.Set<IHttpResponseFeature>(response.Feature);
            features.Set<IHttpResponseBodyFeature>(responseBody);
            features.Set<IHttpRequestLifetimeFeature>(lifetime);
            features.Set<IMcpToolRequestFeature>(new McpToolRequestFeature(McpToolCallName.Current));
            features.Set<IHttpConnectionFeature>(new HttpConnectionFeature
            {
                ConnectionId = caller?.Connection.Id ?? Guid.NewGuid().ToString("N"),
                RemoteIpAddress = caller?.Connection.RemoteIpAddress,
                RemotePort = caller?.Connection.RemotePort ?? 0,
                LocalIpAddress = caller?.Connection.LocalIpAddress,
                LocalPort = caller?.Connection.LocalPort ?? 0
            });

            // What the app keeps on the connection, as ASP.NET Core's Negotiate handler keeps the user's sign-in there. That
            // handler throws when there is none. A request that a message handler gave a Negotiate token signs in a
            // connection of its own: on the caller's, it would replace the caller's sign-in with its own.
            var isSigningIn = requestFeature.Headers.Authorization.ToString().StartsWith(nameof(AuthenticationSchemes.Negotiate), StringComparison.OrdinalIgnoreCase);
            var callerConnection = isSigningIn ? null : caller?.Features.Get<IConnectionItemsFeature>();
            features.Set(callerConnection ?? new DefaultConnectionContext());

            var tlsConnection = caller?.Features.Get<ITlsConnectionFeature>();
            if (tlsConnection is not null)
            {
                features.Set(tlsConnection);
            }

            return new InProcessExchange(features, response, responseBody, lifetime);
        }

        /// <summary>
        /// The request target a client sends for the URI, which the server reads as it arrives: the path and the query
        /// percent-encoded as the URI holds them, as <see cref="HttpClient"/> sends them, without the segments of the path
        /// base the request starts with.
        /// </summary>
        private static string GetRawTarget(Uri uri, PathString pathBase)
        {
            var path = uri.AbsolutePath;
            var pathBaseSegments = pathBase.Value?.Count(x => x == RouteTokens.PathSeparator) ?? 0;
            var pathStart = 0;
            for (var i = 0; i < pathBaseSegments && pathStart >= 0; i++)
            {
                pathStart = path.IndexOf(RouteTokens.PathSeparator, pathStart + 1);
            }

            return (pathStart < 0 ? string.Empty : path[pathStart..]) + uri.Query;
        }

        public HttpResponseMessage CreateResponseMessage(HttpRequestMessage request)
        {
            var message = new HttpResponseMessage((HttpStatusCode)Response.Feature.StatusCode)
            {
                RequestMessage = request,
                Version = HttpVersion.Version11,
                Content = new ByteArrayContent(Response.Body.ToArray())
            };
            if (!string.IsNullOrEmpty(Response.Feature.ReasonPhrase))
            {
                message.ReasonPhrase = Response.Feature.ReasonPhrase;
            }

            // The content measures its own length, which is what the app wrote whatever header it set.
            foreach (var (name, values) in Response.Feature.Headers.Where(x => !string.Equals(x.Key, HeaderNames.ContentLength, StringComparison.OrdinalIgnoreCase)))
            {
                if (!message.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values))
                {
                    message.Content.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
                }
            }

            return message;
        }

        public void Dispose()
        {
            Lifetime.Dispose();
        }
    }

    private sealed class InProcessResponse
    {
        public InProcessResponseFeature Feature { get; } = new();

        public MemoryStream Body { get; } = new();

        public bool IsAnsweredWithUnhandledException { get; private set; }

        /// <summary>
        /// Answers an exception thrown before the response started as Kestrel does: with the status a
        /// <see cref="BadHttpRequestException"/> carries, such as the 413 of a body over <c>[RequestSizeLimit]</c>, and
        /// with 500 otherwise.
        /// </summary>
        public void AnswerUnhandledException(Exception exception)
        {
            if (Feature.HasStarted)
            {
                return;
            }

            var badRequest = exception as BadHttpRequestException;
            Feature.AnswerUnhandledException(badRequest?.StatusCode ?? StatusCodes.Status500InternalServerError);
            Body.SetLength(0);
            IsAnsweredWithUnhandledException = true;
        }

        /// <summary>
        /// Gives an aborted request whose app had not started the response the status 499, as Kestrel gives the request of
        /// a client that went away, for its logs and metrics; no response reaches the caller.
        /// </summary>
        public void AnswerAbort()
        {
            Feature.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
    }

    private sealed class RequestBodyDetectionFeature : IHttpRequestBodyDetectionFeature
    {
        public RequestBodyDetectionFeature(bool canHaveBody)
        {
            CanHaveBody = canHaveBody;
        }

        public bool CanHaveBody { get; }
    }

    private sealed class BodyControlFeature : IHttpBodyControlFeature
    {
        public bool AllowSynchronousIO { get; set; }
    }

    /// <summary>
    /// Aborts the request when the tool call is canceled, as a server does when its client goes away, and records an
    /// abort by the app, which a server answers by dropping the connection.
    /// </summary>
    private sealed class RequestLifetimeFeature : IHttpRequestLifetimeFeature, IDisposable
    {
        private readonly CancellationTokenSource _aborted;

        public RequestLifetimeFeature(CancellationToken callCancellation)
        {
            _aborted = CancellationTokenSource.CreateLinkedTokenSource(callCancellation);
            RequestAborted = _aborted.Token;
        }

        public CancellationToken RequestAborted { get; set; }

        public bool IsAborted { get; private set; }

        /// <summary>
        /// Whether the request was aborted, by the app or because the tool call was canceled.
        /// </summary>
        public bool IsRequestAborted => _aborted.IsCancellationRequested;

        public void Abort()
        {
            IsAborted = true;
            _aborted.Cancel();
        }

        public void Dispose()
        {
            _aborted.Dispose();
        }
    }
}
