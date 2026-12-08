using System.Net;
using System.Text.Json;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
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
}
