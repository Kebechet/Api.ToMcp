using System.Reflection;
using Api.ToMcp.Abstractions;
using Api.ToMcp.Runtime;
using Api.ToMcp.Tests.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;

namespace DemoApi.IntegrationTests;

/// <summary>
/// An MCP endpoint mapped with a toolset serves the tools of that toolset only, and one mapped without serves every tool.
/// See https://github.com/Kebechet/Api.ToMcp/issues/71.
/// </summary>
public sealed class McpToolsetTests
{
    private const string PublicToolset = "public";
    private const string AdminToolset = "admin";

    /// <summary>
    /// A protocol with the initialize handshake, which 2026-07-28, the client's default, does without.
    /// </summary>
    private const string InitializeProtocolVersion = "2025-06-18";

    [Theory]
    [InlineData(null)]
    [InlineData(InitializeProtocolVersion)]
    public async Task AnEndpoint_ListsTheToolsOfItsToolsetOnly(string? protocolVersion)
    {
        await using var app = await StartAsync(MapPublicAndAdmin);
        await using var publicClient = await ConnectAsync(app, "/mcp", protocolVersion);
        await using var adminClient = await ConnectAsync(app, "/mcp-admin", protocolVersion);

        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(publicClient));
        Assert.Equal([ToolsetTools.AdminByClass, ToolsetTools.Admin, ToolsetTools.Shared], await ListAsync(adminClient));
    }

    [Fact]
    public async Task AnEndpointWithoutAToolset_ListsEveryTool()
    {
        await using var app = await StartAsync(x =>
        {
            MapPublicAndAdmin(x);
            x.MapMcpEndpoint("mcp-all");
        });
        await using var client = await ConnectAsync(app, "/mcp-all");

        Assert.Equal(ToolsetTools.AllNames, await ListAsync(client));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(InitializeProtocolVersion)]
    public async Task AnEndpoint_RefusesACallToAToolOutsideItsToolset_AsToAnUnknownTool(string? protocolVersion)
    {
        await using var app = await StartAsync(MapPublicAndAdmin);
        await using var client = await ConnectAsync(app, "/mcp", protocolVersion);

        var outside = await Assert.ThrowsAsync<McpProtocolException>(async () => await client.CallToolAsync(ToolsetTools.Admin));
        var unknown = await Assert.ThrowsAsync<McpProtocolException>(async () => await client.CallToolAsync("no_such_tool"));

        Assert.Equal(unknown.ErrorCode, outside.ErrorCode);
        Assert.Equal(unknown.Message.Replace("no_such_tool", ToolsetTools.Admin), outside.Message);
    }

    [Theory]
    [InlineData("/mcp", ToolsetTools.Public)]
    [InlineData("/mcp", ToolsetTools.Shared)]
    [InlineData("/mcp-admin", ToolsetTools.Shared)]
    [InlineData("/mcp-admin", ToolsetTools.AdminByClass)]
    public async Task AnEndpoint_ServesACallToAToolOfItsToolset(string path, string toolName)
    {
        await using var app = await StartAsync(MapPublicAndAdmin);
        await using var client = await ConnectAsync(app, path);

        var result = await client.CallToolAsync(toolName);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(toolName, ((TextContentBlock)result.Content[0]).Text);
    }

    [Fact]
    public async Task AToolsetsName_IsComparedIgnoringCase()
    {
        await using var app = await StartAsync(x => x.MapMcpEndpoint("mcp", toolset: "PUBLIC"));
        await using var client = await ConnectAsync(app, "/mcp");

        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(client));
    }

    [Fact]
    public async Task AnEndpointWithARouteParameter_ListsTheToolsOfItsToolset()
    {
        await using var app = await StartAsync(x => x.MapMcpEndpoint("tenants/{tenant}/mcp", toolset: PublicToolset));
        await using var client = await ConnectAsync(app, "/tenants/acme/mcp");

        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(client));
    }

    [Fact]
    public async Task EndpointsMappedInUseEndpoints_ListTheToolsOfTheirToolsets()
    {
        await using var app = await StartAsync(x =>
        {
            x.UseRouting();
#pragma warning disable ASP0014 // An app with a Startup class maps its endpoints this way.
            x.UseEndpoints(endpoints =>
            {
                endpoints.MapMcpEndpoint("mcp", toolset: PublicToolset);
                endpoints.MapMcpEndpoint("mcp-all");
            });
#pragma warning restore ASP0014
        });
        await using var publicClient = await ConnectAsync(app, "/mcp");
        await using var allClient = await ConnectAsync(app, "/mcp-all");

        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(publicClient));
        Assert.Equal(ToolsetTools.AllNames, await ListAsync(allClient));
    }

    [Fact]
    public async Task AStatefulSession_ListsTheToolsOfTheToolset_ItStartedAt()
    {
        await using var app = await StartAsync(MapPublicAndAdmin, services =>
            services.Configure<HttpServerTransportOptions>(options => options.SessionMode = HttpServerSessionMode.Stateful));
        await using var publicClient = await ConnectAsync(app, "/mcp", InitializeProtocolVersion);
        await using var adminClient = await ConnectAsync(app, "/mcp-admin", InitializeProtocolVersion);

        Assert.NotNull(publicClient.SessionId);
        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(publicClient));
        Assert.Equal([ToolsetTools.AdminByClass, ToolsetTools.Admin, ToolsetTools.Shared], await ListAsync(adminClient));
    }

    [Fact]
    public async Task TheAppsOwnConfigureSessionOptions_StillRuns_AndTheToolsItAddsFollowTheirToolsets()
    {
        await using var app = await StartAsync(MapPublicAndAdmin, services => services.Configure<HttpServerTransportOptions>(options =>
            options.ConfigureSessionOptions = (context, serverOptions, cancellationToken) =>
            {
                serverOptions.ServerInstructions = $"You are at {context.Request.Path}.";
                serverOptions.ToolCollection!.Add(ToolsetTools.Create(nameof(ToolsetTools.RunSession)));
                return Task.CompletedTask;
            }));
        await using var publicClient = await ConnectAsync(app, "/mcp");
        await using var adminClient = await ConnectAsync(app, "/mcp-admin");

        Assert.Equal("You are at /mcp.", publicClient.ServerInstructions);
        Assert.Equal([ToolsetTools.Public, ToolsetTools.Session, ToolsetTools.Shared], await ListAsync(publicClient));
        Assert.DoesNotContain(ToolsetTools.Session, await ListAsync(adminClient));
    }

    [Fact]
    public async Task AToolCollectionTheAppShares_KeepsItsTools()
    {
        // Every request's options then hold the same instance.
        var sharedCollection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var methodName in ToolsetTools.MethodNames)
        {
            sharedCollection.Add(ToolsetTools.Create(methodName));
        }

        await using var app = await StartAsync(
            x =>
            {
                x.MapMcpEndpoint("mcp", toolset: PublicToolset);
                x.MapMcpEndpoint("mcp-all");
            },
            services => services.Configure<McpServerOptions>(options => options.ToolCollection = sharedCollection));
        await using var publicClient = await ConnectAsync(app, "/mcp");
        await using var allClient = await ConnectAsync(app, "/mcp-all");

        Assert.Equal([ToolsetTools.Public, ToolsetTools.Shared], await ListAsync(publicClient));
        Assert.Equal(ToolsetTools.AllNames, await ListAsync(allClient));
    }

    [Fact]
    public async Task MapMcpEndpoint_Throws_ForAToolsetNoToolBelongsTo_NamingTheToolsetsThereAre()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(x => x.MapMcpEndpoint("mcp-admin", toolset: "amdin")));

        Assert.Equal(
            "No MCP tool belongs to the toolset 'amdin' that MapMcpEndpoint(\"mcp-admin\") serves. The tools' toolsets are: admin, public. Fix the name, or mark tools with [McpToolset(\"amdin\")]. The attribute gives an action no tool by itself: generator.json or [McpExpose] has to select it.",
            exception.Message);
    }

    [Fact]
    public async Task MapMcpEndpoint_Throws_ForAToolset_WhenNoToolHasOne()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(x => x.MapMcpEndpoint("mcp", toolset: PublicToolset), toolMethods: [nameof(ToolsetTools.RunLoose)]));

        Assert.Equal(
            "No MCP tool belongs to the toolset 'public' that MapMcpEndpoint(\"mcp\") serves. No tool names a toolset. Mark tools with [McpToolset(\"public\")]. The attribute gives an action no tool by itself: generator.json or [McpExpose] has to select it.",
            exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task MapMcpEndpoint_Throws_ForABlankToolset(string toolset)
    {
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(x => x.MapMcpEndpoint("mcp", toolset: toolset)));

        Assert.Equal("toolset", exception.ParamName);
    }

    [Fact]
    public async Task TheStartupLog_WarnsAboutAToolsetNoEndpointServes()
    {
        var logs = new List<(LogLevel Level, string Message)>();
        await using var app = await StartAsync(x => x.MapMcpEndpoint("mcp", toolset: PublicToolset), logs: logs);

        var warning = Assert.Single(logs, x => x.Level == LogLevel.Warning);
        Assert.Equal(
            $"No MCP endpoint serves the toolset 'admin', which [McpToolset] names on the tools {ToolsetTools.AdminByClass}, {ToolsetTools.Admin}, {ToolsetTools.Shared}. Map one with MapMcpEndpoint(\"<pattern>\", toolset: \"admin\"), or fix the name.",
            warning.Message);
    }

    [Fact]
    public async Task TheStartupLog_DoesNotWarn_WhenEveryToolsetIsServed()
    {
        var logs = new List<(LogLevel Level, string Message)>();
        await using var app = await StartAsync(MapPublicAndAdmin, logs: logs);

        Assert.DoesNotContain(logs, x => x.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task TheStartupLog_DoesNotWarn_WhenNoEndpointHasAToolset()
    {
        // Every tool is served at the one endpoint, whatever its toolsets.
        var logs = new List<(LogLevel Level, string Message)>();
        await using var app = await StartAsync(x => x.MapMcpEndpoint("mcp"), logs: logs);

        Assert.DoesNotContain(logs, x => x.Level >= LogLevel.Warning);
    }

    private static void MapPublicAndAdmin(WebApplication app)
    {
        app.MapMcpEndpoint("mcp", toolset: PublicToolset);
        app.MapMcpEndpoint("mcp-admin", toolset: AdminToolset);
    }

    private static async Task<WebApplication> StartAsync(
        Action<WebApplication> map,
        Action<IServiceCollection>? configureServices = null,
        List<(LogLevel Level, string Message)>? logs = null,
        string[]? toolMethods = null)
    {
        // Development, where the host validates every service registration.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (logs is not null)
        {
            builder.Logging.AddProvider(new ListLoggerProvider(logs));
        }

        // An assembly without tools; the tests' own are registered one by one.
        builder.Services.AddMcpTools(typeof(McpToolsetAttribute).Assembly);
        foreach (var methodName in toolMethods ?? ToolsetTools.MethodNames)
        {
            builder.Services.AddSingleton(ToolsetTools.Create(methodName));
        }

        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        map(app);
        await app.StartAsync();

        return app;
    }

    private static async Task<McpClient> ConnectAsync(WebApplication app, string path, string? protocolVersion = null)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri("http://localhost" + path), TransportMode = HttpTransportMode.StreamableHttp },
            app.GetTestClient(),
            NullLoggerFactory.Instance,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion });
    }

    private static async Task<List<string>> ListAsync(McpClient client)
    {
        var tools = await client.ListToolsAsync();

        return tools.Select(x => x.Name).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The class has no <c>[McpServerToolType]</c>, so <c>AddMcpTools</c> leaves it out of this assembly's tools.
    /// </summary>
    private static class ToolsetTools
    {
        public const string Admin = "admin_tool";
        public const string AdminByClass = "admin_by_class_tool";
        public const string Loose = "loose_tool";
        public const string LooseByMethod = "loose_by_method_tool";
        public const string Public = "public_tool";
        public const string Session = "session_tool";
        public const string Shared = "shared_tool";

        public static readonly string[] MethodNames =
        [
            nameof(RunAdmin),
            nameof(RunPublic),
            nameof(RunShared),
            nameof(RunLoose),
            nameof(ClassTools.RunAdminByClass),
            nameof(ClassTools.RunLooseByMethod)
        ];

        public static readonly string[] AllNames = [.. new[] { Admin, AdminByClass, Loose, LooseByMethod, Public, Shared }.Order(StringComparer.Ordinal)];

        [McpServerTool(Name = Admin)]
        [McpToolset(AdminToolset)]
        public static string RunAdmin() => Admin;

        [McpServerTool(Name = Public)]
        [McpToolset(PublicToolset)]
        public static string RunPublic() => Public;

        [McpServerTool(Name = Shared)]
        [McpToolset(PublicToolset, AdminToolset)]
        public static string RunShared() => Shared;

        [McpServerTool(Name = Loose)]
        public static string RunLoose() => Loose;

        [McpServerTool(Name = Session)]
        [McpToolset(PublicToolset)]
        public static string RunSession() => Session;

        public static McpServerTool Create(string methodName)
        {
            var method = typeof(ToolsetTools).GetMethod(methodName) ?? typeof(ClassTools).GetMethod(methodName);

            return McpServerTool.Create(method!, options: new McpServerToolCreateOptions());
        }

        [McpToolset(AdminToolset)]
        public static class ClassTools
        {
            [McpServerTool(Name = AdminByClass)]
            public static string RunAdminByClass() => AdminByClass;

            [McpServerTool(Name = LooseByMethod)]
            [McpToolset]
            public static string RunLooseByMethod() => LooseByMethod;
        }
    }
}
