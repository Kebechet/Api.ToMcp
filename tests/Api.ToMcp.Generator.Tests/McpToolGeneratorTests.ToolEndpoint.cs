using System;
using System.Linq;
using Xunit;

namespace Api.ToMcp.Generator.Tests;

/// <summary>
/// <c>[McpToolEndpoint]</c> tells the running app which endpoint a tool calls, whose access rules decide which callers the
/// tool is listed for.
/// </summary>
public partial class McpToolGeneratorTests
{
    private const string ToolEndpointMarker = "[global::Api.ToMcp.Runtime.McpToolEndpoint(";

    [Fact]
    public void Generator_NamesTheActionAToolCalls_InTheToolEndpointAttribute()
    {
        AssertToolEndpoint(
            @"
namespace TestApi.Sales
{
    [Route(""api/[controller]"")]
    public class ReportsController : ControllerBase
    {
        [HttpDelete(""{id:int}"")]
        public Task<string> PurgeAsync(int id) => Task.FromResult(string.Empty);
    }
}
",
            "ReportsController_PurgeAsyncTool",
            "\"DELETE\", \"/api/reports/{id:int}\", Controller = \"TestApi.Sales.ReportsController\", Action = \"PurgeAsync\"");
    }

    [Fact]
    public void Generator_NamesTheDerivedController_ForAnInheritedAction()
    {
        AssertToolEndpoint(
            @"
namespace TestApi
{
    public abstract class ReportsBase : ControllerBase
    {
        [HttpGet]
        public Task<string> Get() => Task.FromResult(string.Empty);
    }

    [Route(""api/[controller]"")]
    public class SalesController : ReportsBase { }
}
",
            "SalesController_GetTool",
            "\"GET\", \"/api/sales\", Controller = \"TestApi.SalesController\", Action = \"Get\"");
    }

    [Fact]
    public void Generator_NamesAControllerAsReflectionDoes()
    {
        AssertToolEndpoint(
            @"
namespace TestApi.@event
{
    [Route(""api/[controller]"")]
    public class ReportsController : ControllerBase
    {
        [HttpGet]
        public Task<string> @default() => Task.FromResult(string.Empty);
    }
}
",
            "ReportsController_defaultTool",
            "\"GET\", \"/api/reports\", Controller = \"TestApi.event.ReportsController\", Action = \"default\"");
    }

    [Fact]
    public void Generator_NamesAControllerOutsideANamespace()
    {
        AssertToolEndpoint(
            @"
[Route(""api/[controller]"")]
public class ReportsController : ControllerBase
{
    [HttpGet]
    public Task<string> Get() => Task.FromResult(string.Empty);
}
",
            "ReportsController_GetTool",
            "\"GET\", \"/api/reports\", Controller = \"ReportsController\", Action = \"Get\"");
    }

    [Fact]
    public void Generator_EscapesTheRoute_InTheToolEndpointAttribute()
    {
        AssertToolEndpoint(
            @"
namespace TestApi
{
    [Route(""api/[controller]"")]
    public class ReportsController : ControllerBase
    {
        [HttpGet(@""{code:regex(^\d+$)}"")]
        public Task<string> Get(string code) => Task.FromResult(string.Empty);
    }
}
",
            "ReportsController_GetTool",
            "\"GET\", \"/api/reports/{code:regex(^\\\\d+$)}\", Controller = \"TestApi.ReportsController\", Action = \"Get\"");
    }

    [Fact]
    public void Generator_NamesTheTemplateTheAppServes_NextToARouteWithTheApiVersion()
    {
        AssertToolEndpoint(
            @"
namespace TestApi
{
    public class ApiVersionAttribute : System.Attribute { public ApiVersionAttribute(string version) { } }

    [ApiVersion(""2.0"")]
    [Route(""api/v{version:apiVersion}/[controller]"")]
    public class ReportsController : ControllerBase
    {
        [HttpGet(""{id}"")]
        public Task<string> Get(int id) => Task.FromResult(string.Empty);
    }
}
",
            "ReportsController_GetTool",
            "\"GET\", \"/api/v2.0/reports/{id}\", Controller = \"TestApi.ReportsController\", Action = \"Get\", Template = \"/api/v{version:apiVersion}/reports/{id}\"");
    }

    private static void AssertToolEndpoint(string controller, string toolClassName, string expectedArguments)
    {
        var errors = CompileWithGeneratedTools(Usings + controller, AllExceptExcludedConfig);
        var generated = RunGenerator(Usings + controller, AllExceptExcludedConfig);

        Assert.False(errors.Any(), string.Join(Environment.NewLine, errors));
        Assert.Equal($"{ToolEndpointMarker}{expectedArguments})]", GetToolLine(generated, toolClassName, ToolEndpointMarker));
    }
}
