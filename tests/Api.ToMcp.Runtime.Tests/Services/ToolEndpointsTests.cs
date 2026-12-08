using System.Reflection;
using Api.ToMcp.Runtime.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Xunit;

namespace Api.ToMcp.Runtime.Tests.Services;

public class ToolEndpointsTests
{
    private const string FirstControllerName = "Api.ToMcp.Runtime.Tests.Services.ToolEndpointsTests+FirstController";

    [Fact]
    public void AMinimalApiEndpoint_IsFoundByItsMethodAndRoute()
    {
        var expected = CreateEndpoint("/api/items/{id:int}", "GET");
        Endpoint[] endpoints = [CreateEndpoint("/api/items", "GET"), CreateEndpoint("/api/items/{id:int}", "DELETE"), expected, CreateEndpoint("/api/items/{id:guid}", "GET")];

        var found = ToolEndpoints.Find(endpoints, new McpToolEndpointAttribute("GET", "/api/items/{id:int}"));

        Assert.Same(expected, Assert.Single(found));
    }

    [Theory]
    [InlineData("api/items")]
    [InlineData("/api/items/")]
    [InlineData("~/api/items")]
    [InlineData("/API/Items")]
    public void ARoute_IsFoundHoweverItsSlashesAndCaseAreWritten(string pattern)
    {
        Assert.Single(ToolEndpoints.Find([CreateEndpoint(pattern, "GET")], new McpToolEndpointAttribute("GET", "/api/items")));
    }

    [Fact]
    public void ARouteOfAGroup_IsFound()
    {
        var pattern = RoutePatternFactory.Combine(RoutePatternFactory.Parse("~/api/"), RoutePatternFactory.Parse("~/items/"));
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, pattern, order: 0, new EndpointMetadataCollection(), displayName: null);

        Assert.Single(ToolEndpoints.Find([endpoint], new McpToolEndpointAttribute("GET", "/api/items")));
    }

    [Fact]
    public void AnEndpointOfAnyMethod_ServesATool()
    {
        Assert.Single(ToolEndpoints.Find([CreateEndpoint("/api/items")], new McpToolEndpointAttribute("GET", "/api/items")));
    }

    [Fact]
    public void AMethod_IsComparedIgnoringCase()
    {
        Assert.Single(ToolEndpoints.Find([CreateEndpoint("/api/items", "post")], new McpToolEndpointAttribute("POST", "/api/items")));
    }

    [Fact]
    public void AnEndpointThatTakesNoRequests_IsNotFound()
    {
        Assert.Empty(ToolEndpoints.Find([CreateEndpoint("/api/items", new HttpMethodMetadata(["GET"]), new SuppressMatchingMetadata())], new McpToolEndpointAttribute("GET", "/api/items")));
    }

    [Fact]
    public void EveryEndpointAtTheRoute_IsFound()
    {
        Endpoint[] endpoints = [CreateEndpoint("/api/items", "GET"), CreateEndpoint("/api/items", "GET")];

        Assert.Equal(endpoints, ToolEndpoints.Find(endpoints, new McpToolEndpointAttribute("GET", "/api/items")));
    }

    [Fact]
    public void AnAction_IsFoundByItsControllerAndMethod()
    {
        var expected = CreateAction("/api/first", typeof(FirstController), nameof(FirstController.Get));
        Endpoint[] endpoints =
        [
            CreateAction("/api/first", typeof(SecondController), nameof(SecondController.Get)),
            CreateAction("/api/first", typeof(FirstController), nameof(FirstController.Find)),
            CreateEndpoint("/api/first", "GET"),
            expected
        ];

        var found = ToolEndpoints.Find(endpoints, CreateActionTool("/api/first"));

        Assert.Same(expected, Assert.Single(found));
    }

    [Fact]
    public void AnActionServedAtSeveralRoutes_IsFoundAtTheOneTheToolCalls()
    {
        var expected = CreateAction("/api/first/all", typeof(FirstController), nameof(FirstController.Get));

        var found = ToolEndpoints.Find([CreateAction("/api/first", typeof(FirstController), nameof(FirstController.Get)), expected], CreateActionTool("/api/first/all"));

        Assert.Same(expected, Assert.Single(found));
    }

    [Fact]
    public void AnActionServedAtAnotherRouteThanTheGeneratorReads_IsFoundAllTheSame()
    {
        var expected = CreateAction("/api/v{version:apiVersion}/first", typeof(FirstController), nameof(FirstController.Get));

        var found = ToolEndpoints.Find([expected], CreateActionTool("/api/v1.0/first"));

        Assert.Same(expected, Assert.Single(found));
    }

    [Fact]
    public void AnActionTheAppDoesNotServe_IsNotFoundInAnotherEndpointAtItsRoute()
    {
        Endpoint[] endpoints = [CreateEndpoint("/api/first", "GET"), CreateAction("/api/first", typeof(SecondController), nameof(SecondController.Get))];

        Assert.Empty(ToolEndpoints.Find(endpoints, CreateActionTool("/api/first")));
    }

    private static McpToolEndpointAttribute CreateActionTool(string route)
    {
        return new McpToolEndpointAttribute("GET", route) { Controller = FirstControllerName, Action = nameof(FirstController.Get) };
    }

    private static RouteEndpoint CreateAction(string pattern, Type controller, string method)
    {
        return CreateEndpoint(
            pattern,
            new HttpMethodMetadata(["GET"]),
            new ControllerActionDescriptor { ControllerTypeInfo = controller.GetTypeInfo(), MethodInfo = controller.GetMethod(method)! });
    }

    private static RouteEndpoint CreateEndpoint(string pattern, string httpMethod)
    {
        return CreateEndpoint(pattern, new HttpMethodMetadata([httpMethod]));
    }

    private static RouteEndpoint CreateEndpoint(string pattern, params object[] metadata)
    {
        return new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), order: 0, new EndpointMetadataCollection(metadata), displayName: null);
    }

    private sealed class FirstController
    {
        public string Get() => "first";

        public string Find() => "first";
    }

    private sealed class SecondController
    {
        public string Get() => "second";
    }
}
