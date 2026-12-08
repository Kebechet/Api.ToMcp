using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DemoApi.IntegrationTests;

/// <summary>
/// The demo's tools in an app on Kestrel that signs its callers in through Windows, with ASP.NET Core's Negotiate handler.
/// The handler signs in a connection rather than a request, so each caller has a connection of its own, and keeps it.
/// <see cref="FakeWindows"/> stands in for Windows.
/// </summary>
public sealed class NegotiateTests
{
    private const string ToolName = "Products_GetAll";
    private const string ApiPath = "/api/products";
    private const string Anonymous = "nobody";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATool_OfAnEndpointWithoutSignIn_IsListedAndWorks(bool isNegotiateTheDefault)
    {
        await using var app = await StartAsync(isNegotiateTheDefault);
        using var caller = new Caller(app);

        Assert.Contains(ToolName, await caller.ListAsync());
        Assert.Equal(Anonymous, await caller.CallAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATool_OfAnEndpointWithSignIn_IsHiddenFromACallerWhoDidNot_AndGets401(bool isNegotiateTheDefault)
    {
        await using var app = await StartAsync(isNegotiateTheDefault, doesApiRequireSignIn: true);
        using var caller = new Caller(app);

        Assert.DoesNotContain(ToolName, await caller.ListAsync());
        Assert.Equal("HTTP 401: Unauthorized", await caller.CallAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATool_RunsAsTheUserWhoSignedInOnTheCallersConnection(bool isNegotiateTheDefault)
    {
        await using var app = await StartAsync(isNegotiateTheDefault, doesApiRequireSignIn: true);
        using var caller = new Caller(app);
        await caller.SignInAsync("ann");

        Assert.Contains(ToolName, await caller.ListAsync());
        Assert.Equal("ann", await caller.CallAsync());
    }

    /// <summary>
    /// The token is good for one use, and the handler answers another on a connection by ending its sign-in.
    /// </summary>
    [Fact]
    public async Task AToolsCall_ThatCarriesTheSignInItself_Works_AndLeavesTheCallerSignedIn()
    {
        await using var app = await StartAsync(doesApiRequireSignIn: true);
        using var caller = new Caller(app);
        await caller.SendAsync(HttpMethod.Get, ApiPath, token: FakeWindows.NtlmHello);

        Assert.Equal("ann", await caller.CallAsync(FakeWindows.NtlmToken("ann")));
        Assert.Equal("ann", await caller.CallAsync());
        Assert.Equal(HttpStatusCode.OK, (await caller.SendAsync(HttpMethod.Get, ApiPath)).Status);
    }

    [Fact]
    public async Task AList_ThatCarriesTheSignInItself_HasTheCallersTools_AndLeavesTheCallerSignedIn()
    {
        await using var app = await StartAsync(doesApiRequireSignIn: true);
        using var caller = new Caller(app);
        await caller.SendAsync(HttpMethod.Get, ApiPath, token: FakeWindows.NtlmHello);

        Assert.Contains(ToolName, await caller.ListAsync(FakeWindows.NtlmToken("ann")));
        Assert.Equal("ann", await caller.CallAsync());
    }

    /// <summary>
    /// As the template of a Windows authentication app has it: every request needs a sign-in, those to the MCP endpoint too.
    /// </summary>
    [Fact]
    public async Task AnAppThatRequiresSignInEverywhere_ServesItsToolsToWhoeverSignedIn()
    {
        await using var app = await StartAsync(configureAuthorization: options => options.FallbackPolicy = options.DefaultPolicy);
        using var caller = new Caller(app);

        var refused = await caller.SendAsync(HttpMethod.Post, "/mcp", Caller.ToolsList);
        await caller.SignInAsync("ann");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
        Assert.Contains(ToolName, await caller.ListAsync());
        Assert.Equal("ann", await caller.CallAsync());
    }

    [Fact]
    public async Task CallersAtOnce_AreEachTheirOwnUser()
    {
        await using var app = await StartAsync();
        string[] users = ["ann", "bob", "carl", Anonymous];

        var calls = await Task.WhenAll(users.Select(async user =>
        {
            using var caller = new Caller(app);
            if (user != Anonymous)
            {
                await caller.SignInAsync(user);
            }

            var results = new List<string>();
            for (var i = 0; i < 20; i++)
            {
                results.Add(await caller.CallAsync());
            }

            return (User: user, Results: results.Distinct().ToList());
        }));

        Assert.All(calls, x => Assert.Equal([x.User], x.Results));
    }

    /// <summary>
    /// Unlike NTLM's, a sign-in by Kerberos ends with its request unless the app keeps it for the connection.
    /// </summary>
    [Theory]
    [InlineData(false, "HTTP 401: Unauthorized")]
    [InlineData(true, "ann")]
    public async Task ATool_RunsAsTheUserWhoSignedInByKerberos_WhereTheAppKeepsTheSignIn(bool isKept, string expected)
    {
        await using var app = await StartAsync(
            doesApiRequireSignIn: true,
            configureNegotiate: options => options.PersistKerberosCredentials = isKept);
        using var caller = new Caller(app);

        Assert.Equal(expected, await caller.CallAsync(FakeWindows.KerberosToken("ann")));
    }

    /// <summary>
    /// As a message handler does that signs the tools' requests in as a service account. Were that sign-in kept on the
    /// caller's connection, the caller's own requests would run as the account.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AToolsRequest_ThatSignsInAsSomeoneElse_LeavesTheCallerSignedIn(bool isKept)
    {
        await using var app = await StartAsync(
            doesApiRequireSignIn: true,
            configureNegotiate: options => options.PersistKerberosCredentials = isKept,
            configureInvoker: invoker => invoker.AddHttpMessageHandler(() => new ServiceAccountHandler()));
        using var caller = new Caller(app);
        await caller.SignInAsync("ann");

        await caller.CallAsync();
        var afterCall = await caller.SendAsync(HttpMethod.Get, ApiPath);
        await caller.ListAsync();
        var afterList = await caller.SendAsync(HttpMethod.Get, ApiPath);

        Assert.Equal((HttpStatusCode.OK, "[\"ann\"]"), afterCall);
        Assert.Equal((HttpStatusCode.OK, "[\"ann\"]"), afterList);
    }

    /// <summary>
    /// An MCP client signs in only where it is asked to, which is at the MCP endpoint.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnMcpEndpointInAGroupThatRequiresSignIn_AsksTheClientToSignIn(bool isNegotiateTheDefault)
    {
        await using var app = await StartAsync(isNegotiateTheDefault, doesApiRequireSignIn: true, doesMcpRequireSignIn: true);
        using var caller = new Caller(app);

        var refused = await caller.SendAsync(HttpMethod.Post, "/mcp", Caller.ToolsList);
        var challenge = await caller.SendAsync(HttpMethod.Post, "/mcp", Caller.ToolsList, FakeWindows.NtlmHello);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.Status);
        Assert.Contains(ToolName, await caller.ListAsync(FakeWindows.NtlmToken("ann")));
        Assert.Equal("ann", await caller.CallAsync());
    }

    private static async Task<WebApplication> StartAsync(
        bool isNegotiateTheDefault = true,
        bool doesApiRequireSignIn = false,
        bool doesMcpRequireSignIn = false,
        Action<NegotiateOptions>? configureNegotiate = null,
        Action<AuthorizationOptions>? configureAuthorization = null,
        Action<IHttpClientBuilder>? configureInvoker = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(Program).Assembly);
        var authentication = isNegotiateTheDefault
            ? builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme)
            : builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        authentication.AddNegotiate(options =>
        {
            FakeWindows.StandInFor(options);
            configureNegotiate?.Invoke(options);
        });
        builder.Services.AddAuthorization(options => configureAuthorization?.Invoke(options));
        builder.Services.AddMcpTools(typeof(Program).Assembly, options => options.ArePropertyDescriptionsFromXmlDocs = false);
        configureInvoker?.Invoke(builder.Services.AddHttpClient(nameof(IMcpHttpInvoker)));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use((context, next) => context.Request.Path == ApiPath
            ? context.Response.WriteAsJsonAsync(new[] { context.User.Identity?.Name ?? Anonymous })
            : next(context));
        var signIn = new AuthorizeAttribute { AuthenticationSchemes = isNegotiateTheDefault ? null : NegotiateDefaults.AuthenticationScheme };
        var controllers = app.MapControllers();
        if (doesApiRequireSignIn)
        {
            controllers.RequireAuthorization(signIn);
        }

        IEndpointRouteBuilder mcp = doesMcpRequireSignIn ? app.MapGroup("").RequireAuthorization(signIn) : app;
        mcp.MapMcpEndpoint("mcp");
        await app.StartAsync();

        return app;
    }

    private sealed class ServiceAccountHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(NegotiateDefaults.AuthenticationScheme, FakeWindows.KerberosToken("service"));

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// A client with one connection, which it keeps.
    /// </summary>
    private sealed class Caller : IDisposable
    {
        public const string ToolsList = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}";
        private const string ToolsCall = $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"{ToolName}\",\"arguments\":{{}}}}}}";
        private const string EventData = "data: ";

        private readonly HttpClient _client;

        public Caller(WebApplication app)
        {
            _client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 1 }) { BaseAddress = new Uri(app.Urls.Single()) };
        }

        public async Task SignInAsync(string user)
        {
            var challenge = await SendAsync(HttpMethod.Get, ApiPath, token: FakeWindows.NtlmHello);
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.Status);
            var signedIn = await SendAsync(HttpMethod.Get, ApiPath, token: FakeWindows.NtlmToken(user));
            Assert.Equal(HttpStatusCode.OK, signedIn.Status);
        }

        public async Task<IReadOnlyList<string?>> ListAsync(string? token = null)
        {
            var result = await SendToMcpAsync(ToolsList, token);

            return result.GetProperty("tools").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        }

        /// <returns>The user the tool ran as, or the tool's error.</returns>
        public async Task<string> CallAsync(string? token = null)
        {
            var result = await SendToMcpAsync(ToolsCall, token);
            var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
            var isError = result.TryGetProperty("isError", out var error) && error.GetBoolean();

            return isError ? text : JsonSerializer.Deserialize<string[]>(text)!.Single();
        }

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, string? json = null, string? token = null)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Negotiate " + token);
            }

            if (json is not null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var response = await _client.SendAsync(request);

            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public void Dispose()
        {
            _client.Dispose();
        }

        private async Task<JsonElement> SendToMcpAsync(string json, string? token)
        {
            var response = await SendAsync(HttpMethod.Post, "/mcp", json, token);
            Assert.Equal(HttpStatusCode.OK, response.Status);
            var data = response.Body.Split('\n').Single(x => x.StartsWith(EventData, StringComparison.Ordinal))[EventData.Length..];

            return JsonDocument.Parse(data).RootElement.GetProperty("result");
        }
    }
}

/// <summary>
/// Stands in for Windows in the Negotiate handler, where the handler's own tests do: it implements the handler's internal
/// interfaces <c>INegotiateStateFactory</c> and <c>INegotiateState</c>. As Windows, it accepts each token once.
/// </summary>
internal class FakeWindows : DispatchProxy
{
    public const string NtlmHello = "hello";
    private const string Ntlm = "NTLM";
    private const string Kerberos = "Kerberos";
    private const int NoError = 0;
    private const int ClientError = 2;

    private ConcurrentDictionary<string, bool> _usedTokens = new();
    private string? _protocol;
    private string? _user;
    private bool _isDisposed;

    public static string NtlmToken(string user) => $"{Ntlm}:{user}:{Guid.NewGuid()}";

    public static string KerberosToken(string user) => $"{Kerberos}:{user}:{Guid.NewGuid()}";

    public static void StandInFor(NegotiateOptions options)
    {
        var stateFactory = typeof(NegotiateOptions).GetProperty("StateFactory", BindingFlags.Instance | BindingFlags.NonPublic)!;
        stateFactory.SetValue(options, Create(stateFactory.PropertyType, typeof(FakeWindows)));
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "CreateInstance":
                var state = Create(targetMethod.ReturnType, typeof(FakeWindows));
                ((FakeWindows)state)._usedTokens = _usedTokens;
                return state;

            case "GetOutgoingBlob":
                var isAccepted = Accept((string)args![0]!);
                args[1] = Enum.ToObject(targetMethod.GetParameters()[1].ParameterType.GetElementType()!, isAccepted ? NoError : ClientError);
                args[2] = isAccepted ? null : new InvalidOperationException("The token is not good.");
                return isAccepted && _user is null ? "challenge" : null;

            case "get_IsCompleted":
                return _user is not null;

            case "get_Protocol":
                return _protocol;

            case "GetIdentity":
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                return new GenericIdentity(_user!, _protocol!);

            case "Dispose":
                _isDisposed = true;
                return null;

            default:
                throw new NotSupportedException(targetMethod.Name);
        }
    }

    private bool Accept(string token)
    {
        if (token == NtlmHello)
        {
            _protocol = Ntlm;
            return true;
        }

        var parts = token.Split(':');
        var isExpected = parts[0] == Kerberos || _protocol == Ntlm;
        if (!isExpected || !_usedTokens.TryAdd(token, true))
        {
            return false;
        }

        _protocol = parts[0];
        _user = parts[1];
        return true;
    }
}
