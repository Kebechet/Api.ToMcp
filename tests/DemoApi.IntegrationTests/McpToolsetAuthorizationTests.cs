using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore.Authentication;
using Xunit;
using static DemoApi.IntegrationTests.OAuthTestApp;

namespace DemoApi.IntegrationTests;

/// <summary>
/// Who gets to the endpoint of a toolset, next to an endpoint that serves every tool: the policy chained to its
/// <c>MapMcpEndpoint</c> applies to it alone, and it has an OAuth sign-in of its own. See <see cref="OAuthTestApp"/> for the
/// app, and https://github.com/Kebechet/Api.ToMcp/issues/71.
/// </summary>
public sealed class McpToolsetAuthorizationTests
{
    private const string CatalogPath = "/mcp-catalog";
    private const string CatalogToolset = "catalog";
    private const string MembersOnly = "MembersOnly";
    private const string ApiKeyOnly = "ApiKeyOnly";

    /// <summary>
    /// A tool of the catalog toolset that requires Read.
    /// </summary>
    private const string CatalogReadTool = "Products_GetAll";

    /// <summary>
    /// A tool of the catalog toolset that requires Write.
    /// </summary>
    private const string CatalogWriteTool = "Products_AddReview";

    /// <summary>
    /// A tool outside the catalog toolset that requires Delete.
    /// </summary>
    private const string OtherDeleteTool = "Weather_DeleteByCity";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APolicyChainedToMapMcpEndpoint_AppliesToThatEndpointAlone(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthorization: options => options.AddPolicy(MembersOnly, policy => policy.RequireRole(MemberRole)),
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(MembersOnly));
        var url = app.Urls.Single();

        using var refused = await PostAsync(url + CatalogPath, ToolsList, ReadToken);
        using var member = await PostAsync(url + CatalogPath, ToolsList, MemberToken);
        using var otherEndpoint = await PostAsync(url + "/mcp", ToolsList, ReadToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherEndpoint.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChainedPolicyTiedToItsOwnScheme_IsMetOnlyThroughThatScheme(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: AddPolicies,
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(ApiKeyOnly));
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var tokenOnly = await PostAsync(catalogUrl, ToolsList, ReadToken);
        using var tokenAndKey = await PostAsync(catalogUrl, ToolsList, ReadToken, headers: ApiKey);

        Assert.True(
            tokenOnly.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"A bearer token alone got {(int)tokenOnly.StatusCode}.");
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChainedPolicies_AreMetTogether_ThroughTheSchemesTheyName(bool isSignInDiscoverable)
    {
        // ASP.NET Core checks the role against the API key's user, who has none; the token's user has it.
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: AddPolicies,
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(ApiKeyOnly, MembersOnly));

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolsList, MemberToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChainedPolicyObjectTiedToItsOwnScheme_IsMetOnlyThroughThatScheme(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset)
                .RequireAuthorization(new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build()));
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var tokenOnly = await PostAsync(catalogUrl, ToolsList, ReadToken);
        using var tokenAndKey = await PostAsync(catalogUrl, ToolsList, ReadToken, headers: ApiKey);

        Assert.True(
            tokenOnly.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"A bearer token alone got {(int)tokenOnly.StatusCode}.");
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChainedRequirementAttribute_IsCheckedAgainstTheSchemesThePoliciesName(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: AddPolicies,
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(ApiKeyOnly).WithMetadata(new RequireMemberAttribute()));

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolsList, MemberToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task APolicyOfTheRouteGroup_IsMetOnlyThroughTheSchemeItNames()
    {
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: AddPolicies,
            mapMoreEndpoints: x => x.MapGroup("/group").RequireAuthorization(ApiKeyOnly).MapMcpEndpoint("mcp"));
        var groupUrl = app.Urls.Single() + "/group/mcp";

        using var tokenOnly = await PostAsync(groupUrl, ToolsList, ReadToken);
        using var tokenAndKey = await PostAsync(groupUrl, ToolsList, ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, tokenOnly.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Fact]
    public async Task APolicyAFinallyConventionAdds_IsMetOnlyThroughTheSchemeItNames()
    {
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: AddPolicies,
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).Finally(builder => builder.Metadata.Add(new AuthorizeAttribute(ApiKeyOnly))));
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var tokenOnly = await PostAsync(catalogUrl, ToolsList, ReadToken);
        using var tokenAndKey = await PostAsync(catalogUrl, ToolsList, ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, tokenOnly.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARequirementAttributeAlone_IsCheckedWithTheFallbackPolicy(bool isSignInDiscoverable)
    {
        // As ASP.NET Core does: the role is checked against the user of the fallback policy's scheme.
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.FallbackPolicy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build(),
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).WithMetadata(new RequireMemberAttribute()));

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolsList, MemberToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AHandlerThatReadsItsAttributeFromTheEndpoint_FindsIt(bool isSignInDiscoverable, bool isOnTheRouteGroup)
    {
        // An app whose attribute says which permission the one policy it names requires.
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthorization: options => options.AddPolicy(PermissionAttribute.PolicyName, policy => policy.AddRequirements(new PermissionRequirement())),
            configureServices: services => services.AddSingleton<IAuthorizationHandler, PermissionHandler>(),
            mapMoreEndpoints: x =>
            {
                var permission = new PermissionAttribute(MemberRole);
                if (isOnTheRouteGroup)
                {
                    x.MapGroup("").RequireAuthorization(permission).MapMcpEndpoint(CatalogPath, toolset: CatalogToolset);
                }
                else
                {
                    x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(permission);
                }
            });
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var other = await PostAsync(catalogUrl, ToolsList, ReadToken);
        using var member = await PostAsync(catalogUrl, ToolsList, MemberToken);

        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AHandlerThatReadsTheRequestsUser_GetsTheUserOfThePolicysScheme(bool isSignInDiscoverable, bool isTheFallbackPolicy)
    {
        var policy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).AddRequirements(new RequestUserRequirement()).Build();
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.FallbackPolicy = isTheFallbackPolicy ? policy : null,
            configureServices: services => services.AddSingleton<IAuthorizationHandler, RequestUserHandler>(),
            mapMoreEndpoints: x =>
            {
                var endpoint = x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset);
                if (!isTheFallbackPolicy)
                {
                    endpoint.RequireAuthorization(policy);
                }
            });
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var tokenOnly = await PostAsync(catalogUrl, ToolsList, ReadToken);
        using var tokenAndKey = await PostAsync(catalogUrl, ToolsList, ReadToken, headers: ApiKey);

        Assert.True(
            tokenOnly.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"A bearer token alone got {(int)tokenOnly.StatusCode}.");
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AHandlerThatLetsSomeCallersDoEverything_DoesNotLetThemInWithoutThePolicysScheme(bool isSignInDiscoverable, bool isTheFallbackPolicy)
    {
        var policy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build();
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.FallbackPolicy = isTheFallbackPolicy ? policy : null,
            configureServices: services => services.AddSingleton<IAuthorizationHandler>(new EverythingHandler(x => x.IsInRole(MemberRole))),
            mapMoreEndpoints: x =>
            {
                var endpoint = x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset);
                if (!isTheFallbackPolicy)
                {
                    endpoint.RequireAuthorization(policy);
                }
            });
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var tokenOnly = await PostAsync(catalogUrl, ToolsList, MemberToken);
        using var tokenAndKey = await PostAsync(catalogUrl, ToolsList, MemberToken, headers: ApiKey);

        Assert.True(
            tokenOnly.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"A bearer token alone got {(int)tokenOnly.StatusCode}.");
        Assert.Equal(HttpStatusCode.OK, tokenAndKey.StatusCode);
    }

    [Fact]
    public async Task AHandlerThatLetsTheOtherSchemesCallersDoEverything_DoesNotLetThemInWithoutAToken_OrPastTheDefaultPolicy()
    {
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options =>
            {
                AddPolicies(options);
                options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireRole(MemberRole).Build();
            },
            configureServices: services => services.AddSingleton<IAuthorizationHandler>(new EverythingHandler(IsApiKeyUser)),
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(ApiKeyOnly));
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var keyOnly = await PostAsync(catalogUrl, ToolsList, authorization: null, headers: ApiKey);
        using var other = await PostAsync(catalogUrl, ToolsList, ReadToken, headers: ApiKey);
        using var member = await PostAsync(catalogUrl, ToolsList, MemberToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Unauthorized, keyOnly.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheUserOfAPolicyThatNamesSeveralSchemes_IsFirstTheOneOfTheLast(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.FallbackPolicy = new AuthorizationPolicyBuilder(TokenHandler.SchemeName, ApiKeyHandler.SchemeName)
                .RequireAssertion(x => x.User.Identity?.AuthenticationType == ApiKeyHandler.SchemeName)
                .Build());

        using var response = await PostAsync(app.Urls.Single() + "/mcp", ToolsList, ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheUserOfAPolicyThatNamesAScheme_KeepsItsType(bool isSignInDiscoverable)
    {
        await using var app = await StartAsync(
            isSignInDiscoverable,
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.FallbackPolicy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName)
                .RequireAssertion(x => x.User is AppUser)
                .Build(),
            configureServices: services => services.AddSingleton<IClaimsTransformation, AppUserTransformation>());

        using var response = await PostAsync(app.Urls.Single() + "/mcp", ToolsList, ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ASchemeThatWritesAResponse_AnswersACallerThePolicyRefuses()
    {
        await using var app = await StartAsync(
            configureAuthentication: services => services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TokenHandler>(TokenHandler.SchemeName, null)
                .AddCookie(options =>
                {
                    options.Events.OnRedirectToLogin = context => WriteAsync(context.Response, HttpStatusCode.Unauthorized);
                    options.Events.OnRedirectToAccessDenied = context => WriteAsync(context.Response, HttpStatusCode.Forbidden);
                }),
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset)
                .RequireAuthorization(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build()));
        var catalogUrl = app.Urls.Single() + CatalogPath;

        using var anonymous = await PostAsync(catalogUrl, ToolsList, authorization: null);
        using var refused = await PostAsync(catalogUrl, ToolsList, ReadToken);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(nameof(HttpStatusCode.Unauthorized), await anonymous.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(nameof(HttpStatusCode.Forbidden), await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnEndpointOfTheAppThatNamesTheSdksScheme_ForbidsACallerAnotherSchemeSignedIn()
    {
        var policy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName, McpAuthenticationDefaults.AuthenticationScheme).RequireRole(MemberRole).Build();
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            mapMoreEndpoints: x => x.MapPost("/members", () => "").RequireAuthorization(policy));

        using var response = await PostAsync(app.Urls.Single() + "/members", "{}", authorization: null, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ATool_IsCalledByTheTokensUser_WhenAPolicyIsMetThroughAnotherScheme()
    {
        // The token grants the scope the tool requires; the API key's user has no scopes.
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options => options.DefaultPolicy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build(),
            mapMoreEndpoints: MapCatalog);

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolCall(CatalogReadTool), ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Laptop", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACallerWithoutAToken_IsAskedToSignIn_EvenWhenTheyMeetEveryPolicy(bool isThePolicyNamed)
    {
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options =>
            {
                AddPolicies(options);
                options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();
            },
            mapMoreEndpoints: x =>
            {
                var endpoint = x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset);
                if (isThePolicyNamed)
                {
                    endpoint.RequireAuthorization(ApiKeyOnly);
                }
                else
                {
                    endpoint.RequireAuthorization(new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build());
                }
            });
        var address = app.Urls.Single();

        using var keyOnly = await PostAsync(address + CatalogPath, ToolsList, authorization: null, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Unauthorized, keyOnly.StatusCode);
        Assert.Equal($"Bearer resource_metadata=\"{address}/.well-known/oauth-protected-resource{CatalogPath}\"", keyOnly.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task ACallerWithoutAToken_IsAskedToSignIn_WhenTheChainedPolicyNamesASchemeThatRedirects()
    {
        await using var app = await StartAsync(
            configureAuthentication: services => services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TokenHandler>(TokenHandler.SchemeName, null)
                .AddCookie(options => options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                }),
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset)
                .RequireAuthorization(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build()));
        var address = app.Urls.Single();

        using var response = await PostAsync(address + CatalogPath, ToolsList, authorization: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal($"Bearer resource_metadata=\"{address}/.well-known/oauth-protected-resource{CatalogPath}\"", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task ADefaultPolicyThatNamesNoScheme_IsMetByTheTokensUserOnly_WhenTheChainedPolicyNamesOne()
    {
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options =>
            {
                AddPolicies(options);
                options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAssertion(x => IsApiKeyUser(x.User)).Build();
            },
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(ApiKeyOnly));

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolsList, ReadToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task APolicyThatNamesNoScheme_IsMetByTheTokensUser_WhenTheDefaultPolicyNamesOne()
    {
        // The endpoint checks the default policy apart from the chained one, whose scheme it must not become.
        await using var app = await StartAsync(
            configureAuthentication: AddBearerAndApiKey,
            configureAuthorization: options =>
            {
                AddPolicies(options);
                options.DefaultPolicy = new AuthorizationPolicyBuilder(ApiKeyHandler.SchemeName).RequireAuthenticatedUser().Build();
            },
            mapMoreEndpoints: x => x.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset).RequireAuthorization(MembersOnly));

        using var response = await PostAsync(app.Urls.Single() + CatalogPath, ToolsList, MemberToken, headers: ApiKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TheSignInChallenge_PointsToTheMetadataOfTheToolsetsOwnEndpoint()
    {
        await using var app = await StartAsync(mapMoreEndpoints: MapCatalog);
        var url = app.Urls.Single();

        using var challenge = await PostAsync(url + CatalogPath, ToolsList, authorization: null);
        var metadataUrl = GetResourceMetadata(challenge.Headers.WwwAuthenticate);
        using var client = new HttpClient();
        using var metadata = JsonDocument.Parse(await client.GetStringAsync(metadataUrl));

        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal(url + "/.well-known/oauth-protected-resource" + CatalogPath, metadataUrl);
        Assert.Equal(url + CatalogPath, metadata.RootElement.GetProperty("resource").GetString());
    }

    [Fact]
    public async Task AToolOfTheToolset_IsRefusedWithAScopeChallenge()
    {
        await using var app = await StartAsync(mapMoreEndpoints: MapCatalog);

        using var response = await PostToolCallAsync(app.Urls.Single() + CatalogPath, CatalogWriteTool, ReadToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("scope=\"mcp:read mcp:write\"", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task AToolOutsideTheToolset_IsUnknown_RatherThanRefusedWithAScopeChallenge()
    {
        // A challenge would have the user sign in for a scope that gets them no closer to the tool.
        await using var app = await StartAsync(mapMoreEndpoints: MapCatalog);
        var url = app.Urls.Single();

        using var outside = await PostToolCallAsync(url + CatalogPath, OtherDeleteTool, ReadToken);
        using var everyTool = await PostToolCallAsync(url + "/mcp", OtherDeleteTool, ReadToken);

        Assert.Equal(HttpStatusCode.OK, outside.StatusCode);
        Assert.Contains($"Unknown tool: '{OtherDeleteTool}'", JsonUnescape(await outside.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, everyTool.StatusCode);
    }

    private static void MapCatalog(WebApplication app)
    {
        app.MapMcpEndpoint(CatalogPath, toolset: CatalogToolset);
    }

    private static string JsonUnescape(string json)
    {
        return json.Replace("\\u0027", "'");
    }

    private static Dictionary<string, string> ApiKey => new() { [ApiKeyHandler.HeaderName] = ApiKeyHandler.Key };

    private static void AddBearerAndApiKey(IServiceCollection services)
    {
        services.AddAuthentication(TokenHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TokenHandler>(TokenHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyHandler.SchemeName, null);
    }

    private static void AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(MembersOnly, policy => policy.RequireRole(MemberRole));
        options.AddPolicy(ApiKeyOnly, policy => policy.AddAuthenticationSchemes(ApiKeyHandler.SchemeName).RequireAuthenticatedUser());
    }

    private static bool IsApiKeyUser(ClaimsPrincipal user)
    {
        return user.Identities.Any(x => x.AuthenticationType == ApiKeyHandler.SchemeName);
    }

    private static Task WriteAsync(HttpResponse response, HttpStatusCode statusCode)
    {
        response.StatusCode = (int)statusCode;
        return response.WriteAsync(statusCode.ToString());
    }

    private sealed class RequireMemberAttribute : Attribute, IAuthorizationRequirementData
    {
        public IEnumerable<IAuthorizationRequirement> GetRequirements()
        {
            return [new RolesAuthorizationRequirement([MemberRole])];
        }
    }

    private sealed class PermissionAttribute : AuthorizeAttribute
    {
        public const string PolicyName = "Permission";

        public PermissionAttribute(string role)
            : base(PolicyName)
        {
            Role = role;
        }

        public string Role { get; }
    }

    private sealed class PermissionRequirement : IAuthorizationRequirement;

    private sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
        {
            var permissions = ((HttpContext)context.Resource!).GetEndpoint()!.Metadata.GetOrderedMetadata<PermissionAttribute>();
            if (permissions.All(x => context.User.IsInRole(x.Role)))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Meets every requirement for some callers, as apps do for their administrators.
    /// </summary>
    private sealed class EverythingHandler(Func<ClaimsPrincipal, bool> isAllowedEverything) : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            foreach (var requirement in context.PendingRequirements.Where(_ => isAllowedEverything(context.User)).ToList())
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class AppUser(ClaimsPrincipal user) : ClaimsPrincipal(user);

    private sealed class AppUserTransformation : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            return Task.FromResult<ClaimsPrincipal>(new AppUser(principal));
        }
    }

    private sealed class RequestUserRequirement : IAuthorizationRequirement;

    private sealed class RequestUserHandler(IHttpContextAccessor httpContextAccessor) : AuthorizationHandler<RequestUserRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RequestUserRequirement requirement)
        {
            if (httpContextAccessor.HttpContext!.User.Identity?.IsAuthenticated == true)
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }
}
