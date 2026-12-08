using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Api.ToMcp.Abstractions.Scopes;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;

namespace Api.ToMcp.Generator.Tests;

/// <summary>
/// The tool list follows the access rules of the endpoints the tools call: a caller who may not use an endpoint does not
/// see its tool. See https://github.com/Kebechet/Api.ToMcp/issues/12.
/// </summary>
public sealed class ToolListAccessTests
{
    /// <summary>
    /// The last version of the protocol that has sessions.
    /// </summary>
    private const string StatefulProtocolVersion = "2025-11-25";

    private static readonly Dictionary<string, string> ApiKey = new() { [KeyHandler.HeaderName] = "key" };

    private static readonly string[] OpenTools =
    [
        "Admin_GetHealth",
        "MinimalEndpoints_Open",
        "MinimalEndpoints_Ping",
        "MinimalEndpoints_ReadItem",
        "OpenArchive_GetArchived",
        "Orders_GetCatalog",
        "Orders_GetWithAccessorPermission",
        "Orders_GetWithPermission"
    ];

    private static readonly string[] SignedInTools = ["Orders_GetMine"];

    private static readonly string[] AdminTools =
    [
        "Admin_GetUsers",
        "ClosedArchive_GetArchived",
        "MinimalEndpoints_Attribute",
        "MinimalEndpoints_DeleteItem",
        "MinimalEndpoints_Group",
        "Orders_GetReport",
        "Orders_GetWithEditPermission",
        "Orders_GetWithRequirement",
        "Orders_Purge"
    ];

    [Fact]
    public async Task AnAnonymousCaller_IsListedTheToolsOfOpenEndpoints()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        AssertTools(OpenTools, await app.ListAsync(ToolListAccessApp.Anonymous));
    }

    [Fact]
    public async Task ASignedInCaller_IsListedNoToolOfAnAdminOnlyEndpoint()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        AssertTools(OpenTools.Concat(SignedInTools), await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AnAdmin_IsListedTheToolsOfAdminOnlyEndpointsToo()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        AssertTools(OpenTools.Concat(SignedInTools).Concat(AdminTools), await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task EachCaller_OfTheSameApp_IsListedTheirOwnTools()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.DoesNotContain("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task ACallOfAToolTheListLeavesOut_IsRefusedByTheApi()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        var result = await app.CallAsync(ToolListAccessApp.Customer, "Orders_GetReport");

        Assert.True(result.IsError);
        Assert.Equal("HTTP 403: Forbidden", ((TextContentBlock)result.Content[0]).Text);
    }

    [Fact]
    public async Task APolicyOfAnotherScheme_IsCheckedAsThatScheme_SignsTheCallerIn()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        Assert.Contains("Orders_GetForSecondScheme", await app.ListAsync("Second ann"));
        Assert.DoesNotContain("Orders_GetForSecondScheme", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task APolicyOfASchemeTheToolsRequestCarriesNoCredentialsOf_HidesTheTool()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        var tools = await app.ListAsync(ToolListAccessApp.Admin, ApiKey);

        Assert.DoesNotContain("Orders_GetForKey", tools);
    }

    [Fact]
    public async Task AFallbackPolicy_HidesTheToolsOfEndpointsWithoutARule()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureAuthorization: options => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        Assert.DoesNotContain("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Anonymous));
        Assert.Contains("Admin_GetHealth", await app.ListAsync(ToolListAccessApp.Anonymous));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task RequireAuthorization_OnTheMappedControllers_HidesTheirTools()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureControllers: controllers => controllers.RequireAuthorization("Admins"));

        var tools = await app.ListAsync(ToolListAccessApp.Customer);

        Assert.DoesNotContain("Orders_GetCatalog", tools);
        Assert.Contains("Admin_GetHealth", tools);
        Assert.Contains("MinimalEndpoints_Open", tools);
    }

    [Fact]
    public async Task AGlobalAuthorizeFilter_HidesTheToolsOfTheControllers()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureMvc: options => options.Filters.Add(new AuthorizeFilter(new AuthorizationPolicyBuilder().RequireRole(ToolListAccessApp.AdminRole).Build())));

        var tools = await app.ListAsync(ToolListAccessApp.Customer);

        Assert.DoesNotContain("Orders_GetCatalog", tools);
        Assert.Contains("Admin_GetHealth", tools);
        Assert.Contains("MinimalEndpoints_Open", tools);
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AGlobalAuthorizeFilter_OfANamedPolicy_HidesTheToolsOfTheControllers()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options => options.Filters.Add(new AuthorizeFilter("Admins")));

        Assert.DoesNotContain("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGlobalAllowAnonymousFilter_LiftsAGlobalAuthorizeFilter_ButNoAttribute(bool isCreatedByMvc)
    {
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options =>
        {
            options.Filters.Add(new AuthorizeFilter("Admins"));
            options.Filters.Add(isCreatedByMvc ? new TypeFilterAttribute(typeof(AllowAnonymousFilter)) : new AllowAnonymousFilter());
        });

        var tools = await app.ListAsync(ToolListAccessApp.Customer);

        Assert.Contains("Orders_GetCatalog", tools);
        Assert.DoesNotContain("Orders_GetReport", tools);
    }

    [Fact]
    public async Task APolicyThatFailsWithAnException_HidesItsToolOnly()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.DoesNotContain("Orders_GetThrowing", tools);
        Assert.Contains("Orders_GetReport", tools);
        Assert.Contains(logs, x => x.Contains("Orders_GetThrowing"));
    }

    [Fact]
    public async Task AUserAMiddlewareCompletes_IsTheUserTheListIsMadeFor()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            context.User.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Role, ToolListAccessApp.AdminRole)], "Middleware"));
            return next(context);
        }));

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AHandler_SeesWhatAMiddlewareLeftInTheRequestsItemsAndServices()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services =>
            {
                services.AddScoped<RequestTenant>();
                services.AddScoped<IAuthorizationHandler, TenantHandler>();
            },
            configurePipeline: app => app.Use((context, next) =>
            {
                context.Items[TenantHandler.ItemName] = true;
                context.RequestServices.GetRequiredService<RequestTenant>().IsKnown = true;
                return next(context);
            }),
            configureAuthorization: options => options.AddPolicy("Admins", policy => policy.AddRequirements(new TenantRequirement())));

        Assert.Contains("Orders_Purge", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AHandler_SeesTheToolsOwnRequest()
    {
        var requests = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddSingleton<IStartupFilter, PathBaseFilter>(),
            configureAuthorization: options => options.AddPolicy("Admins", policy => policy.RequireAssertion(context =>
            {
                var request = ((HttpContext)context.Resource!).Request;
                var toolName = request.HttpContext.Features.Get<IMcpToolRequestFeature>()?.ToolName;
                requests.Add($"{request.Method} {request.PathBase}{request.Path.Value} {toolName} {request.Headers.Authorization} {request.HttpContext.IsMcpToolListing()}");
                return true;
            })));

        await using var client = await app.ConnectAsync(ToolListAccessApp.Customer, path: "/base/mcp");
        await client.ListToolsAsync();

        Assert.Contains("DELETE /base/api/orders/{id}/mcp-tool-list Orders_Purge Bearer carl True", requests);
        Assert.Contains("GET /base/minimal/admin/mcp-tool-list MinimalEndpoints_Group Bearer carl True", requests);
    }

    [Fact]
    public async Task TheList_LeavesTheMcpRequestAsItWas()
    {
        (bool IsTheSame, string? Endpoint, string? User, string? Path)? afterwards = null;
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use(async (context, next) =>
        {
            var endpoint = context.GetEndpoint()?.DisplayName;
            await next(context);
            if (context.Request.Method == HttpMethods.Post)
            {
                var accessor = context.RequestServices.GetRequiredService<IHttpContextAccessor>();
                var isTheSame = ReferenceEquals(accessor.HttpContext, context) && context.GetEndpoint()?.DisplayName == endpoint;
                afterwards = (isTheSame, context.GetEndpoint()?.DisplayName, context.User.Identity?.Name, context.Request.Path);
            }
        }));

        await app.ListAsync("Second ann");

        Assert.NotNull(afterwards);
        Assert.True(afterwards.Value.IsTheSame);
        Assert.Null(afterwards.Value.User);
        Assert.Equal("/mcp", afterwards.Value.Path);
    }

    /// <summary>
    /// A session that keeps its first request's execution context calls a tool without the caller's credentials, so the
    /// list shows what a caller without any may use.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheList_FollowsTheCaller_InAStatefulSession(bool keepsTheFirstRequestsExecutionContext)
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.Configure<HttpServerTransportOptions>(options =>
        {
            options.SessionMode = HttpServerSessionMode.Stateful;
#pragma warning disable MCP9006 // The obsolete option is what the test is about.
            options.PerSessionExecutionContext = keepsTheFirstRequestsExecutionContext;
#pragma warning restore MCP9006
        }));
        await using var customer = await app.ConnectAsync(ToolListAccessApp.Customer, protocolVersion: StatefulProtocolVersion);
        await using var admin = await app.ConnectAsync(ToolListAccessApp.Admin, protocolVersion: StatefulProtocolVersion);

        var customerTools = (await customer.ListToolsAsync()).Select(x => x.Name).ToList();
        var adminTools = (await admin.ListToolsAsync()).Select(x => x.Name).ToList();

        Assert.NotNull(customer.SessionId);
        AssertTools(keepsTheFirstRequestsExecutionContext ? OpenTools : OpenTools.Concat(SignedInTools), customerTools);
        AssertTools(keepsTheFirstRequestsExecutionContext ? OpenTools : OpenTools.Concat(SignedInTools).Concat(AdminTools), adminTools);
    }

    [Fact]
    public async Task TheList_SendsTheAppOneRequest_ForEachTool()
    {
        var requests = new ConcurrentQueue<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddMcpTools(ToolListAccessApp.OldToolAssembly),
            configurePipeline: app => app.Use(async (context, next) =>
            {
                if (context.IsMcpToolRequest())
                {
                    var toolName = context.Features.Get<IMcpToolRequestFeature>()?.ToolName;
                    requests.Enqueue($"{context.Request.Method} {context.Request.Path.Value} {toolName} {context.User.Identity?.Name} listing: {context.IsMcpToolListing()}");
                }

                await next(context);
            }));

        await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Single(requests, "DELETE /api/orders/{id}/mcp-tool-list Orders_Purge ann listing: True");
        Assert.Single(requests, "GET /api/orders/mcp-tool-list Orders_GetCatalog ann listing: True");
        Assert.Single(requests, "GET /minimal/admin/mcp-tool-list MinimalEndpoints_Group ann listing: True");
        Assert.Equal(requests.Count, requests.Distinct().Count());
    }

    [Fact]
    public async Task ACall_IsNoListing()
    {
        var isListing = new ConcurrentQueue<bool>();
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            if (context.Features.Get<IMcpToolRequestFeature>()?.ToolName == "Orders_GetCatalog")
            {
                isListing.Enqueue(context.IsMcpToolListing());
            }

            return next(context);
        }));

        await app.CallAsync(ToolListAccessApp.Admin, "Orders_GetCatalog");

        Assert.Equal([false], isListing);
    }

    [Fact]
    public async Task TheList_RunsNoEndpoint()
    {
        var actions = new ConcurrentQueue<string?>();
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options => options.Filters.Add(new NotingActionFilter(actions)));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);
        Assert.Contains("Orders_Purge", tools);
        Assert.Empty(actions);

        await app.CallAsync(ToolListAccessApp.Admin, "Orders_GetCatalog");
        Assert.Single(actions);
    }

    [Fact]
    public async Task AnAppThatRoutesTheListsRequestItself_RunsNoEndpoint()
    {
        var actions = new ConcurrentQueue<string?>();
        var rewritingFilter = new RewritingFilter();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddSingleton<IStartupFilter>(rewritingFilter),
            configureMvc: options => options.Filters.Add(new NotingActionFilter(actions)));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.DoesNotContain("Orders_GetMine", tools);
        Assert.Contains("Orders_GetReport", tools);
        Assert.Equal(1, rewritingFilter.Count);
        Assert.Empty(actions);
    }

    [Fact]
    public async Task TheList_IsNotCountedAmongTheAppsRequests()
    {
        var logs = new ConcurrentQueue<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddLogging(x => x
            .SetMinimumLevel(LogLevel.Information)
            .AddFilter("Microsoft.AspNetCore", LogLevel.Information)
            .AddProvider(new CategoryLoggerProvider(["Microsoft.AspNetCore.Hosting.Diagnostics", "Api.ToMcp.Runtime.Services.InProcessApiPipeline"], logs))));

        await app.ListAsync(ToolListAccessApp.Customer);
        Assert.Contains(logs, x => x.Contains("/mcp"));
        Assert.DoesNotContain(logs, x => x.Contains("/api/"));

        await app.CallAsync(ToolListAccessApp.Customer, "Orders_GetCatalog");
        Assert.Contains(logs, x => x.Contains("Request finished") && x.Contains("/api/orders"));
        Assert.Contains(logs, x => x.Contains("Served the tool's API request") && x.Contains("/api/orders"));
    }

    /// <summary>
    /// What one tool's rules leave behind must not decide another's.
    /// </summary>
    [Fact]
    public async Task AFilterThatKeepsWhatItSawInTheRequestsServices_SeesEachToolsRequestAlone()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddScoped<RequestTenant>(),
            configureMvc: options => options.Filters.Add<KeepingFilter>());

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Equal(["Orders_GetCatalog"], tools.Where(x => x.StartsWith("Admin_") || x.StartsWith("Orders_")));
    }

    [Fact]
    public async Task AFilterThatAddsToTheUser_AddsToTheUserOfItsToolOnly()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options => options.Filters.Add(new PromotingFilter()));

        AssertTools(OpenTools.Concat(SignedInTools), await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task ASchemeThatSkipsEndpointsOpenToAnonymousCallers_SignsTheCallerInAtTheOthers()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services
            .AddAuthentication("Skipping")
            .AddScheme<AuthenticationSchemeOptions, SkippingTokenHandler>("Skipping", null));

        AssertTools(OpenTools.Concat(SignedInTools).Concat(AdminTools), await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task ARoleAMiddlewareAddsBehindAuthorization_OpensNoTool()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureEndOfPipeline: app => app.Use((context, next) =>
        {
            context.User.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Role, ToolListAccessApp.AdminRole)], "Middleware"));
            return next(context);
        }));

        AssertTools(OpenTools.Concat(SignedInTools), await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task TheTimeLimitOfACall_IsThatOfEachTool()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddHttpClient(nameof(IMcpHttpInvoker)).ConfigureHttpClient(client => client.Timeout = TimeSpan.FromMilliseconds(500)),
            configurePipeline: app => app.Use(async (context, next) =>
            {
                if (context.IsMcpToolListing())
                {
                    var isSlow = context.Features.Get<IMcpToolRequestFeature>()?.ToolName == "Orders_GetMine";
                    await Task.Delay(TimeSpan.FromMilliseconds(isSlow ? 5000 : 50), context.RequestAborted);
                }

                await next(context);
            }));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        AssertTools(OpenTools.Concat(SignedInTools).Concat(AdminTools).Except(["Orders_GetMine"]), tools);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("method")]
    [InlineData("metadata")]
    [InlineData("pattern")]
    public async Task AMiddlewareThatRefusesTheCallerAnEndpoint_HidesItsTool(string rule)
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureAuthorization: options => options.AddPolicy("Admins", policy => policy.RequireAuthenticatedUser()),
            configurePipeline: app => app.Use((context, next) =>
            {
                var endpoint = context.GetEndpoint();
                var isRefused = rule switch
                {
                    "path" => context.Request.Path.StartsWithSegments("/api/orders") && context.Request.Path.Value!.Contains("{id}"),
                    "method" => context.Request.Method == HttpMethods.Delete,
                    "metadata" => endpoint?.Metadata.GetOrderedMetadata<AuthorizeAttribute>().Any(x => x.Policy == "Admins") == true,
                    _ => (endpoint as RouteEndpoint)?.RoutePattern.RawText == "api/orders/{id:int}"
                };
                if (isRefused && context.IsMcpToolRequest())
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                return next(context);
            }));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.DoesNotContain("Orders_Purge", tools);
        Assert.Contains("Orders_GetReport", tools);
    }

    [Fact]
    public async Task AMessageHandlerThatFails_HidesTheToolsOfEndpoints_AndAWarningSaysWhy()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services =>
        {
            services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs)));
            services.AddMcpTools(ToolListAccessApp.OldToolAssembly);
            services.AddHttpClient(nameof(IMcpHttpInvoker)).AddHttpMessageHandler(() => new FailingMessageHandler());
        });

        Assert.Equal(["by_hand_in_the_old_assembly"], await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Contains(logs, x => x.Contains("Orders_GetCatalog") && x.Contains("not listed"));
    }

    [Fact]
    public async Task AMiddlewareThatRefusesTheCaller_HidesTheToolsItRefuses()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))),
            configurePipeline: app => app.Use((context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/api") && !context.User.IsInRole(ToolListAccessApp.AdminRole))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                return next(context);
            }));

        Assert.All(await app.ListAsync(ToolListAccessApp.Customer), x => Assert.StartsWith("MinimalEndpoints_", x));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.DoesNotContain(logs, x => x.Contains("Orders_GetCatalog"));
    }

    [Fact]
    public async Task AMiddlewareThatRedirectsTheCallerElsewhere_HidesTheToolsItRefuses()
    {
        var logs = new List<string>();
        var signInRequests = 0;
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))),
            configurePipeline: app => app.Use((context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/sign-in"))
                {
                    Interlocked.Increment(ref signInRequests);
                }

                if (context.Request.Path.StartsWithSegments("/api") && !context.User.IsInRole(ToolListAccessApp.AdminRole))
                {
                    context.Response.Redirect("/sign-in");
                    return Task.CompletedTask;
                }

                return next(context);
            }));

        Assert.All(await app.ListAsync(ToolListAccessApp.Customer), x => Assert.StartsWith("MinimalEndpoints_", x));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Equal(0, signInRequests);
        Assert.DoesNotContain(logs, x => x.Contains("Orders_GetCatalog"));
    }

    /// <summary>
    /// Neither what the cache holds of other requests nor what the list's requests leave in it may change an answer.
    /// </summary>
    [Fact]
    public async Task AnOutputCacheThatKeepsEveryAnswer_KeepsNoneOfTheLists()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddOutputCache(options => options.AddBasePolicy(new KeepingCachePolicy())),
            configurePipeline: app => app.UseOutputCache());

        var first = await app.ListAsync(ToolListAccessApp.Anonymous);
        var second = await app.ListAsync(ToolListAccessApp.Anonymous);

        AssertTools(OpenTools, first);
        AssertTools(OpenTools, second);
    }

    /// <summary>
    /// The answer to the list's request must not become the page's, which the app's cache may keep for everyone.
    /// </summary>
    [Fact]
    public async Task APageTheAppRoutesTheListsRequestTo_IsNotAnsweredForIt()
    {
        var statusCodes = new ConcurrentQueue<int>();
        var rewritingFilter = new RewritingFilter();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddSingleton<IStartupFilter>(rewritingFilter),
            configurePipeline: app => app.Use(async (context, next) =>
            {
                await next(context);
                if (context.Request.Path == "/api/orders")
                {
                    statusCodes.Enqueue(context.Response.StatusCode);
                }
            }));

        await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Equal([StatusCodes.Status403Forbidden], statusCodes);
    }

    /// <summary>
    /// MVC's routing of old goes by the path alone, so it would run an action the path of the list's request leads to.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAppOnMvcsOldRouting_IsSentNoRequest_AndAWarningSaysWhy(bool hasInvokerOfItsOwn)
    {
        var logs = new List<string>();
        var requests = 0;
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services =>
            {
                services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs)));
                if (hasInvokerOfItsOwn)
                {
                    services.AddSingleton<IMcpHttpInvoker, ElsewhereInvoker>();
                }
            },
            configureMvc: options => options.EnableEndpointRouting = false,
            configurePipeline: app => app.Use((context, next) =>
            {
                requests += context.IsMcpToolRequest() ? 1 : 0;
                return next(context);
            }));

        Assert.Empty(await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Equal(0, requests);
        Assert.Contains(logs, x => x.Contains("Orders_GetCatalog") && x.Contains("EnableEndpointRouting"));
    }

    [Fact]
    public async Task AnExceptionHandler_CanTellTheListsRequests()
    {
        var isListing = new ConcurrentQueue<bool>();
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.UseExceptionHandler(x => x.Run(context =>
        {
            isListing.Enqueue(context.IsMcpToolListing());
            return Task.CompletedTask;
        })));

        await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Equal([true], isListing);
    }

    [Fact]
    public async Task AToolTheAppShowsAnErrorPageFor_IsWarnedOf()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))),
            configurePipeline: app => app.UseExceptionHandler("/api/orders"));

        Assert.DoesNotContain("Orders_GetThrowing", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Contains(logs, x => x.Contains("Orders_GetThrowing") && x.Contains("not listed") && x.Contains("500"));
    }

    [Fact]
    public async Task AToolTheAppFailsToCheck_IsWarnedOfOnce()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))));

        await app.ListAsync(ToolListAccessApp.Admin);
        await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Single(logs, x => x.Contains("Orders_GetThrowing") && x.Contains("not listed"));
    }

    [Fact]
    public async Task AMiddlewareThatRedirectsEveryRequestToItsOwnPath_HidesNoTool()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            if (context.IsMcpToolRequest() && !context.Request.Path.Value!.EndsWith('/'))
            {
                context.Response.Redirect(context.Request.Path.Value.ToUpperInvariant() + "/");
                return Task.CompletedTask;
            }

            return next(context);
        }));

        AssertTools(OpenTools.Concat(SignedInTools), await app.ListAsync(ToolListAccessApp.Customer));
    }

    /// <summary>
    /// The call becomes a GET, which is not what the tool is for.
    /// </summary>
    [Fact]
    public async Task AMiddlewareThatRedirectsACallToAnotherMethod_HidesItsTool()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            if (context.Request.Method == HttpMethods.Delete && context.IsMcpToolListing())
            {
                context.Response.StatusCode = StatusCodes.Status303SeeOther;
                context.Response.Headers.Location = context.Request.Path.ToUriComponent() + "/";
                return Task.CompletedTask;
            }

            return next(context);
        }));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.DoesNotContain("Orders_Purge", tools);
        Assert.Contains("Orders_GetReport", tools);
    }

    [Fact]
    public async Task AMiddlewareThatFails_HidesTheTools_AndAWarningSaysWhy()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))),
            configurePipeline: app => app.Use((context, next) => context.IsMcpToolRequest() ? throw new InvalidOperationException("The middleware failed.") : next(context)));

        Assert.Empty(await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Contains(logs, x => x.Contains("not listed") && x.Contains("500") && x.Contains("Orders_GetCatalog"));
    }

    [Fact]
    public async Task AUserAMiddlewareBlocks_IsListedWhatAnAnonymousCallerIs()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
            return next(context);
        }));

        AssertTools(OpenTools, await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AUserOnlyTheMcpRequestIsSignedInAs_IsListedWhatAnAnonymousCallerIs()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddAuthentication(KeyHandler.SchemeName));

        var tools = await app.ListAsync(ToolListAccessApp.Anonymous, ApiKey);

        AssertTools(OpenTools, tools);
    }

    [Fact]
    public async Task CredentialsTheInvokersClientAdds_AreTheOnesTheListIsMadeFor()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services
            .AddHttpClient(nameof(IMcpHttpInvoker))
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("Authorization", ToolListAccessApp.Admin)));

        var tools = await app.ListAsync(ToolListAccessApp.Anonymous);
        var report = await app.CallAsync(ToolListAccessApp.Anonymous, "Orders_GetReport");

        Assert.NotEqual(true, report.IsError);
        Assert.Contains("Orders_GetReport", tools);
    }

    [Fact]
    public async Task ASchemeThatPreparesEachRequest_SignsTheCallerIn()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, PreparedTokenHandler>("Prepared", null),
            configureAuthorization: options => options.AddPolicy("Admins", policy => policy.AddAuthenticationSchemes("Prepared").RequireRole(ToolListAccessApp.AdminRole)));

        Assert.Contains("Orders_Purge", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.DoesNotContain("Orders_Purge", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AFallbackPolicyOfAnotherScheme_SignsTheCallerIn_OnlyWhereItApplies()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureAuthorization: options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder(SecondTokenHandler.SchemeName).RequireAuthenticatedUser().Build());

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.Contains("Orders_GetReport", tools);
        Assert.DoesNotContain("Orders_GetCatalog", tools);
        Assert.Contains("Orders_GetCatalog", await app.ListAsync("Second ann"));
    }

    [Fact]
    public async Task AHandlerThatRefusesEveryRule_LeavesOpenToolsListed()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddSingleton<IAuthorizationHandler, RefusingHandler>());

        Assert.Equal(["Admin_GetHealth", "MinimalEndpoints_Open", "MinimalEndpoints_Ping", "MinimalEndpoints_ReadItem", "OpenArchive_GetArchived", "Orders_GetCatalog"], (await app.ListAsync(ToolListAccessApp.Admin)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheUserOneRuleSignsIn_IsNotTheUserOfTheNext()
    {
        await using var app = await ToolListAccessApp.StartAsync();

        var tools = await app.ListAsync("Second ann:admin");

        Assert.Contains("Orders_GetForSecondScheme", tools);
        Assert.DoesNotContain("Orders_GetReport", tools);
    }

    [Fact]
    public async Task ARateLimiter_TakesTheListForPartOfItsMcpRequest()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddRateLimiter(options =>
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetConcurrencyLimiter("all", _ => new ConcurrencyLimiterOptions { PermitLimit = 1 }))),
            configurePipeline: app => app.UseRateLimiter());

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Theory]
    [InlineData(typeof(AdminOnlyFilter))]
    [InlineData(typeof(AsyncAdminOnlyFilter))]
    public async Task AnAuthorizationFilterOfTheAppsOwn_HidesTheToolsOfTheControllers(Type filterType)
    {
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options => options.Filters.Add(filterType));

        var tools = await app.ListAsync(ToolListAccessApp.Customer);

        Assert.DoesNotContain("Orders_GetCatalog", tools);
        Assert.DoesNotContain("Admin_GetHealth", tools);
        Assert.Contains("MinimalEndpoints_Open", tools);
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AToolTheAppWraps_FollowsItsEndpointStill()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.Configure<HttpServerTransportOptions>(options =>
            options.ConfigureSessionOptions = (_, server, _) =>
            {
                var report = server.ToolCollection!["Orders_GetReport"];
                server.ToolCollection.Remove(report);
                server.ToolCollection.Add(new BareTool(report));
                return Task.CompletedTask;
            }));

        Assert.DoesNotContain("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AToolOfAGeneratorThatNamesNothingOfIt_IsNotListed()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddMcpTools(ToolListAccessApp.OldToolAssembly));

        var tools = await app.ListAsync(ToolListAccessApp.Admin);

        Assert.DoesNotContain("Old_Get", tools);
        Assert.Contains("by_hand_in_the_old_assembly", tools);
    }

    [Fact]
    public async Task ARuleThatReadsTheRoute_HidesTheTool_FromACallerItRefuses()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureAuthorization: options => options.AddPolicy("Admins", policy => policy.RequireAssertion(context =>
        {
            var routeValues = ((HttpContext)context.Resource!).Request.RouteValues;
            return routeValues["action"] is not null && routeValues["id"] is null && context.User.IsInRole(ToolListAccessApp.AdminRole);
        })));

        Assert.DoesNotContain("Orders_Purge", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_Purge", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task ARuleOfTheArguments_MayLetTheCallerSeeItsTool_ButNotCallIt()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddSingleton<IAuthorizationHandler, ListedOwnerHandler>());

        var tools = await app.ListAsync(ToolListAccessApp.Customer);
        var owned = await app.CallAsync(ToolListAccessApp.Customer, "Orders_GetOwned", new Dictionary<string, object?> { ["id"] = 1 });
        var foreign = await app.CallAsync(ToolListAccessApp.Customer, "Orders_GetOwned", new Dictionary<string, object?> { ["id"] = 2 });

        Assert.Contains("Orders_GetOwned", tools);
        Assert.DoesNotContain("Orders_GetOwnedByAdmin", tools);
        Assert.NotEqual(true, owned.IsError);
        Assert.Equal("HTTP 403: Forbidden", ((TextContentBlock)foreign.Content[0]).Text);
    }

    [Fact]
    public async Task AnEndpointServedTwice_IsListed_WhenBothLetTheCallerIn()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app =>
            app.MapGet("/minimal/open", () => "open").RequireHost("admin.example.com").RequireAuthorization("Admins"));

        Assert.DoesNotContain("MinimalEndpoints_Open", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("MinimalEndpoints_Open", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AnEndpointTheAppAddsWhileItRuns_IsFound()
    {
        var dataSource = new ChangingDataSource();
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => ((IEndpointRouteBuilder)app).DataSources.Add(dataSource), mapsTheApi: false);

        Assert.Empty(await app.ListAsync(ToolListAccessApp.Customer));

        dataSource.Add(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/minimal/open"), order: 0, EndpointMetadataCollection.Empty, displayName: null));

        Assert.Equal(["MinimalEndpoints_Open"], await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task ASchemeTheMcpRequestSignedInWith_OpensNoTool_WhoseRequestCarriesNoneOfItsCredentials()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use(async (context, next) =>
        {
            await context.AuthenticateAsync(KeyHandler.SchemeName);
            await next(context);
        }));

        Assert.DoesNotContain("Orders_GetForKey", await app.ListAsync(ToolListAccessApp.Customer, ApiKey));
    }

    [Fact]
    public async Task TheList_LeavesTheSchemesOfTheMcpRequestAsTheyWere()
    {
        var isSignedIn = false;
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use(async (context, next) =>
        {
            await next(context);
            var result = await context.AuthenticateAsync(KeyHandler.SchemeName);
            isSignedIn = result.Succeeded;
        }));
        await using var client = await app.ConnectAsync(ToolListAccessApp.Customer, ApiKey);

        await client.ListToolsAsync();

        Assert.True(isSignedIn);
    }

    [Fact]
    public async Task ASchemeChosenByThePath_SignsTheCallerIn_AsItDoesAtTheEndpoint()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services
            .AddAuthentication("ByPath")
            .AddPolicyScheme("ByPath", null, options => options.ForwardDefaultSelector = context =>
                context.Request.Path.StartsWithSegments("/api") ? UserTokenHandler.SchemeName : SecondTokenHandler.SchemeName));

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.DoesNotContain("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AUserAMiddlewareSignsIn_NextToTheAnonymousOne_IsTheUserTheListIsMadeFor()
    {
        await using var app = await ToolListAccessApp.StartAsync(configurePipeline: app => app.Use((context, next) =>
        {
            context.User.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Role, ToolListAccessApp.AdminRole)], "Middleware"));
            return next(context);
        }));

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Anonymous));
    }

    [Fact]
    public async Task AListAFilterOfTheAppsKeeps_IsStillMadeForEachCaller()
    {
        ListToolsResult? kept = null;
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddMcpServer().WithRequestFilters(filters =>
            filters.AddListToolsFilter(next => async (context, cancellationToken) => kept ??= await next(context, cancellationToken))));

        Assert.DoesNotContain("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AListTheAppPutsTogether_KeepsWhatElseItSays()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddMcpServer().WithRequestFilters(filters =>
            filters.AddListToolsFilter(next => async (context, cancellationToken) =>
            {
                var result = await next(context, cancellationToken);
                result.NextCursor = "next";
                result.Meta = new JsonObject { ["key"] = "value" };
                result.TimeToLive = TimeSpan.FromMinutes(1);
                return result;
            })));
        await using var client = await app.ConnectAsync(ToolListAccessApp.Customer);

        var result = await client.ListToolsAsync(new ListToolsRequestParams());

        Assert.Equal("next", result.NextCursor);
        Assert.Equal("value", result.Meta?["key"]?.GetValue<string>());
        Assert.Equal(TimeSpan.FromMinutes(1), result.TimeToLive);
    }

    [Fact]
    public async Task AToolTheAppRenames_FollowsItsEndpointStill()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.Configure<HttpServerTransportOptions>(options =>
            options.ConfigureSessionOptions = (_, server, _) =>
            {
                var report = server.ToolCollection!["Orders_GetReport"];
                server.ToolCollection.Remove(report);
                server.ToolCollection.Add(new RenamedTool(report, "report"));
                return Task.CompletedTask;
            }));

        Assert.DoesNotContain("report", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("report", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Theory]
    [InlineData(typeof(AdminFilter))]
    [InlineData(typeof(AuthorizeFilter), "Admins")]
    public async Task AnAuthorizeFilterMvcCreates_HidesTheToolsOfTheControllers(Type filterType, params object[] arguments)
    {
        await using var app = await ToolListAccessApp.StartAsync(configureMvc: options => options.Filters.Add(new TypeFilterAttribute(filterType) { Arguments = arguments }));

        Assert.DoesNotContain("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AnAuthorizeFilterOfTheAppsServices_HidesTheToolsOfTheControllers()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddScoped<AdminFilter>(),
            configureMvc: options => options.Filters.AddService<AdminFilter>());

        Assert.DoesNotContain("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Customer));
        Assert.Contains("Orders_GetCatalog", await app.ListAsync(ToolListAccessApp.Admin));
    }

    [Fact]
    public async Task AnAuthorizeFilter_ChecksTheRulesItChecksAtACall()
    {
        var resources = new ConcurrentBag<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureMvc: options => options.Filters.Add(new AuthorizeFilter(Recorded("filter").Build())),
            configureAuthorization: options => options.AddPolicy("Admins", Recorded("policy").Build()),
            configureControllers: controllers => controllers.RequireAuthorization(Recorded("convention").Build()));

        await app.ListAsync(ToolListAccessApp.Customer);
        var atTheList = resources.Distinct().Order(StringComparer.Ordinal).ToList();
        resources.Clear();
        await app.CallAsync(ToolListAccessApp.Customer, "Orders_Purge", new Dictionary<string, object?> { ["id"] = 1 });
        var atTheCall = resources.Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["convention at the endpoint", "filter in MVC", "policy at the endpoint", "policy in MVC"], atTheCall);
        Assert.Equal(atTheCall, atTheList);

        AuthorizationPolicyBuilder Recorded(string rule)
        {
            return new AuthorizationPolicyBuilder().RequireAssertion(context =>
            {
                resources.Add(context.Resource is AuthorizationFilterContext ? $"{rule} in MVC" : $"{rule} at the endpoint");
                return true;
            });
        }
    }

    [Fact]
    public async Task AHandler_SeesTheRouteValuesEveryRequestToTheActionHas()
    {
        var actions = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureAuthorization: options => options.AddPolicy("Admins", policy => policy.RequireAssertion(context =>
        {
            var routeValues = ((HttpContext)context.Resource!).Request.RouteValues;
            actions.Add($"{routeValues["controller"]}.{routeValues["action"]}");
            return true;
        })));

        await app.ListAsync(ToolListAccessApp.Customer);

        Assert.Contains("Orders.Purge", actions);
    }

    [Fact]
    public async Task AListOneCallerIsGiven_IsNeverCachedForEveryCaller()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddMcpServer().WithRequestFilters(filters =>
            filters.AddListToolsFilter(next => async (context, cancellationToken) =>
            {
                var result = await next(context, cancellationToken);
                result.CacheScope = CacheScope.Public;
                return result;
            })));
        await using var client = await app.ConnectAsync(ToolListAccessApp.Admin);

        var result = await client.ListToolsAsync(new ListToolsRequestParams());

        Assert.Equal(CacheScope.Private, result.CacheScope);
    }

    [Fact]
    public async Task AHandWrittenTool_IsListedForEveryCaller()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddSingleton(McpServerTool.Create(() => "hand-written", new McpServerToolCreateOptions { Name = "by_hand" })));

        Assert.Contains("by_hand", await app.ListAsync(ToolListAccessApp.Anonymous));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AToolOfAnOlderGenerator_WhichNamesNoEndpoint_IsNotListed(bool hasInvokerOfItsOwn)
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services =>
        {
            services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs)));
            services.AddSingleton(McpServerTool.Create(OldTool, new McpServerToolCreateOptions { Name = "old" }));
            if (hasInvokerOfItsOwn)
            {
                services.AddSingleton<IMcpHttpInvoker, ElsewhereInvoker>();
            }
        });

        Assert.DoesNotContain("old", await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Contains(logs, x => x.Contains("old") && x.Contains("Rebuild"));
    }

    [Fact]
    public async Task AToolOfAnEndpointTheAppDoesNotServe_IsNotListed_AndAWarningSaysWhy()
    {
        var logs = new List<string>();
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddLogging(x => x.AddProvider(new WarningLoggerProvider(logs))),
            mapsTheApi: false);

        Assert.Empty(await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Empty(await app.ListAsync(ToolListAccessApp.Admin));
        Assert.Single(logs, x => x.Contains("Orders_GetCatalog") && x.Contains("GET /api/orders"));
    }

    [Fact]
    public async Task AnInvokerOfTheAppsOwn_MayCallAnApiElsewhere_SoAToolWithoutAnEndpointHereStaysListed()
    {
        await using var app = await ToolListAccessApp.StartAsync(
            configureServices: services => services.AddSingleton<IMcpHttpInvoker, ElsewhereInvoker>(),
            mapsTheApi: false);

        Assert.Contains("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
    }

    [Fact]
    public async Task AnInvokerOfTheAppsOwn_ChangesNothingForAToolWithAnEndpointHere()
    {
        await using var app = await ToolListAccessApp.StartAsync(configureServices: services => services.AddSingleton<IMcpHttpInvoker, ElsewhereInvoker>());

        Assert.DoesNotContain("Orders_GetReport", await app.ListAsync(ToolListAccessApp.Customer));
    }

    private static void AssertTools(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [McpRequiredScope(McpScope.Read)]
    private static string OldTool() => "old";

    /// <summary>
    /// Shows a caller the tools of records they may own; which those are, <see cref="OwnerHandler"/> decides at a call.
    /// </summary>
    private sealed class ListedOwnerHandler : AuthorizationHandler<OwnerRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnerRequirement requirement)
        {
            if (((HttpContext)context.Resource!).IsMcpToolListing())
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class AdminFilter(IAuthorizationPolicyProvider policyProvider) : AuthorizeFilter(policyProvider, [new AuthorizeAttribute("Admins")]);

    private sealed class RenamedTool(McpServerTool tool, string name) : DelegatingMcpServerTool(tool)
    {
        public override Tool ProtocolTool { get; } = new() { Name = name, InputSchema = tool.ProtocolTool.InputSchema };
    }

    private sealed class ChangingDataSource : EndpointDataSource
    {
        private CancellationTokenSource _change = new();
        private IReadOnlyList<Endpoint> _endpoints = [];

        public override IReadOnlyList<Endpoint> Endpoints => _endpoints;

        public override IChangeToken GetChangeToken() => new CancellationChangeToken(_change.Token);

        public void Add(Endpoint endpoint)
        {
            _endpoints = [.. _endpoints, endpoint];
            var change = _change;
            _change = new CancellationTokenSource();
            change.Cancel();
        }
    }

    private sealed class BareTool(McpServerTool tool) : McpServerTool
    {
        public override Tool ProtocolTool => tool.ProtocolTool;

        public override IReadOnlyList<object> Metadata => [];

        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default) => tool.InvokeAsync(request, cancellationToken);
    }

    private sealed class NotingActionFilter(ConcurrentQueue<string?> actions) : IActionFilter
    {
        public void OnActionExecuting(ActionExecutingContext context)
        {
            actions.Enqueue(context.ActionDescriptor.DisplayName);
        }

        public void OnActionExecuted(ActionExecutedContext context)
        {
        }
    }

    /// <summary>
    /// Sends the list's request for one tool to the path of another, as a middleware that rewrites paths does.
    /// </summary>
    private sealed class RewritingFilter : IStartupFilter
    {
        private int _count;

        public int Count => _count;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use((context, nextMiddleware) =>
                {
                    if (context.Request.Path.Value == "/api/orders/mine/mcp-tool-list")
                    {
                        Interlocked.Increment(ref _count);
                        context.Request.Path = "/api/orders";
                        context.SetEndpoint(null);
                    }

                    return nextMiddleware(context);
                });
                next(app);
            };
        }
    }

    private sealed class CategoryLoggerProvider(string[] categories, ConcurrentQueue<string> logs) : ILoggerProvider, ILogger
    {
        private bool _isOfACategory;

        public ILogger CreateLogger(string categoryName) => new CategoryLoggerProvider(categories, logs) { _isOfACategory = categories.Contains(categoryName) };

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => _isOfACategory;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (_isOfACategory)
            {
                logs.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Lets a caller in once it saw an open action in the request.
    /// </summary>
    private sealed class KeepingFilter(RequestTenant tenant) : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            tenant.IsKnown |= context.ActionDescriptor.RouteValues["action"] == "GetCatalog";
            context.Result = tenant.IsKnown ? null : new ForbidResult();
        }
    }

    private sealed class PromotingFilter : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            context.HttpContext.User.AddIdentity(new ClaimsIdentity([new Claim(ClaimTypes.Role, ToolListAccessApp.AdminRole)], "Filter"));
        }
    }

    private sealed class SkippingTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : UserTokenHandler(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var isOpen = Context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;

            return isOpen ? Task.FromResult(AuthenticateResult.NoResult()) : base.HandleAuthenticateAsync();
        }
    }

    private sealed class KeepingCachePolicy : IOutputCachePolicy
    {
        public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
        {
            context.EnableOutputCaching = context.HttpContext.IsMcpToolRequest();
            context.AllowCacheLookup = true;
            context.AllowCacheStorage = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

        public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;
    }

    private sealed class FailingMessageHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new HttpRequestException("The handler failed.");
        }
    }

    private sealed class RefusingHandler : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            context.Fail();
            return Task.CompletedTask;
        }
    }

    private sealed class AdminOnlyFilter : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            context.Result = context.HttpContext.User.IsInRole(ToolListAccessApp.AdminRole) ? null : new ForbidResult();
        }
    }

    private sealed class AsyncAdminOnlyFilter : IAsyncAuthorizationFilter
    {
        public Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            context.Result = context.HttpContext.User.IsInRole(ToolListAccessApp.AdminRole) ? null : new ForbidResult();
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Signs in only a request it saw before, as OpenIddict's handlers do: the authentication middleware shows each one to
    /// the schemes that ask for it.
    /// </summary>
    private sealed class PreparedTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : UserTokenHandler(options, logger, encoder), IAuthenticationRequestHandler
    {
        private bool _isPrepared;

        public Task<bool> HandleRequestAsync()
        {
            _isPrepared = true;
            return Task.FromResult(false);
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return _isPrepared ? base.HandleAuthenticateAsync() : throw new InvalidOperationException("The request is not prepared.");
        }
    }

    private sealed class PathBaseFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.UsePathBase("/base");
                next(app);
            };
        }
    }

    private sealed class RequestTenant
    {
        public bool IsKnown { get; set; }
    }

    private sealed class TenantRequirement : IAuthorizationRequirement;

    private sealed class TenantHandler(RequestTenant tenant) : AuthorizationHandler<TenantRequirement>
    {
        public const string ItemName = "tenant";

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRequirement requirement)
        {
            var httpContext = (HttpContext)context.Resource!;
            if (tenant.IsKnown && httpContext.Items.ContainsKey(ItemName) && ReferenceEquals(tenant, httpContext.RequestServices.GetService<RequestTenant>()))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class ElsewhereInvoker : IMcpHttpInvoker
    {
        public Task<CallToolResult> GetAsync(string route, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CallToolResult> PostAsync(string route, string? jsonBody, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CallToolResult> PutAsync(string route, string? jsonBody, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CallToolResult> PatchAsync(string route, string? jsonBody, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CallToolResult> DeleteAsync(string route, CancellationToken ct = default) => throw new NotSupportedException();
        public Task BeforeInvokeAsync(McpScope requiredScope, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class WarningLoggerProvider(List<string> logs) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (logs)
                {
                    logs.Add(formatter(state, exception));
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
