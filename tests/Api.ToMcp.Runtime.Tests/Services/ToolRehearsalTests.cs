using Api.ToMcp.Runtime.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Xunit;

namespace Api.ToMcp.Runtime.Tests.Services;

/// <summary>
/// What <c>ToolListAccessTests</c> does not show end to end.
/// </summary>
public class ToolRehearsalTests
{
    private static readonly RouteEndpoint AppsEndpoint = new(
        _ => throw new InvalidOperationException("The app's endpoint ran."),
        RoutePatternFactory.Parse("/items"),
        order: 0,
        EndpointMetadataCollection.Empty,
        displayName: null);

    [Theory]
    [InlineData("/", "/mcp-tool-list")]
    [InlineData("/api/orders", "/api/orders/mcp-tool-list")]
    [InlineData("api/orders/", "/api/orders/mcp-tool-list")]
    [InlineData("~/api/orders", "/api/orders/mcp-tool-list")]
    [InlineData("/api/orders/{id:int}", "/api/orders/%7Bid%7D/mcp-tool-list")]
    [InlineData("/api/orders/{id?}", "/api/orders/%7Bid%7D/mcp-tool-list")]
    [InlineData("/api/orders/{id=7}", "/api/orders/%7Bid%7D/mcp-tool-list")]
    [InlineData("/files/{**path}", "/files/%7Bpath%7D/mcp-tool-list")]
    [InlineData("/files/{name}.{extension}", "/files/%7Bname%7D.%7Bextension%7D/mcp-tool-list")]
    [InlineData("/files/{name}.{extension?}", "/files/%7Bname%7D.%7Bextension%7D/mcp-tool-list")]
    [InlineData("/api/v2.0/c#/{id}", "/api/v2.0/c%23/%7Bid%7D/mcp-tool-list")]
    public void ThePath_IsTheRouteWithTheNamesOfItsValues(string route, string expected)
    {
        Assert.Equal(expected, CreateRehearsal(route).Path);
    }

    [Fact]
    public async Task AnEndpointTheAppRoutesTheRequestTo_DoesNotRun()
    {
        var context = new DefaultHttpContext();
        var rehearsal = CreateRehearsal("/items");
        rehearsal.Prepare(context);

        context.SetEndpoint(null);
        context.SetEndpoint(AppsEndpoint);
        Assert.True(context.IsMcpToolListing());
        await context.GetEndpoint()!.RequestDelegate!(context);

        Assert.False(rehearsal.IsAllowed);
    }

    [Fact]
    public async Task TheEndpointOfTheRequest_IsTheToolsButForWhatItRuns()
    {
        var context = new DefaultHttpContext();
        var rehearsal = CreateRehearsal("/items");
        rehearsal.Prepare(context);

        Assert.True(context.IsMcpToolListing());
        Assert.Same(AppsEndpoint.RoutePattern, Assert.IsType<RouteEndpoint>(context.GetEndpoint()).RoutePattern);

        await context.GetEndpoint()!.RequestDelegate!(context);
        Assert.True(rehearsal.IsAllowed);
    }

    /// <summary>
    /// An authorization handler lets a listing in, so a request that can run an endpoint of the app's must not be one.
    /// </summary>
    [Fact]
    public void ARequestThatCanRunAnEndpointOfTheApps_IsNoListing()
    {
        var context = new DefaultHttpContext();
        CreateRehearsal("/items").Prepare(context);

        context.Features.Set<IEndpointFeature>(null);
        Assert.False(context.IsMcpToolListing());

        context.SetEndpoint(AppsEndpoint);
        Assert.False(context.IsMcpToolListing());
    }

    private static ToolRehearsal CreateRehearsal(string route)
    {
        return new ToolRehearsal("Items_Get", "GET", route, AppsEndpoint);
    }
}
