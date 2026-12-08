using System;
using System.Linq;
using Xunit;

namespace Api.ToMcp.Generator.Tests;

/// <summary>
/// <c>[McpToolset]</c> on an action, its controller or a Minimal API handler reaches the generated tool, where the runtime
/// reads it. See https://github.com/Kebechet/Api.ToMcp/issues/71.
/// </summary>
public partial class McpToolGeneratorTests
{
    private const string ToolsetMarker = "[global::Api.ToMcp.Abstractions.McpToolset(";

    [Theory]
    [InlineData("", "[McpToolset(\"admin\")]", "\"admin\"")]
    [InlineData("[McpToolset(\"admin\")]", "", "\"admin\"")]
    [InlineData("", "[McpToolset(\"public\", \"admin\")]", "\"public\", \"admin\"")]
    [InlineData("", "[McpToolset(new[] { \"public\", \"admin\" })]", "\"public\", \"admin\"")]
    [InlineData("[McpToolset(\"admin\")]", "[McpToolset(\"public\")]", "\"public\"")]
    [InlineData("", "[McpToolset(\"a\\\"b\\\\c\")]", "\"a\\\"b\\\\c\"")]
    [InlineData("", "[McpToolset(\"admin\", \"\", \" \", null!, \"ADMIN\")]", "\"admin\"")]
    public void Generator_PutsTheToolsetsOfAnAction_OnItsTool(string controllerAttribute, string actionAttribute, string expectedNames)
    {
        var tool = GenerateCompilingToolClass(ToolsetController(controllerAttribute, actionAttribute), AllExceptExcludedConfig, "ReportsController_RunTool");

        Assert.Contains($"{ToolsetMarker}{expectedNames})]", tool);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "[McpToolset]")]
    [InlineData("[McpToolset(\"admin\")]", "[McpToolset]")]
    [InlineData("[McpToolset(\"admin\")]", "[McpToolset()]")]
    [InlineData("[McpToolset(\"admin\")]", "[McpToolset(null!)]")]
    [InlineData("[McpToolset(\"admin\")]", "[McpToolset(\" \")]")]
    public void Generator_PutsNoToolsetOnATool_WhoseActionNamesNone(string controllerAttribute, string actionAttribute)
    {
        var tool = GenerateCompilingToolClass(ToolsetController(controllerAttribute, actionAttribute), AllExceptExcludedConfig, "ReportsController_RunTool");

        Assert.DoesNotContain("McpToolset", tool);
    }

    [Theory]
    [InlineData("[McpToolset(\"admin\")]", "")]
    [InlineData("", "[McpToolset(\"admin\")]")]
    public void Generator_ExposesNoAction_ForItsToolset(string controllerAttribute, string actionAttribute)
    {
        var generated = RunGenerator(ToolsetController(controllerAttribute, actionAttribute), SelectedOnlyWithoutIncludes);

        Assert.DoesNotContain("ReportsController_RunTool", generated);
    }

    [Fact]
    public void Generator_TakesTheToolsets_FromTheNearestMcpToolset_OfABaseControllerOrAnOverriddenAction()
    {
        const string source = StructuredOutputUsings + @"
namespace TestApi
{
    using Api.ToMcp.Abstractions;

    [McpToolset(""base"")]
    public abstract class MirrorControllerBase : ControllerBase
    {
        [McpToolset(""overridden"")]
        [HttpPost(""sync"")]
        public virtual IActionResult Sync() => Ok();

        [HttpPost(""push"")]
        public IActionResult Push() => Ok();
    }

    [ApiController]
    [Route(""api/[controller]"")]
    public class MirrorsController : MirrorControllerBase
    {
        [HttpPost(""sync"")]
        public override IActionResult Sync() => Ok();
    }

    [McpToolset(""derived"")]
    [ApiController]
    [Route(""api/[controller]"")]
    public class CopiesController : MirrorControllerBase
    {
    }
}
";
        AssertCompiles(source, AllExceptExcludedConfig);

        var generated = RunGenerator(source, AllExceptExcludedConfig);

        Assert.Contains($"{ToolsetMarker}\"overridden\")]", GetToolClass(generated, "MirrorsController_SyncTool"));
        Assert.Contains($"{ToolsetMarker}\"base\")]", GetToolClass(generated, "MirrorsController_PushTool"));
        Assert.Contains($"{ToolsetMarker}\"overridden\")]", GetToolClass(generated, "CopiesController_SyncTool"));
        Assert.Contains($"{ToolsetMarker}\"derived\")]", GetToolClass(generated, "CopiesController_PushTool"));
    }

    [Theory]
    [InlineData("", "[McpToolset(\"admin\")] (int id) => id", "\"admin\"")]
    [InlineData("[McpToolset(\"public\")]", "[McpToolset(\"admin\")] (int id) => id", "\"admin\"")]
    [InlineData("[McpToolset(\"public\")]", "(int id) => id", "\"public\"")]
    [InlineData("[McpToolset(\"public\")]", "Get", "\"admin\"")]
    public void Generator_PutsTheToolsetsOfAMinimalApiHandler_OrOfItsClass_OnItsTool(string classAttribute, string handler, string expectedNames)
    {
        var source = MinimalApiUsings + $@"
namespace TestApi
{{
    {classAttribute}
    public static class Endpoints
    {{
        public static void Map(WebApplication app)
        {{
            app.MapGet(""/orders/{{id}}"", {handler}).WithName(""GetOrder"");
        }}

        [McpToolset(""admin"")]
        private static int Get(int id) => id;
    }}
}}
";
        var tool = GenerateCompilingToolClass(source, MinimalApisConfig, "Endpoints_GetOrderTool");

        Assert.Contains($"{ToolsetMarker}{expectedNames})]", tool);
    }

    private static string ToolsetController(string controllerAttribute, string actionAttribute)
    {
        return "#nullable enable" + Usings + @"
using Api.ToMcp.Abstractions;

namespace TestApi
{
    " + controllerAttribute + @"
    [Route(""api/[controller]"")]
    public class ReportsController : ControllerBase
    {
        " + actionAttribute + @"
        [HttpGet(""items"")]
        public Task<string> Run(string name) => Task.FromResult(string.Empty);
    }
}
";
    }
}
