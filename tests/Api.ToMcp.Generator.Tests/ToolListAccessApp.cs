using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Tasks;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Api.ToMcp.Generator.Tests;

/// <summary>
/// An app whose endpoints say in every way ASP.NET Core knows who may use them, with the tools the generator emits for
/// them, listed by an MCP client as one caller or another.
/// </summary>
internal sealed class ToolListAccessApp : IAsyncDisposable
{
    public const string AdminRole = "admin";

    /// <summary>
    /// A token is the user's name, then the user's roles after a colon.
    /// </summary>
    public const string Admin = "Bearer ann:admin";

    public const string Customer = "Bearer carl";

    public const string Anonymous = "";

    private const string Source = """
        #nullable enable
        using System.Threading.Tasks;
        using Api.ToMcp.Generator.Tests;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;

        namespace TestApi
        {
            [ApiController]
            [Route("api/orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet]
                public string GetCatalog() => "catalog";

                [HttpGet("mine")]
                [Authorize]
                public string GetMine() => "mine";

                [HttpGet("report")]
                [Authorize(Roles = "admin")]
                public string GetReport() => "report";

                [HttpDelete("{id:int}")]
                [Authorize(Policy = "Admins")]
                public string Purge(int id) => "purged";

                [HttpGet("{id:int}/owned")]
                [Authorize(Policy = "Owner")]
                public string GetOwned(int id) => "owned";

                [HttpGet("{id:int}/owned-by-admin")]
                [Authorize(Policy = "OwnerAndAdmin")]
                public string GetOwnedByAdmin(int id) => "owned by admin";

                [HttpGet("owned")]
                [Authorize(Policy = "Owner")]
                public string GetOwnedWithoutId() => "owned";

                [HttpGet("second-scheme")]
                [Authorize(AuthenticationSchemes = "Second")]
                public string GetForSecondScheme() => "second";

                [HttpGet("key")]
                [Authorize(AuthenticationSchemes = "Key")]
                public string GetForKey() => "key";

                [HttpGet("permission")]
                [RequirePermission("orders.read")]
                public string GetWithPermission() => "permission";

                [HttpGet("accessor-permission")]
                [RequirePermission("orders.read", IsReadThroughTheAccessor = true)]
                public string GetWithAccessorPermission() => "permission";

                [HttpGet("{id:int}/edit-permission")]
                [RequirePermission("orders.edit")]
                public string GetWithEditPermission(int id) => "permission";

                [HttpGet("requirement")]
                [RequireAdminRequirement]
                public string GetWithRequirement() => "requirement";

                [HttpGet("throwing")]
                [Authorize(Policy = "Throwing")]
                public string GetThrowing() => "throwing";
            }

            [ApiController]
            [Route("api/admin")]
            [Authorize(Roles = "admin")]
            public sealed class AdminController : ControllerBase
            {
                [HttpGet]
                public string GetUsers() => "users";

                [HttpGet("health")]
                [AllowAnonymous]
                public string GetHealth() => "healthy";
            }

            public abstract class ArchiveBase : ControllerBase
            {
                [HttpGet("list")]
                public string GetArchived() => "archived";
            }

            [ApiController]
            [Route("api/open-archive")]
            public sealed class OpenArchiveController : ArchiveBase
            {
            }

            [ApiController]
            [Route("api/closed-archive")]
            [Authorize(Roles = "admin")]
            public sealed class ClosedArchiveController : ArchiveBase
            {
            }

            public static class MinimalEndpoints
            {
                public static void Map(WebApplication app)
                {
                    app.MapGet("/minimal/open", () => "open").WithName("Open");
                    app.MapGet("/minimal/attribute", [Authorize(Roles = "admin")] () => "attribute").WithName("Attribute");
                    app.MapGet("/minimal/items/{id:int}", (int id) => "read").WithName("ReadItem");
                    app.MapDelete("/minimal/items/{id:int}", (int id) => "deleted").RequireAuthorization("Admins").WithName("DeleteItem");

                    var admin = app.MapGroup("/minimal/admin/").RequireAuthorization("Admins");
                    admin.MapGet("/", () => "group").WithName("Group");
                    admin.MapGet("/ping", () => "ping").AllowAnonymous().WithName("Ping");
                }
            }
        }
        """;

    /// <summary>
    /// What a generator from before <c>[McpRequiredScope]</c> writes, next to a tool written by hand.
    /// </summary>
    private const string OldToolSource = """
        using System;
        using ModelContextProtocol.Server;

        namespace Api.ToMcp.Generated
        {
            public static class McpToolsInfo
            {
                public static readonly Type[] ToolTypes = { typeof(OldController_GetTool) };
            }

            [McpServerToolType]
            public static class OldController_GetTool
            {
                [McpServerTool(Name = "Old_Get")]
                public static string InvokeAsync() => "old";
            }

            [McpServerToolType]
            public static class ByHand
            {
                [McpServerTool(Name = "by_hand_in_the_old_assembly")]
                public static string Run() => "by hand";
            }
        }
        """;

    private static readonly Lazy<Assembly> ToolAssembly = new(Compile);
    private static readonly Lazy<Assembly> LazyOldToolAssembly = new(() => Load(CreateCompilation("ToolListAccessOldApi", OldToolSource)));

    private readonly WebApplication _app;

    private ToolListAccessApp(WebApplication app)
    {
        _app = app;
    }

    public static Assembly OldToolAssembly => LazyOldToolAssembly.Value;

    public IServiceProvider Services => _app.Services;

    /// <param name="configureServices">Registered after everything else.</param>
    /// <param name="configureMvc">The app's MVC options.</param>
    /// <param name="configureAuthorization">The app's authorization options, next to its policies.</param>
    /// <param name="configurePipeline">Middleware between authentication and authorization.</param>
    /// <param name="configureEndOfPipeline">Middleware after authorization.</param>
    /// <param name="configureControllers">Conventions of the controllers' endpoints.</param>
    /// <param name="mapsTheApi">Whether the app maps its controllers and Minimal API endpoints.</param>
    /// <param name="environment">The host's environment.</param>
    public static async Task<ToolListAccessApp> StartAsync(
        Action<IServiceCollection>? configureServices = null,
        Action<MvcOptions>? configureMvc = null,
        Action<AuthorizationOptions>? configureAuthorization = null,
        Action<WebApplication>? configurePipeline = null,
        Action<WebApplication>? configureEndOfPipeline = null,
        Action<ControllerActionEndpointConventionBuilder>? configureControllers = null,
        bool mapsTheApi = true,
        string? environment = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment ?? Environments.Development });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers(options => configureMvc?.Invoke(options)).AddApplicationPart(ToolAssembly.Value);
        builder.Services.AddAuthentication(UserTokenHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, UserTokenHandler>(UserTokenHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, SecondTokenHandler>(SecondTokenHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, KeyHandler>(KeyHandler.SchemeName, null);
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("Admins", policy => policy.RequireRole(AdminRole));
            options.AddPolicy("Owner", policy => policy.RequireAuthenticatedUser().AddRequirements(new OwnerRequirement()));
            options.AddPolicy("OwnerAndAdmin", policy => policy.RequireRole(AdminRole).AddRequirements(new OwnerRequirement()));
            options.AddPolicy("Throwing", policy => policy.RequireAssertion((Func<AuthorizationHandlerContext, bool>)(_ => throw new InvalidOperationException("The handler failed."))));
            options.AddPolicy(RequirePermissionAttribute.PolicyName, policy => policy.AddRequirements(new PermissionRequirement()));
            configureAuthorization?.Invoke(options);
        });
        builder.Services.AddSingleton<IAuthorizationHandler, OwnerHandler>();
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddSingleton<IAuthorizationHandler, AdminRequirementHandler>();
        builder.Services.AddMcpTools(ToolAssembly.Value, options => options.ArePropertyDescriptionsFromXmlDocs = false);
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        configurePipeline?.Invoke(app);
        app.UseAuthorization();
        configureEndOfPipeline?.Invoke(app);
        if (mapsTheApi)
        {
            var controllers = app.MapControllers();
            configureControllers?.Invoke(controllers);
            ToolAssembly.Value.GetType("TestApi.MinimalEndpoints", throwOnError: true)!.GetMethod("Map")!.Invoke(null, [app]);
        }

        app.MapMcpEndpoint("mcp", allowAnonymous: true);
        await app.StartAsync();

        return new ToolListAccessApp(app);
    }

    /// <summary>
    /// The names of the tools the caller's client lists.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListAsync(string authorization, Dictionary<string, string>? headers = null)
    {
        await using var client = await ConnectAsync(authorization, headers);
        var tools = await client.ListToolsAsync();

        return tools.Select(x => x.Name).ToList();
    }

    public async Task<CallToolResult> CallAsync(string authorization, string toolName, Dictionary<string, object?>? arguments = null)
    {
        await using var client = await ConnectAsync(authorization);

        return await client.CallToolAsync(toolName, arguments);
    }

    /// <param name="authorization">The client's <c>Authorization</c> header, if any.</param>
    /// <param name="headers">The client's other headers.</param>
    /// <param name="protocolVersion">The protocol version the client asks for; the SDK's latest when null.</param>
    /// <param name="path">The path of the MCP endpoint.</param>
    public async Task<McpClient> ConnectAsync(string authorization, Dictionary<string, string>? headers = null, string? protocolVersion = null, string path = "/mcp")
    {
        var allHeaders = new Dictionary<string, string>(headers ?? []);
        if (authorization.Length > 0)
        {
            allHeaders["Authorization"] = authorization;
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(_app.Urls.Single() + path),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = allHeaders
            },
            NullLoggerFactory.Instance);

        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion });
    }

    public ValueTask DisposeAsync()
    {
        return _app.DisposeAsync();
    }

    private static CSharpCompilation CreateCompilation(string assemblyName, string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(RequirePermissionAttribute).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();

        return CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static Assembly Compile()
    {
        var compilation = CreateCompilation("ToolListAccessApi", Source);
        var generatorConfig = new InMemoryAdditionalText("Mcp/generator.json", """{ "schemaVersion": 1, "mode": "AllExceptExcluded", "exclude": [], "minimalApis": true }""");

        CSharpGeneratorDriver
            .Create(new McpToolGenerator())
            .AddAdditionalTexts(ImmutableArray.Create<AdditionalText>(generatorConfig))
            .RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        // Every endpoint becomes a tool: a warning here means one of them did not.
        Assert.Empty(generatorDiagnostics);

        return Load(outputCompilation);
    }

    private static Assembly Load(Compilation compilation)
    {
        using var assemblyStream = new MemoryStream();
        var emitResult = compilation.Emit(assemblyStream);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));

        assemblyStream.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(assemblyStream);
    }

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}

/// <summary>
/// Signs in the user a token <c>Bearer name:role,role</c> names.
/// </summary>
internal class UserTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";

    protected virtual string Prefix => "Bearer ";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var parts = header[Prefix.Length..].Split(':');
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, parts[0])], Scheme.Name);
        identity.AddClaims(parts.Skip(1).SelectMany(x => x.Split(',')).Select(x => new Claim(ClaimTypes.Role, x)));

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

/// <summary>
/// A second scheme, which signs in only the token of its own kind.
/// </summary>
internal sealed class SecondTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : UserTokenHandler(options, logger, encoder)
{
    public new const string SchemeName = "Second";

    protected override string Prefix => "Second ";
}

/// <summary>
/// Signs in by a header a tool's request does not carry.
/// </summary>
internal sealed class KeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Key";
    public const string HeaderName = "X-Api-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey(HeaderName))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "key")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

public sealed class OwnerRequirement : IAuthorizationRequirement;

/// <summary>
/// Lets a caller at the record whose id the route holds, which only a call says.
/// </summary>
internal sealed class OwnerHandler : AuthorizationHandler<OwnerRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnerRequirement requirement)
    {
        var httpContext = (HttpContext)context.Resource!;
        if (httpContext.GetRouteValue("id") is "1")
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// A permission attribute as many apps write one: its handler reads it back from the endpoint's metadata.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute(PolicyName)
{
    public const string PolicyName = "Permission";

    public string Permission => permission;

    public bool IsReadThroughTheAccessor { get; set; }
}

public sealed class PermissionRequirement : IAuthorizationRequirement;

/// <summary>
/// Grants <c>orders.read</c> to everyone and any other permission to an admin.
/// </summary>
internal sealed class PermissionHandler(IHttpContextAccessor accessor) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var attribute = ((HttpContext)context.Resource!).GetEndpoint()?.Metadata.GetMetadata<RequirePermissionAttribute>();
        if (attribute?.IsReadThroughTheAccessor == true)
        {
            attribute = accessor.HttpContext?.GetEndpoint()?.Metadata.GetMetadata<RequirePermissionAttribute>();
        }

        if (attribute?.Permission == "orders.read" || (attribute is not null && context.User.IsInRole(ToolListAccessApp.AdminRole)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public sealed class AdminRequirement : IAuthorizationRequirement;

/// <summary>
/// An attribute that names its requirements itself, with no policy.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireAdminRequirementAttribute : Attribute, IAuthorizationRequirementData
{
    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new AdminRequirement();
    }
}

internal sealed class AdminRequirementHandler : AuthorizationHandler<AdminRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        if (context.User.IsInRole(ToolListAccessApp.AdminRole))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
