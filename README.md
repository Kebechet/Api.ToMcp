[!["Buy Me A Coffee"](https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png)](https://www.buymeacoffee.com/kebechet)

# Api.ToMcp

[![NuGet Version](https://img.shields.io/nuget/v/Kebechet.Api.ToMcp)](https://www.nuget.org/packages/Kebechet.Api.ToMcp/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/Kebechet.Api.ToMcp)](https://www.nuget.org/packages/Kebechet.Api.ToMcp/)
![Last updated (main)](https://img.shields.io/github/last-commit/Kebechet/Api.ToMcp/main?label=last%20updated)
[![Twitter](https://img.shields.io/twitter/url/https/twitter.com/samuel_sidor.svg?style=social&label=Follow%20samuel_sidor)](https://x.com/samuel_sidor)

> 💼 **Need a developer for a Blazor or .NET MAUI Blazor Hybrid app?** I wrote this package and contribute to .NET MAUI. [Contact me →](https://www.linkedin.com/in/samuel-sidor/)

A C# source generator that automatically transforms your ASP.NET Core API endpoints into [Model Context Protocol (MCP)](https://modelcontextprotocol.io/) tools.

📝 Read the story behind the package: [Your ASP.NET API Already Speaks MCP - It Just Doesn't Know It Yet](https://dev.to/kebechet/your-aspnet-api-already-speaks-mcp-it-just-doesnt-know-it-yet-2870)

## What is this?

Api.ToMcp analyzes your existing ASP.NET Core controllers and Minimal API endpoints at compile time and generates MCP-compatible tool classes. This allows AI assistants (like Claude) to interact with your REST API through the MCP protocol without writing any integration code manually.

> **For APIs you own the source of.** Api.ToMcp is a source generator — it runs inside your API project's compilation, which is what lets it read your XML doc comments for tool descriptions, fail at build time instead of runtime, and route tool calls through your real middleware pipeline (auth, validation, filters). If you only have an OpenAPI spec — a third-party or legacy API you can't recompile — this package is not the right fit; use an OpenAPI-to-MCP proxy instead.

> **Controllers and Minimal APIs.** The generator scans classes that inherit from `ControllerBase` (or are annotated with `[ApiController]`), and finds their actions the way MVC does; see [Controllers and Actions](#controllers-and-actions). It also finds the Minimal API endpoints your code maps with `app.MapGet(...)`, `app.MapPost(...)` and the like, when it can read their routes at build time; see [Minimal API Endpoints](#minimal-api-endpoints).

## Features

- **Automatic Tool Generation** - Scans controllers and Minimal API endpoints and generates MCP tools at compile time
- **Descriptions from XML docs** - Tool, argument and request-field descriptions come from the `<summary>` and `<param>` comments you already write
- **Typed results** - Each tool advertises its action's response type as an output schema and returns the response as structured content
- **Tool annotations** - Every tool states its read-only, destructive, idempotent and open-world hints, derived from its scope and HTTP method
- **Tool titles** - Every tool has a human-readable title for clients to show in place of its name, derived from the action name
- **Attribute Control** - Use `[McpExpose]` and `[McpIgnore]` to fine-tune which endpoints are exposed
- **Flexible Selection** - Choose between allowlist (`SelectedOnly`) or blocklist (`AllExceptExcluded`) modes
- **Customizable Naming** - Configure tool naming format via `generator.json`
- **In-Process API Calls** - A tool runs its API request through your app's own middleware pipeline inside the process, as a request the server receives: no socket, and no address to configure behind a reverse proxy
- **Loop Prevention** - The MCP endpoint refuses a tool's own request, so a tool cannot call back into the MCP server
- **Auth Forwarding** - Authentication headers from MCP requests are forwarded to API calls
- **Per-Caller Tool List** - A caller sees only the tools of endpoints they may use, by the `[Authorize]` attributes and policies your API already has
- **OAuth Sign-In Discovery** - Serves the OAuth protected resource metadata and the `401` and `403` scope challenges with which Claude.ai, ChatGPT and MCP Inspector sign a user in
- **Request Correlation** - A tool call and the API request it makes share one W3C trace, so their log entries and OpenTelemetry spans can be matched by trace ID

## Quick Start

### 1. Install package

```bash
dotnet add package Kebechet.Api.ToMcp
```

### 2. Add generator configuration

Create `Mcp/generator.json` in your project:

```json
{
  "schemaVersion": 1,
  "mode": "SelectedOnly",
  "include": [
    "ProductsController.GetAll",
    "ProductsController.GetById"
  ],
  "exclude": [],
  "naming": {
    "toolNameFormat": "{Controller}_{Action}",
    "removeControllerSuffix": true
  }
}
```

Add it to your `.csproj`:

```xml
<ItemGroup>
  <AdditionalFiles Include="Mcp\generator.json" />
</ItemGroup>
```

If the project has no config when it builds, the build creates a starter `Mcp/generator.json` and warns that it did (`MCP100`). That starter config is in `SelectedOnly` mode with an empty `include`, so no tools are generated until you list controllers or actions in it, and every compile warns with `MCP006` until then. See [Config file location](#config-file-location).

### 3. Wire up in Program.cs

```csharp
using System.Reflection;
using Api.ToMcp.Runtime;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddMcpTools(Assembly.GetExecutingAssembly());

var app = builder.Build();

app.UseMcpLoopPrevention();
app.MapControllers();
app.MapMcpEndpoint("mcp");

app.Run();
```

### 4. Use attributes on your controllers

```csharp
[ApiController]
[Route("api/[controller]")]
public class ProductsController : ControllerBase
{
    [HttpGet]
    public Task<IEnumerable<Product>> GetAll([FromQuery] string? category = null)
    {
        // ...
    }

    [HttpGet("{id:guid}")]
    public Task<ActionResult<Product>> GetById(Guid id)
    {
        // ...
    }

    [HttpDelete("{id:guid}")]
    [McpIgnore]  // Exclude dangerous operations
    public Task<ActionResult> Delete(Guid id)
    {
        // ...
    }
}
```

### 5. See your tools

Run the app and point MCP Inspector at its MCP endpoint to see the generated tools and try them. See [Debugging & Inspecting Your Tools](#debugging--inspecting-your-tools).

## Controllers and Actions

The generator finds controllers and actions the way MVC does, so every tool calls an endpoint your app serves:

- **Controllers.** A public, top-level class that inherits from `ControllerBase` or carries `[ApiController]`, on itself or a base class, whatever its name. Abstract, generic, static, nested and non-public classes are not controllers, and neither is one marked `[NonController]`, on itself or a base class.
- **Actions.** A public instance method of a controller that MVC serves for GET, POST, PUT, PATCH or DELETE, the HTTP methods a tool sends: with `[HttpGet]`, `[HttpPost]`, `[HttpPut]`, `[HttpPatch]`, `[HttpDelete]` or `[AcceptVerbs]`, or an attribute of your own, as below. Static and generic methods are not actions, and neither is one marked `[NonAction]`, on itself or the base action it overrides, an override of a method of `object` such as `ToString()`, or the implementation of `IDisposable.Dispose`.
- **Routing attributes.** MVC reads routes and HTTP methods through the interfaces `IRouteTemplateProvider` and `IActionHttpMethodProvider`, so the generator takes an attribute derived from `[Route]` or an `[Http*]` attribute, or one that implements those interfaces itself, as MVC does:

  ```csharp
  public sealed class ApiRouteAttribute : RouteAttribute
  {
      public ApiRouteAttribute() : base("api/[controller]") { }
  }

  [ApiRoute]
  public class ProductsController : ControllerBase { ... }   // routed at api/products
  ```

  MVC creates the attribute and asks it for its template. Of an attribute derived from `[Route]` or an `[Http*]` attribute, the generator follows the constructors down to MVC's, as long as they pass on constants and their own parameters, or strings joined from those with `+` or interpolation, such as `base("api/v" + version + "/[controller]")` or `base($"api/v{version}/[controller]")`. A value joined into a string can be a string, a `bool`, a `char`, an integer that is not negative, or an enum value that exactly one member has, which C# writes as that member's name: C# writes a negative number or a fraction as the culture the app runs under does, which the generator cannot know, and a combination of flags or an enum value no member has, or several share, otherwise. A cast that keeps the value is followed: to an integer type that holds every value of the type cast, such as `(long)version`, an enum's underlying type included, so `(long)apiVersion` gives the number, as C# writes it, rather than the member's name; and to a nullable type, such as `(ApiVersion?)apiVersion` or `(long?)version`, where the cast to its underlying type keeps the value too. One that may change the value, such as `(byte)version`, `(byte?)version`, `(char)code` or `(uint)` of an enum of `int`s, is not.

  Of an attribute that implements the interfaces itself, the generator reads the property MVC reads through them, `Template` as well as `HttpMethods`, from one of these, and from nothing else:

  - a getter with code of its own, `Template => "docs/[controller]"`, made of the same constants and joined strings;
  - a named argument, `[CustomGet(Template = "...")]`, that sets that property, not one that hides it with `new`, when the property only keeps the value: an auto-property, or one whose getter returns the field its setter only stores the value in, and no code of the attribute's class or of a class it derives from writes the property or that field but that setter and the constructors of those classes, which run before named arguments;
  - an auto-property's initializer, when no code of those classes writes the property, and each constructor of those classes, up to `System.Attribute`, only assigns plain values to the attribute's fields and auto-properties: constants, its parameters, fields, arrays, conversions, interpolation and operators.

  With a named argument or an initializer, every other named argument of the attribute must set a field, or run a setter that only stores its value: an auto-property's, or one that assigns the value to a field and does nothing else. Code writes a property or a field by an assignment, a deconstruction, a `ref` or `out` argument or other `ref` to it, or `++` and `--`.

  Anything else gives the action no tool and build warning [`MCP009`](#troubleshooting), which says why: a value computed some other way, such as `version.ToString("D2")`; a setter of the property itself that changes the value it is given; a setter of another named argument that does more than store its value, even one that never touches the template, such as `set => _tags = new List<string> { value }`; a constructor that does more than assign plain values, where an initializer gives the value; and code of a referenced assembly, such as a shared package, whose metadata holds no code of constructors and properties, only which property is an auto-property: a constructor there that the template depends on, a property there read from its initializer or from a getter that is not an auto-property's, and a setter there that another named argument runs and the compiler did not write for an auto-property.
- **Inherited actions.** A controller has the actions it inherits from its base classes as well as its own. Each concrete controller gets its own tool for an inherited action, named after that controller, with `[controller]` in the route filled with its name; an abstract base class gets none. An overridden action gets one tool, from the most derived override.
- **Inherited attributes.** What MVC inherits is read from the base classes and from the action an override replaces: `[Route]`, `[ApiController]`, `[NonController]`, `[NonAction]`, the `[Http*]` attributes, `[ActionName]`, `[Produces]` and `[ProducesResponseType]`, as well as [`[McpExpose]`](#mcpexpose) and [`[McpIgnore]`](#mcpignore). A parameter of an override is sent as MVC binds it: with the binding attributes of the parameter at its position in the action it overrides, `[FromQuery(Name = "...")]` included, unless it declares one of the same class itself, which replaces the base's whole, so a bare `[FromQuery]` drops the base's `Name`. Routes follow MVC's rule: `[Route]` and the `[Http*]` attributes count together, taken from the class or action that declares any of them. A controller takes them from the nearest class that does. An override that declares none is routed as its action was first declared, skipping any override in between. An override with only a `[Route]` gets no tool, as MVC serves it for every HTTP method, as it does an action that overrides nothing.

An action inherited from a generic base class takes the controller's type arguments, so its parameters and output schema are typed:

```csharp
[ApiController]
[Route("api/[controller]")]
public abstract class CrudController<T> : ControllerBase
{
    [HttpGet]
    public ActionResult<List<T>> GetAll() => ...;
}

public class ProductsController : CrudController<Product> { }   // Products_GetAll: GET /api/products, a List<Product>
public class OrdersController : CrudController<Order> { }       // Orders_GetAll: GET /api/orders, a List<Order>
```

## Minimal API Endpoints

The generator finds the endpoints your code maps with Minimal APIs and gives each one a tool, the same kind of tool an action gets: selected by `generator.json`, `[McpExpose]` and `[McpIgnore]`, named by `toolNameFormat`, scoped by its HTTP method, and called through your app's own pipeline. It reads the code at build time, so it takes what it can tell there and warns about the rest with [`MCP010`](#troubleshooting).

> **`AllExceptExcluded` mode selects Minimal API endpoints only with `"minimalApis": true` in `generator.json`.** An app often maps endpoints that were never meant for an AI next to its controllers, such as a webhook or `MapPost("/admin/reset", ...)`, so updating the package exposes none of them by itself. Without the switch, choose endpoints one by one: an `include` entry or `[McpExpose]` selects an endpoint in either mode. See [Minimal API Endpoints](#minimal-api-endpoints-1) under Configuration.

```csharp
var app = builder.Build();

var api = app.MapGroup("/api");
api.MapGet("/orders/{id:int}", OrderHandlers.GetById);              // OrderHandlers_GetById: GET /api/orders/{id:int}
api.MapPost("/orders", (CreateOrder request, ShopDb db) => ...)    // Program_CreateOrder: POST /api/orders, request as the body
    .WithName("CreateOrder")
    .WithDescription("Places an order.");
api.MapTodoEndpoints();                                            // the endpoints it maps take the /api prefix from here
```

- **Endpoints.** A call of `MapGet`, `MapPost`, `MapPut`, `MapPatch` or `MapDelete`, or of `MapMethods` with its HTTP methods written in the call, as strings or as `HttpMethods.Get` and the like. An endpoint `MapMethods` maps for several HTTP methods a tool sends gets one tool, for the first of them, and build warning [`MCP011`](#troubleshooting); one mapped only for methods no tool sends, such as `HEAD`, gets none. `Map` and `MapFallback`, which serve every method, get none, as an action with a `[Route]` alone does.
- **Routes.** The route pattern, and the prefix of each `MapGroup` the endpoint is mapped in, are constant strings: literals, `const` fields, and strings joined from them with `+` or interpolation. The generator follows the route builder back to the `WebApplication` through:
  - `MapGroup` calls, and ASP.NET Core's conventions that return the builder they are called on, such as `WithTags` or `RequireAuthorization`: the `TBuilder M<TBuilder>(this TBuilder builder, ...)` shape, which can return no other builder;
  - your own methods that return a builder, by what each `return` gives, so a fluent `app.MapGroup("/api").MapTodos().MapUsers()` works, and so does a method that returns `group.MapGroup("/v1")`. A method of a referenced assembly that returns a builder has no code to read, so it gets `MCP010`, unless it has the convention's shape;
  - local variables assigned only where they are declared;
  - `group is null ? app : group` and `group ?? app`, where `group` is a parameter of the method: each call of the method takes the branch for what it passes, `null`, an argument left out whose default is `null`, or a builder;
  - the parameters of your own methods, to every call of the method in the project. That includes extension methods such as `api.MapTodoEndpoints()`, and a method called through an interface it implements or a base method it overrides, as an app does that lists classes mapping endpoints and calls each through its interface. A method called from several places maps its endpoints at the route of each, and each of those gets a tool;
  - the callback of `app.UseEndpoints(endpoints => ...)`, which maps at the root.
- **Handlers.** A lambda, a local function, or a static or instance method. A handler may take `internal` types, such as a record declared without a modifier in `Program.cs`; its tool is then an `internal` class, which `AddMcpTools` registers as it does a public one.
- **Names.** `{Controller}` in `toolNameFormat` is the class that declares the handler: `Program` for a lambda in top-level statements, `OrderHandlers` for `OrderHandlers.GetById`. `{Action}` is the endpoint's name: the one `.WithName(...)` gives it, else `[EndpointName]` on the handler, else the name of the handler's method or local function, else one made of the HTTP method and the route, with `By` before each route value: `GET /api/orders/{id}` is `GetApiOrdersById`. `[McpExpose(ToolName = ...)]` on the handler replaces the whole tool name, and the title follows the name, as for an action. When one handler is mapped at several routes, from a method called under `/v1` and `/v2` say, each route's name starts with the words in which its prefix differs from the others': `V1GetOrder` and `V2GetOrder`, or `V1_get_order` before a `ToolName`. A name made from the route changes with the route, so give an endpoint you name in `generator.json` a `.WithName(...)`, or keep it from MCP with `[McpIgnore]` rather than an `exclude` entry.
- **Selection.** A `generator.json` entry names an endpoint as it names an action, by its class and name: `"Program"` selects every endpoint whose handler `Program` declares, and `"Program.CreateOrder"` or `"OrderHandlers.GetById"` one of them. An `include` entry selects an endpoint in either mode; `AllExceptExcluded` mode selects the endpoints no `exclude` entry names only with `"minimalApis": true`. An `include` entry that names a controller, or one of its actions, selects no endpoint: `"Orders"` meant `OrdersController` before endpoints became tools, so it does not now select the endpoints of a class `Orders`, and info message [`MCP013`](#troubleshooting) says so at the entry. Name such an endpoint by an entry no controller has, `"Orders.Reset"`, or mark it `[McpExpose]`. `[McpExpose]` and `[McpIgnore]` go on the lambda (`app.MapGet("/x", [McpIgnore] () => ...)`), the method or local function, or the class that declares it, and work as on an action and its controller, `Scope` and the hints included.
- **Descriptions.** `[McpExpose(Description = ...)]`, else `.WithDescription(...)`, else `[EndpointDescription]`, else `.WithSummary(...)`, else `[EndpointSummary]`, else `[Description]` on the handler, else the method's XML `<summary>`, else `Invokes GET /api/orders/{id}`. An argument is described by `[Description]` on its parameter, else the method's XML `<param>`.
- **Output schema.** The handler's return type, without `Task<T>` or `ValueTask<T>`, as for an action, and `[ProducesResponseType]` on the handler. A typed result names its body: `Ok<T>`, `Created<T>`, `CreatedAtRoute<T>`, `Accepted<T>` and `AcceptedAtRoute<T>` give `T`, so `Results<Ok<Order>, NotFound>` gives `Order`. Errors, such as `NotFound` or `BadRequest<T>`, do not count, and a success without a body, such as `NoContent`, lets the schema allow null. A `string`, which is sent as text, an anonymous type, which C# cannot name, `IResult`, and a typed result whose status the handler picks, such as `JsonHttpResult<T>`, give none.

### Where each argument of an endpoint is sent

A tool sends each parameter of the handler where the Minimal API binds it from ([parameter binding](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/parameter-binding)):

- `[FromRoute]`, `[FromQuery]` and `[FromBody]` decide for themselves. `[FromQuery(Name = "q")]` is sent as `q`, and `[FromRoute(Name = "productId")] int id` fills `{productId}`; the tool's argument is still `id`.
- A type the Minimal API parses from one string, through a static `TryParse`, as it does `string`, the numbers, `bool`, `Guid`, the date and time types, enums and `Uri`, fills the route value of its name, else goes to the query string. A `[TypeConverter]` does not make a type one: unlike MVC, a Minimal API never asks it.
- An array of such a type, or `StringValues`, on an endpoint mapped for GET or DELETE, goes to the query string with its key repeated, `?ids=1&ids=2`. On POST, PUT and PATCH it is the body. `System.Text.Json` cannot fill a `StringValues`, so the tool takes a `string[]` for it.
- Whether an endpoint is mapped for GET or DELETE is decided as ASP.NET Core decides it, with the HTTP methods as `MapMethods` writes them: it compares them with `GET` and `DELETE` case and all, so an endpoint mapped for `"get"` and `"post"` still reads a complex parameter from the body. The tool sends the first method upper-cased, which routing matches ignoring case.
- `HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, `CancellationToken`, and parameters with `[FromServices]` or `[FromKeyedServices]`, are no arguments: the endpoint gets them from the request and the services.
- A complex type without an attribute is a service on an endpoint mapped for GET or DELETE, as a Minimal API reads no body there and the app would not start otherwise, so it is no argument. On POST, PUT and PATCH it is the body, unless the app registered it as a service, which only the running app knows. So the generator takes for a service an interface, other than the collection interfaces `System.Text.Json` reads a body into (`IList<T>`, `ICollection<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `ISet<T>`, `IDictionary<TKey, TValue>` and `IReadOnlyDictionary<TKey, TValue>`), an abstract class, a delegate, an Entity Framework `DbContext`, and the few classes of the framework an app registers as services: `HttpClient`, and Identity's `UserManager<TUser>`, `SignInManager<TUser>` and `RoleManager<TRole>`. Any other class may be the body, the framework's included, such as `JsonPatchDocument<T>` from the JSON Patch docs, `ProblemDetails` or Identity's `LoginRequest`. Of the candidates, all are services when a `[FromBody]` parameter is the body; else one of them is the body, and several get build warning `MCP010`, as the generator cannot tell which.
- `[AsParameters]`: each member of the type is an argument of its own, named after its property: the parameters of the constructor the Minimal API creates the type with, its only public one or else its parameterless one, or else its public settable properties, each with the binding attributes of the constructor parameter and the property.
- `[FromHeader]` of a type the Minimal API parses from one string is sent as that request header, named by `[FromHeader(Name = "X-Tenant")]` or else by the parameter, and left out when the argument is null, as for an action: ⚠️ the AI chooses its value. One that names a header a tool never sets, such as `Authorization` or `X-Forwarded-For`, is no argument, and the endpoint gets the value the tool's request carries, or none; a required one the request never carries gets `MCP010`. See [Headers a tool never sets](#headers-a-tool-never-sets). An array or `StringValues` from a header is no argument when it is optional, nullable or with a default, and the endpoint gets its default; a required one gets `MCP010`. A Minimal API reads such an array one value per header line, and `HttpClient` sends the values of a header as one line.
- In code without nullable annotations (`#nullable disable`), a parameter of a reference type is optional, as ASP.NET Core takes one whose nullability it does not know for optional: the tool declares it nullable.
- A form, `[FromForm]`, `IFormFile`, `IFormFileCollection` or `IFormCollection`, gets the endpoint no tool and `MCP010`, unlike an action's `[FromForm]` values: a Minimal API endpoint that reads a form checks an antiforgery token by default, which a tool's request does not carry.

> **Mark a class of your own that the app registers as a service `[FromServices]`** in a POST, PUT or PATCH handler. The generator cannot see the registration, so when it is the only complex parameter without an attribute, it is taken for the body, and the tool asks for its properties as an argument.

An endpoint gets no tool, and build warning [`MCP010`](#troubleshooting), when the generator cannot tell its route or cannot send what it reads: a route pattern or group prefix that is not a constant, a route builder it cannot follow to the app, a handler held in a variable, a route value no parameter fills, a form (`[FromForm]`, `IFormFile`), the body as a `Stream` or `PipeReader`, a type with a `BindAsync` of its own, a required array from a header, a required header a tool never sets and its request does not carry, a body on GET or DELETE, a body it cannot tell from the services, two arguments of one name, two inputs a `[FromRoute(Name)]` or `[FromQuery(Name)]` makes read the same route or query value, and a parameter type the generated tool cannot refer to, such as a `private` class nested in the handler's.

## Configuration

### Selection Modes

| Mode | Description |
|------|-------------|
| `SelectedOnly` | Only endpoints in the `include` list are exposed (allowlist) |
| `AllExceptExcluded` | All endpoints except those in `exclude` are exposed (blocklist). Minimal API endpoints are among them only with `"minimalApis": true`; without it, only those an `include` entry names (see [Minimal API Endpoints](#minimal-api-endpoints-1)) |

### Naming Options

| Option | Description |
|--------|-------------|
| `toolNameFormat` | Format string for tool names. Supports `{Controller}` and `{Action}` placeholders. `{Controller}` is the controller that serves the action, also for an action it inherits; for a Minimal API endpoint, the class that declares its handler, and `{Action}` the endpoint's name (see [Minimal API Endpoints](#minimal-api-endpoints)) |
| `removeControllerSuffix` | When `true`, strips "Controller" from the controller name |

### Include/Exclude Patterns

- `"ProductsController"` - Include/exclude entire controller
- `"ProductsController.GetById"` - Include/exclude specific action
- `"OrderHandlers"` - Include/exclude every Minimal API endpoint whose handler the class declares, `Program` for lambdas in top-level statements
- `"OrderHandlers.GetById"` - Include/exclude one endpoint, by its name: from `.WithName(...)`, its handler method, or its HTTP method and route (`Program.GetApiOrdersById`)

An `include` entry naming a Minimal API endpoint or its class selects it in `AllExceptExcluded` mode too, unless an `exclude` entry names it as well.

Entries are case-sensitive, and the `Controller` suffix may be left out (`"Products.GetById"`). A config that selects none of the project's actions makes the build warn with `MCP006`, and one the generator cannot use as written, such as malformed JSON or an unknown `mode`, with `MCP001`; see [Troubleshooting](#troubleshooting). The file may contain comments, but not trailing commas.

An inherited action is named by the controller that serves it, as MVC names it: `ProductsController.GetAll` for the `GetAll` that `ProductsController` inherits from `CrudController<T>`. The base class's name selects nothing, since it serves no endpoint of its own.

An entry that names no controller or action of the project, such as a misspelled name or a base class's, makes the build warn with `MCP008` at the entry, in either list whatever the mode. An entry naming a controller or action that `[McpIgnore]` or an `/mcp` route keeps from MCP names something, so it gets no `MCP008`: the attribute or route decides, as always. See [Troubleshooting](#troubleshooting).

### Config file location

| MSBuild property | Default | Description |
|------------------|---------|-------------|
| `ApiToMcpConfigPath` | `Mcp\generator.json` in the project directory | The config the build adds to `AdditionalFiles`, and creates when it does not exist. The generator reads the file at this path, whatever it is named. |
| `ApiToMcpAutoCreateConfig` | `true` | `false` stops the build from creating a starter config when there is none. |

The path may be absolute or relative to the project directory, and the file may have any name, such as `Config/mcp-tools.json`. It may be set anywhere in the project, `Directory.Build.targets` included. An `AdditionalFiles` item at that path is the config, so the build does not add it a second time, and other items, such as an `openapi-generator.json`, neither keep it out nor take its place. Only when no item is at that path does the generator read the first `AdditionalFiles` item named `generator.json`, in any letter case, as for a project that lists its config by hand and turns `ApiToMcpAutoCreateConfig` off; a file such as `openapi-generator.json` is never read. When an item at that path is read, the build warns with `MCP015` at each other item named `generator.json`, which earlier versions read in its place: set `ApiToMcpConfigPath` to the one you mean. When no config is found, `MCP006` names the path to create it at. A `#` or `;` in the full path cuts it short for the generator, as the compiler reads either as the start of a comment in the `.editorconfig` the build writes for it; such a config is read only by that fallback, when it is named `generator.json`.

On Linux and other case-sensitive file systems the path is matched exactly, so a config in `mcp/` is not at the default `Mcp/generator.json`, and an `AdditionalFiles` item whose path differs from it only in case is another file, which neither keeps the configured file out nor takes its place. When the build finds no config at `ApiToMcpConfigPath` but one whose folder or file name differs from it only in letter case, it gives the generator that file and warns with `MCP101`: set `ApiToMcpConfigPath` to it, or rename it to match. It does so whether or not `ApiToMcpAutoCreateConfig` is on, writes no starter config beside it, and puts it in place of an `AdditionalFiles` item that names the missing configured path.

### Structured Output

| Option | Description |
|--------|-------------|
| `structuredOutput` | `true` (the default) gives every tool whose action returns JSON of a known type an output schema and structured content; `false` turns both off. See [Output Schema and Structured Content](#output-schema-and-structured-content). |

### Minimal API Endpoints

| Option | Description |
|--------|-------------|
| `minimalApis` | `true` makes `AllExceptExcluded` mode select every Minimal API endpoint no `exclude` entry names, as it selects actions. Left out or `false`, the default, it selects only the endpoints an `include` entry names, so updating the package exposes no endpoint you did not choose. In either mode, an `include` entry naming an endpoint or its class, and `[McpExpose]` on its handler or class, select it whatever `minimalApis` says. See [Minimal API Endpoints](#minimal-api-endpoints). |

```json
{
  "schemaVersion": 1,
  "mode": "AllExceptExcluded",
  "exclude": ["Program.ResetDatabase"],
  "minimalApis": true
}
```

Here the admin endpoint is named by `app.MapPost("/admin/reset", ...).WithName("ResetDatabase")`. A name made from the route, `Program.PostAdminReset`, would change with the route, and an `exclude` entry using it would then name nothing, which only `MCP008` would tell you while the endpoint became a tool. To keep an endpoint from MCP whatever its route, mark its handler `[McpIgnore]`.

Until a project opts in, by the switch, an `include` entry or `[McpExpose]`, its endpoints add no warning either: no `MCP010` and no `MCP006`. In `AllExceptExcluded` mode without `minimalApis` in the file, the generator lists how many endpoints it leaves out in info message `MCP012`, which an IDE shows among its messages; `"minimalApis": false` keeps them out without it. The starter `generator.json` the build creates is in `SelectedOnly` mode, where the switch selects nothing, so it does not set it.

## Attributes

### `[McpExpose]`

Forces an endpoint to be exposed as an MCP tool, regardless of configuration mode. Use `ToolName`, `Title` and `Description` to override the generated tool name, title and description.

```csharp
[McpExpose(ToolName = "GetProduct", Title = "Get a product", Description = "Retrieves a product by ID")]
public Task<Product> GetById(Guid id) { ... }
```

On a controller, it exposes all of its actions, those it inherits included. It is inherited, as reflection reads it: on a base class, it exposes every controller derived from it, and on an action, every override of it. The nearest attribute counts - the action's own, else the one on the action it overrides; the controller's own, else its nearest base class's - and it replaces the base's as a whole. An override with `[McpExpose(Destructive = true)]` therefore drops the base action's `ToolName`, `Title`, `Description` and `Scope`, while an override without an `[McpExpose]` of its own keeps all of them.

```csharp
[McpExpose]
public abstract class AdminControllerBase : ControllerBase { }

public class UsersController : AdminControllerBase   // exposed in SelectedOnly mode, every action of it
{
    [HttpGet]
    public Task<ActionResult<List<UserDto>>> GetAll() { ... }
}
```

> **A `ToolName` on a base action names the tool of every controller that inherits the action.** The MCP SDK keeps only one tool per name and drops the others without an error, so the build warns with [`MCP007`](#troubleshooting). When several controllers inherit the action, give each one's tool a name of its own by overriding the action with its own `[McpExpose(ToolName = ...)]`, or leave `ToolName` off the base action.

`Scope` overrides the scope derived from the HTTP method (see [Scope-Based Access Control](#scope-based-access-control)). Use it when the verb says something other than what the endpoint does - a search that takes its filter as a POST body and changes nothing would otherwise require `Write`:

```csharp
[McpExpose(Scope = McpScope.Read)]
[HttpPost("search")]
public Task<IEnumerable<Product>> Search([FromBody] ProductFilter filter) { ... }
```

On a controller, `Scope` applies to every action that names none of its own; an action's own `Scope` wins, and an action that sets `Scope = McpScope.None` explicitly follows its HTTP method again. Flags combine, and a combined scope requires all of them: `McpScope.Read | McpScope.Write` admits only a grant that has both.

#### Tool annotations

Every generated tool states all four [tool annotations](https://modelcontextprotocol.io/specification/2025-06-18/server/tools#tool-annotations) explicitly. A client reads a hint that is left out as its spec default - not read-only, destructive, open-world - and directories such as ChatGPT's refuse a tool that omits any of them. The generator derives them from the tool's scope and HTTP method:

| Hint | Derived value |
|---|---|
| `ReadOnly` | true when the scope is read only (a GET, or a POST with `Scope = McpScope.Read`). Never derived for PUT, PATCH or DELETE: a scope is a permission, and a loose one must not make a state-changing method look safe to run unconfirmed |
| `Destructive` | true when the tool is not read-only and is a PUT, PATCH or DELETE, or its scope includes `Delete`: the spec reserves false for purely additive updates, which of the write methods only POST makes |
| `Idempotent` | true when the tool is read-only, or for PUT and DELETE |
| `OpenWorld` | false: a generated tool calls your own API, a closed system |

Set a hint on `[McpExpose]` only where the derived value is wrong. An action's own value wins over its controller's, and a hint it does not set follows the controller, then the derivation. As with `Scope`, the nearest `[McpExpose]` replaces a base controller's as a whole: a derived controller's attribute hides every hint of its base's, including those it does not set.

```csharp
[McpExpose(Destructive = true)]           // wipes the user's progress, so a client should confirm first
[HttpPost("{id}/reset")]
public Task<ActionResult> ResetProgress(Guid id) { ... }

[McpExpose(OpenWorld = true)]             // posts to a URL the caller chooses
[HttpPost("webhooks/test")]
public Task<ActionResult> SendTestWebhook([FromBody] WebhookTest test) { ... }
```

#### Tool titles

Every generated tool has a `title`, sent as `annotations.title`. Clients show it in place of the tool name: in a connector directory listing, and when asking the user to approve a call. The Claude directory flags every tool without one.

The title is derived from the action name, split into words and read as a sentence: `LogWorkout` becomes "Log workout", `GetXRepMax` becomes "Get X rep max", and the `Async` suffix is dropped. Letters outside ASCII are kept (`GetMétéo` reads "Get météo"). With a custom `ToolName`, the title follows that name instead, because it is what the client lists: its part after the last underscore when that part is PascalCase (`Reports_GetSummary` reads "Get summary"), and the whole name otherwise (`get_report_summary` reads "Get report summary").

Set `Title` where the derived one reads badly. It is read from the action, or the base action it overrides, and never from a controller: one title cannot name every action of it.

```csharp
[McpExpose(Title = "Delete a city's forecasts")]
[HttpDelete("{city}")]
public Task<ActionResult> DeleteByCity(string city) { ... }
```

### `[McpIgnore]`

Forces an endpoint to be excluded from MCP exposure.

```csharp
[McpIgnore]
public Task<ActionResult> Delete(Guid id) { ... }
```

On a controller, it excludes all of its actions, those it inherits included. It is inherited: on a base class, it excludes every controller that derives from it, and on an action, every override of it. It wins over `[McpExpose]`.

## Tool Descriptions

Good descriptions matter for MCP — they're what the AI client reads to decide which tool to call and how to fill its arguments. Api.ToMcp pulls these from your existing XML doc comments automatically:

- `<summary>` becomes the tool's description.
- `<param name="...">` becomes that parameter's description.

```csharp
/// <summary>Gets a product by its unique identifier.</summary>
/// <param name="id">The unique identifier of the product to retrieve.</param>
[HttpGet("{id:guid}")]
public Task<ActionResult<Product>> GetById(Guid id) { ... }
```

Precedence: `[McpExpose(ToolName/Description)]` overrides → XML doc → a generic fallback (`Invokes Controller.Action` / `Parameter: name`). Titles are derived from the action name instead; see [Tool titles](#tool-titles). A Minimal API endpoint is also described by `.WithDescription(...)`, `.WithSummary(...)` and `[Description]`; see [Minimal API Endpoints](#minimal-api-endpoints).

An override without a `<summary>` of its own, or with only `<inheritdoc/>`, is described by the `<summary>` of the action it overrides, and a parameter it leaves undocumented takes that action's `<param>` for the parameter in the same position, as an override may rename it.

> **Requires XML documentation generation.** The source generator can only read doc comments when the compiler produces them. Enable it in the project that hosts your controllers, otherwise descriptions fall back to the generic values:
>
> ```xml
> <PropertyGroup>
>   <GenerateDocumentationFile>true</GenerateDocumentationFile>
>   <NoWarn>$(NoWarn);CS1591</NoWarn> <!-- optional: silence "missing XML comment" warnings -->
> </PropertyGroup>
> ```

### Request fields: DTO properties, nested objects, array items

The two rules above run at compile time. The fields *inside* an argument's type - a request DTO's properties, nested objects, array items - get their JSON schema at runtime from the MCP SDK, which reflects over the type and reads only `[Description]`. Api.ToMcp fills that gap: every such property without a `[Description]` gets its XML `<summary>` as its schema `description`, read from the `<AssemblyName>.xml` file next to the assembly that declares the property. That includes a property whose schema is the bare `true` (any value), which has no room for a description: one typed `object`, `JsonElement`, `JsonNode`, `JsonValue`, `JsonDocument` or `dynamic`, or a type written by a custom converter, whether from `[JsonConverter]` or one added to the serializer options. A property with a `[JsonConverter]` of its own gets `true` as well, even when its type is an object or a list: the SDK reads the argument with that converter, such as `"12.50 EUR"` for a `Money` property, not in the type's shape. An enum keeps the schema its converter gives it, such as the names `JsonStringEnumConverter` writes. A documented one gets `{"description": "..."}` instead, which accepts the same values.

```csharp
public class CreateWeatherForecastRequest
{
    /// <summary>Name of the city the forecast is for.</summary>
    public string City { get; set; } = "";

    /// <summary>Temperature in degrees Celsius.</summary>
    [Description("Air temperature in degrees Celsius.")] // wins over the <summary>
    public int TemperatureC { get; set; }
}
```

Precedence: `[Description]` on the property (or on the record constructor parameter it comes from) → the property's XML `<summary>` → a `[Description]` on the property's type → no description. A property inherited from a base class takes the base class's `<summary>`. `<see cref="..."/>` renders as the member's name, `<c>`, `<paramref>` and `<typeparamref>` as their text or name, `<para>` as a separator; `<inheritdoc/>` is not resolved, so a property documented only that way stays undescribed. Framework types (`System.*`, `Microsoft.*`) and the MCP SDK's own are never looked up.

This is on by default; `options.ArePropertyDescriptionsFromXmlDocs = false` in `AddMcpTools` turns it off.

> **Every project whose types appear in tool arguments or responses needs `<GenerateDocumentationFile>true</GenerateDocumentationFile>`** - not only the one with the controllers; a separate contracts project included. The compiler writes the docs to `<AssemblyName>.xml` next to the assembly, and that file has to be there at runtime:
>
> - `dotnet build` and `dotnet publish` copy the app's own `.xml` and the `.xml` of every `ProjectReference` that generates one into the output and publish folders. Verified with SDK 10.0.302 for a `net10.0` app (the demo) and a `net8.0` app; it is MSBuild's standard handling of a reference's related files (`AllowedReferenceRelatedFileExtensions` includes `.xml`), so nothing has to be added to the project.
> - The `.xml` shipped inside a NuGet **package** is *not* copied to the output by default. For DTOs that come from a package, set `<CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>` in the app's project; the SDK then copies every package's `.xml` into both the build and the publish output (verified with SDK 10.0.302).
>
> When an assembly whose types appear in a tool schema has no `.xml` next to it, the host logs **one warning per assembly at startup**, naming the assembly and the path it looked at, so a missing file shows up in the log instead of in a bare schema. A file that exists but cannot be read (cut short, malformed, locked) is logged the same way with the reason, and never stops the host: its properties simply stay undescribed.

**Responses are described the same way.** A generated tool's output schema (see [Output Schema and Structured Content](#output-schema-and-structured-content)) gets the XML descriptions of the response DTO's properties by these rules.

A hand-written `[McpServerTool]` that returns your own type is described too: the SDK builds a schema for its return type as well, and the same XML descriptions are applied to it. Clients see that schema only when the tool sets `UseStructuredContent = true`, but the return type's assembly counts either way, so without its `.xml` it is named in the startup warning.

### Server instructions

A tool description covers one tool. Guidance that spans several tools - which one to call first, what the IDs mean, what never to do - goes into the server instructions, which the client receives once when it connects. Set them through the MCP SDK's options, next to `AddMcpTools`:

```csharp
using ModelContextProtocol.Server;

builder.Services.AddMcpTools(Assembly.GetExecutingAssembly());
builder.Services.Configure<McpServerOptions>(options =>
    options.ServerInstructions = "This API manages orders. Call search_orders before get_order.");
```

The server sends them in the `initialize` result (protocol 2025-11-25) and in the `server/discover` result (2026-07-28). How a client uses them is up to the client.

## Output Schema and Structured Content

A generated tool advertises its action's success response type as the tool's `outputSchema` in `tools/list`, and returns a successful call's body as `structuredContent` next to the text content. Clients and models then know what a tool returns without guessing from a JSON blob. A failed call is unchanged: `isError: true` with the status and body as text, and no structured content (see [Error handling](#error-handling)).

### Which type

The type is decided the way ApiExplorer, and so Swagger, decides it:

- The return type without `Task<T>` / `ValueTask<T>` and `ActionResult<T>`: `ActionResult<Product>`, `Task<Product>` and `Product` all mean `Product`.
- A 2xx `[ProducesResponseType]` replaces the return type, which is how an `IActionResult` or `IResult` action names one: `[ProducesResponseType(typeof(Product), 200)]` or `[ProducesResponseType<Product>(200)]`. One without a type means the return type for 200 and 201, and no body for any other status, such as 204. Error statuses do not count.
- A 2xx `[ProducesResponseType]` on the controller applies to every action and adds to its return type, or stands in for a return type that names no body (`IActionResult`, `ActionResult`, `IResult`); the action's own declaration of the same status replaces it. Both are inherited, from base controllers and from the action an override replaces.
- A `[Produces]` that names a type declares a 200 of that type, on the action or on the controller, as a `[ProducesResponseType(typeof(Product), 200)]` in its place would: `[Produces(typeof(Product))]`, `[Produces<Product>]` or `[Produces("application/json", Type = typeof(Product))]`. `[Produces<Product>]` names no content type, which means JSON. An override's or a derived controller's `[Produces<Product>]` does not replace a base's `[Produces("text/csv")]`, though: they are different attribute classes, so MVC applies both, and such an action gets no schema.
- A `[ProducesResponseType]` or `[Produces]` whose `Type` property is set to null declares no response, as in ApiExplorer: `[ProducesResponseType(typeof(Product), 200, Type = null)]` neither replaces the return type nor the controller's 200, whatever its constructor names.
- When the success responses declare different types, the tool gets no schema.

A tool gets no schema, and returns text as before, when the success body is not reliably the JSON of a known type: `void` / `Task`, an untyped `IActionResult`, `ActionResult` or `IResult`, file results and streams, `string` (MVC writes it as `text/plain`), `object`, `JsonElement` / `JsonNode` / `JsonDocument`, `IAsyncEnumerable<T>`, a `[Produces]` or `[ProducesResponseType]` content type other than JSON, even next to JSON (`[Produces("application/json", "text/csv")]`), a `[Produces]` that sets `Order` or is a class derived from `ProducesAttribute` (the generator cannot tell which content types MVC then writes), or a type the generated code cannot reference, such as a private nested class.

A content type counts as JSON when its subtype is `json` or ends in `+json` (`application/json`, `text/json`, `application/problem+json`), so `application/x-ndjson`, whose body is many JSON values, does not.

### The schema matches what your API writes

The schema is built when the host starts, from the `System.Text.Json` options MVC writes responses with, `AddJsonOptions` included: property naming, `JsonStringEnumConverter` and the other settings you gave MVC. Structured content is the response body itself, so a client that validates it against the schema accepts it. A property with a `[JsonConverter]` of its own accepts any value, as MVC writes whatever the converter produces, such as `"12.50 EUR"` for a `Money` object; an enum's `JsonStringEnumConverter` keeps its schema. A property MVC can leave out of the body, through `DefaultIgnoreCondition` or its own `[JsonIgnore(Condition = ...)]`, is never listed as `required`, and a `DateTime` or `TimeOnly` claims no `date-time` or `time` format: those require an offset, which MVC does not write for a `DateTime` of unspecified kind, as read from a database, nor for a `TimeOnly`. A `Uri` claims no `uri` format either: that format requires an absolute URI, but MVC writes a `Uri` as the string it was made from, such as the relative `/images/1.png`. Nor does a string claim the format its DataAnnotations would give it, such as `uri` for `[Url]` or `[DataType(DataType.ImageUrl)]`, `email` for `[EmailAddress]`, or `date-time` for `[DataType(DataType.DateTime)]`: MVC checks no attribute on what it writes. Response DTO properties get their XML `<summary>` as descriptions, by the [request field rules](#request-fields-dto-properties-nested-objects-array-items). With `ReferenceHandler.Preserve`, whose `$id`/`$ref`/`$values` metadata no JSON Schema describes, every output schema accepts any value and a warning is logged at startup. With `ReferenceHandler.IgnoreCycles`, MVC writes `null` where an object would contain itself, so a response type in which an object can contain itself, such as an EF Core entity whose navigation properties lead back to it, gets an output schema that accepts any value, and a startup warning names those types. That includes a type whose only way back is nullable, such as `Category? Parent`, although its typed schema would allow that `null`. Every other type keeps its schema, and so does a back reference marked `[JsonIgnore]`, which MVC never writes.

### Successes without a body

MVC answers an action that returns `null` with `204 No Content`, and `NoContent()`, `Ok()` or `Accepted()` send no body either. Such a call returns `"structuredContent": null`, and the schema allows it, `{"anyOf": [<the type's schema>, {"type": "null"}]}`, whenever the action can send one. The generator reads the body of each action that gets an output schema to decide. Reading a body binds all of it, so it reads no other: none with `"structuredOutput": false`, and none of an action the config leaves out. The schema is the plain type only when it is proven that every success has a body: an action returning the value itself does not declare it nullable (`Product?`, `Task<Product?>`), and every value the action's own `return` statements produce is

- a not-null value by the compiler's flow analysis, such as `return product;` after a null check or `new Product { ... }`;
- an `ObjectResult` helper given such a value (`Ok(product)`, `CreatedAtAction(..., product)`), whose status, when the action sets it (`StatusCode(201, product)`), is a constant other than 204 or 205, which never carry a body; or
- an error (`NotFound()`, `BadRequest(...)`, `Problem()`, `StatusCode(404)`, ...).

Anything else makes the schema allow null: `NoContent()`, `Ok()`, `return null`, a maybe-null value, a task returned from another method, a helper method, a redirect, any `IResult` (`Results.NoContent()`, but also `Results.Ok(product)`), an action without nullable annotations, and a `[ProducesResponseType(204)]` declared next to the typed success. So does a value from code compiled without nullable annotations, such as an older library's `Find()`: the compiler treats it as not-null without knowing, so it proves nothing, even when held in a local and checked for null first. Allowing null when the action never sends it only costs precision; the other way round, the call would fail.

```csharp
[HttpGet("{id:guid}")]
public ActionResult<Product> GetById(Guid id)   // output schema: Product
{
    var product = Find(id);
    if (product is null)
        return NotFound();
    return product;
}

[HttpGet("cheapest")]
public ActionResult<Product> GetCheapest(string category)   // output schema: Product or null
{
    var product = FindCheapest(category);
    if (product is null)
        return NoContent();
    return product;
}
```

`null` is valid structured content: protocol `2026-07-28` allows any JSON value there. A client that takes it for missing structured content, as MCP Inspector 2.11.0 does in its modern mode, reports an error instead; see [What to check](#what-to-check).

### Clients on an older protocol

Before protocol version `2026-07-28`, an output schema had to describe an object and structured content had to be one. For a client that negotiates an older version, the MCP SDK sends any other schema (an array, a number, or one that also allows null) wrapped as `{"type": "object", "properties": {"result": <schema>}, "required": ["result"]}`, and the content as `{"result": <value>}`. An object schema is sent as it is.

### Turning it off

Set `"structuredOutput": false` in `generator.json`, and every generated tool goes back to text-only results. Do this when the API serializes with Newtonsoft.Json (`AddNewtonsoftJson`): the schema follows `System.Text.Json` and cannot see Newtonsoft's attributes and settings, such as a `[JsonProperty]` name, `[Newtonsoft.Json.JsonIgnore]` or a `StringEnumConverter`, so a client that validates the structured content against the schema can reject the result.

The host logs a warning at startup when MVC writes responses with Newtonsoft.Json while a generated tool has an output schema. A tool's request sends no `Accept` header, so MVC writes its response with the first JSON formatter in `MvcOptions.OutputFormatters`; the warning comes when that is Newtonsoft's `NewtonsoftJsonOutputFormatter`, or a class derived from it, rather than `System.Text.Json`'s `SystemTextJsonOutputFormatter`. It names the generated tools that have an output schema, the first 10 and how many more. Those of Minimal API endpoints are among them, as nothing at runtime tells them from the tools of controllers' actions, but their schemas are right: an endpoint writes its response with `System.Text.Json` whatever MVC uses. An app whose named tools are all endpoints' can ignore the warning.

## Who Sees Which Tools

A caller is listed only the tools of endpoints they may use. There is nothing to set up: the list follows the access rules your endpoints already have.

```csharp
[ApiController]
[Route("api/[controller]")]
public class OrdersController : ControllerBase
{
    // Listed for every caller
    [HttpGet]
    public Task<List<Order>> GetAll() { ... }

    // Listed for signed-in callers
    [HttpGet("mine")]
    [Authorize]
    public Task<List<Order>> GetMine() { ... }

    // Listed for admins
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    public Task<IActionResult> Delete(Guid id) { ... }
}
```

One `app.MapMcpEndpoint("mcp")` serves everyone, each with their own list. The list only hides a tool; your API protects it. A client that calls a hidden tool by its name gets your API's own refusal, such as `HTTP 403: Forbidden`.

### Which rules count

- `[Authorize]`, with or without roles, a policy or authentication schemes, on an action, a controller or a Minimal API handler, and attributes derived from it
- `.RequireAuthorization(...)` on a Minimal API endpoint, a route group or `MapControllers()`
- attributes that implement `IAuthorizationRequirementData`
- your app's fallback policy, for an endpoint without a rule of its own
- MVC's authorization filters: `AuthorizeFilter`, and each of your own that implements `IAuthorizationFilter` or `IAsyncAuthorizationFilter`
- `[AllowAnonymous]` and `.AllowAnonymous()`, which lift the rules of ASP.NET Core
- your own middleware, where it refuses the tool's request

Anything else that refuses a request runs only when the tool is called, so it hides no tool: an action or endpoint filter, `RequireHost`, or the code of the action. [Scopes](#scope-based-access-control) hide none either, as a client has to see a tool to [ask the user for its scope](#scope-challenges).

### How a rule is checked

The app asks itself. When a client lists the tools, it sends a request for each of them through your pipeline, in process, with [the credentials of a call](#what-the-tools-request-carries). Your middleware, sign-in and authorization treat it as they treat the call, and it stops right before your endpoint, which never runs. A tool whose request gets that far is listed.

- **The request** has the tool's method and its endpoint's metadata, but no body and no arguments. Its path is the tool's route and `/mcp-tool-list`, such as `DELETE /api/orders/{id}/mcp-tool-list`. ⚠️ So a middleware that guards a path has to guard what starts with it, as `StartsWithSegments` does: one that compares the whole path does not hide the tool.
- **The host's request logs, metrics and traces** leave it out, unlike a logging middleware such as `UseHttpLogging`. ASP.NET Core's rate limiter does not count it, and its output cache does not keep it.
- **A redirect** to another path, as to a sign-in page, is a refusal.
- **A handler, filter or middleware that throws** hides the tool, and the app logs a warning.

⚠️ **Middleware, authorization handlers and authorization filters run once for each tool whenever a client lists the tools.** Keep them quick. One that does something about each request, such as to write an audit log, count requests or lock an account after refusals, has to leave these requests out:

```csharp
using Api.ToMcp.Runtime;

app.Use(async (context, next) =>
{
    await next(context);
    if (!context.IsMcpToolListing())
    {
        await WriteAuditLogAsync(context);
    }
});
```

⚠️ **A rule that needs the call's arguments hides its tool from everyone**, as the list has no arguments to check it with. An authorization handler that lets in only the owner of the order in the route is such a rule. Have it let the list through:

```csharp
using Api.ToMcp.Runtime;

public class OwnerHandler(IHttpContextAccessor httpContextAccessor) : AuthorizationHandler<OwnerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnerRequirement requirement)
    {
        if (httpContextAccessor.HttpContext?.IsMcpToolListing() == true)
        {
            // Every signed-in user may own an order
            if (context.User.Identity?.IsAuthenticated == true)
            {
                context.Succeed(requirement);
            }

            return;
        }

        // The rule itself, for every call
    }
}
```

`IsMcpToolListing` is true only for a request that stops before your endpoint, so this opens no call. The rest of the policy still counts: with `RequireRole("Admin")` next to the requirement, only admins see the tool.

⚠️ **With `allowAnonymous: true`, a caller without a token sees only the tools of endpoints open to anonymous callers.** If all your endpoints require sign-in, that list is empty, and nothing asks the caller to sign in. Leave `allowAnonymous` off, so the MCP endpoint asks itself; see [OAuth Sign-In](#oauth-sign-in-claudeai-chatgpt-mcp-inspector).

An [invoker of your own](#custom-http-invocation) does not send the list's requests, so if it signs the API request in as someone else, such as a service account, the list does not know. The headers that the invoker's `HttpClient` and its message handlers add do count. The handlers run once for the whole list, on a `GET` of `/mcp-tool-list`, so a header made for one request alone, such as a signature of its path, does not fit the list's.

Hand-written `[McpServerTool]` tools call no endpoint, so they are listed for everyone, unless you turn on the MCP SDK's own `AddAuthorizationFilters()`.

⚠️ **If your code renames generated tools, keep them recognizable**, or they count as hand-written: a tool of yours that wraps one has to pass on its `Metadata`, as the SDK's `DelegatingMcpServerTool` does, and a list filter of yours that changes the names has to be registered before `AddMcpTools`.

## Scope-Based Access Control

Api.ToMcp supports optional scope-based access control for MCP tools. Scopes are mapped from HTTP methods:

| Scope  | HTTP Methods       |
|--------|-------------------|
| Read   | GET, HEAD, OPTIONS |
| Write  | POST, PUT, PATCH   |
| Delete | DELETE             |

### Default Behavior

By default, **no scope checking is performed** - all generated tools are accessible.

### Enabling Scope Validation

To enable scope validation, configure a claim-to-scope mapper:

```csharp
using Api.ToMcp.Abstractions.Scopes;

builder.Services.AddMcpTools(Assembly.GetExecutingAssembly(), options =>
{
    options.ClaimName = "permissions"; // JWT claim name
    options.ClaimToScopeMapper = claimValue =>
    {
        var scope = McpScope.None;
        if (claimValue.Contains("read")) scope |= McpScope.Read;
        if (claimValue.Contains("write")) scope |= McpScope.Write;
        if (claimValue.Contains("delete")) scope |= McpScope.Delete;
        return scope;
    };
});
```

### How It Works

1. MCP request arrives with JWT containing claims
2. The configured `ClaimName` is read from the user's claims
3. `ClaimToScopeMapper` converts the claim value to `McpScope`
4. If the tool's required scope (based on HTTP method) isn't granted, the call returns `isError: true` with the reason as its text, such as `Insufficient scope. Required: Write, Granted: Read`. With [OAuth sign-in discovery](#oauth-sign-in-claudeai-chatgpt-mcp-inspector) on, the MCP endpoint answers such a call with a `403` scope challenge instead; see [Scope challenges](#scope-challenges)

### Example JWT Claim

```json
{ "permissions": "mcp:read mcp:write" }
```

This grants `Read` and `Write` scopes but not `Delete`.

## OAuth Sign-In (Claude.ai, ChatGPT, MCP Inspector)

A client that signs a user in, such as a Claude.ai or ChatGPT connector or the MCP Inspector, does not take a token you paste. It finds where to sign in through OAuth Protected Resource Metadata ([RFC 9728](https://datatracker.ietf.org/doc/html/rfc9728)), as the [MCP authorization spec](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization) requires:

1. The client calls the MCP endpoint without a token and gets `401` with `WWW-Authenticate: Bearer resource_metadata="https://api.example.com/.well-known/oauth-protected-resource/mcp"`.
2. It reads that document: the `resource` (the MCP endpoint's URL), the `authorization_servers` and the `scopes_supported`.
3. It signs the user in at your authorization server, asking for those scopes and for a token for that resource.
4. It calls the MCP endpoint again with the token. The tools forward the token to your API, as with any other token.

Set `ResourceMetadata` and Api.ToMcp sets this up with the MCP SDK's own authentication scheme. Your app still validates the tokens; Api.ToMcp issues none. The authorization server is yours to choose: one the clients you target can register with, through Client ID Metadata Documents, Dynamic Client Registration, or a client you register for them by hand.

```csharp
using System.Reflection;
using Api.ToMcp.Abstractions.Scopes;
using Api.ToMcp.Runtime;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using ModelContextProtocol.Authentication;

const string authority = "https://login.example.com/";    // your authorization server, the issuer of the tokens
const string mcpResource = "https://api.example.com/mcp";  // the public URL of the MCP endpoint

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.Audience = mcpResource;  // accept only tokens issued for this server
        options.MapInboundClaims = false; // keep the "scope" claim under its own name
    });
builder.Services.AddAuthorization();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost);

builder.Services.AddMcpTools(Assembly.GetExecutingAssembly(), options =>
{
    options.ScopeNames[McpScope.Read] = "mcp:read";
    options.ScopeNames[McpScope.Write] = "mcp:write";
    options.ScopeNames[McpScope.Delete] = "mcp:delete";

    options.ClaimName = "scope";
    options.ClaimToScopeMapper = claimValue => claimValue
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Aggregate(McpScope.None, (granted, scope) => granted | scope switch
        {
            "mcp:read" => McpScope.Read,
            "mcp:write" => McpScope.Write,
            "mcp:delete" => McpScope.Delete,
            _ => McpScope.None
        });

    options.ResourceMetadata = new ProtectedResourceMetadata
    {
        AuthorizationServers = [authority],
        ResourceName = "Products API"
    };
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.UseMcpLoopPrevention();
app.MapControllers();
app.MapMcpEndpoint("mcp");

app.Run();
```

What each part does:

- **`ResourceMetadata`** turns sign-in discovery on. It is the SDK's `ProtectedResourceMetadata`, so every RFC 9728 field is there. List the issuer of your tokens in `AuthorizationServers`; the startup log warns when it is empty. Left `null`, the default, the MCP endpoint stays as it was.
- **`resource`** is the MCP endpoint's URL, taken from the request: `https://api.example.com/mcp`. The client checks it against the URL it connects to, so behind a proxy that terminates TLS the app has to see the public scheme and host: use forwarded headers as above, configured to trust your proxy, or set `ResourceMetadata.Resource`. The `resource_metadata` address in the challenges is taken from the request too.
- **`ScopeNames`** names the OAuth scope that grants each `McpScope` flag. `scopes_supported` lists the names of the scopes your generated tools require, in the order Read, Write, Delete: an API with no tool that requires Delete does not list `mcp:delete`. Set `ResourceMetadata.ScopesSupported` yourself to list other scopes. The startup log warns about a scope the tools require that has no name.
- **`ClaimToScopeMapper`** decides what a token grants, as in [Scope-Based Access Control](#scope-based-access-control). With it, a refused tool call becomes a [scope challenge](#scope-challenges).
- **`MapMcpEndpoint`** signs the caller in through the SDK's scheme (`McpAuthenticationDefaults.AuthenticationScheme`, `McpAuth`) and requires a signed-in caller. That scheme serves the metadata and sends the `401` challenge. To read the token, it forwards to the scheme named `Bearer`, which is `JwtBearerDefaults.AuthenticationScheme`, whatever the app's default scheme is, cookies included. If your token scheme has another name, point it there: `builder.Services.Configure<McpAuthenticationOptions>(McpAuthenticationDefaults.AuthenticationScheme, options => options.ForwardAuthenticate = "MyScheme");`. The startup log shows an error when that scheme is not registered.
- **`UseAuthentication`** serves the metadata document, and **`UseAuthorization`** sends the `401`. Both are needed.

#### Who the MCP endpoint lets in

The MCP endpoint never lets in a caller your app's own authorization would refuse there. It requires all of these:

- a caller signed in through the SDK's scheme, so even policies that allow anonymous callers do not turn sign-in off;
- your app's default authorization policy;
- your app's fallback policy, when it has one.

Both policies come from your `IAuthorizationPolicyProvider` on each request, so a custom provider works as it does for the rest of the app. A policy that names its own authentication schemes is met only through them: a fallback tied to an API-key or certificate scheme still needs that credential, and the bearer token alone does not meet it. A policy that names none is met by the caller the SDK's scheme signed in. A caller the policies refuse gets `403`; one who is not signed in gets the SDK's `401` challenge.

The endpoint has to apply the two policies itself. ASP.NET Core applies the fallback policy only to endpoints without authorization metadata, and `[Authorize]` stops bringing in the default policy once a policy object is on the endpoint.

The rest of your app's authentication stays as it was: its default and challenge schemes do not change, and an app with a single scheme and no default keeps that scheme as its default after the SDK's scheme is added. Your API's endpoints still answer a missing token with their own `401`. An app with no scheme of its own gets no SDK scheme either, so it cannot become the default of the whole app; the MCP endpoint then fails, and the startup log says why. Do not also call the SDK's `AddAuthentication().AddMcp()`: `AddMcpTools` adds that scheme.

The token reaches your API in process, so the same `JwtBearer` options validate it there: an `Audience` of the MCP endpoint's URL is what the API checks too.

### Scope challenges

With `ClaimToScopeMapper` set, the MCP endpoint answers a `tools/call` that the caller's scope does not allow before the tool runs, with the challenge the MCP spec describes:

| Caller | Response |
|---|---|
| Signed in, but the token lacks a scope the tool requires, or the `ClaimName` claim | `403` with `WWW-Authenticate: Bearer error="insufficient_scope", scope="mcp:read mcp:write", resource_metadata="...", error_description="Insufficient scope. Required: Write, Granted: Read"` |
| Not signed in, which reaches a tool only with `allowAnonymous: true` | `401` with `WWW-Authenticate: Bearer resource_metadata="...", scope="mcp:read"` |

`scope` names every scope the tool requires, and the named scopes the token already grants. A 2025-11-25 client asks for the challenge's scopes alone, so without them its new token would lose the scopes it had. A scope named for several flags is named once. A client that supports step-up authorization signs the user in again for those scopes and repeats the call; others report the error. The app logs the refusal as a warning from `Api.ToMcp.Runtime.Middleware.McpScopeChallenge`.

The check has to run before the tool. The MCP SDK sends the response status of a tool call before it runs the tool, at once for a protocol version before `2026-07-28` and after 250 ms from then on, so the tool itself can no longer change it. The endpoint reads the `tools/call` request first, as the SDK reads it, in the charset its content type names, and each generated tool names its scope in `[McpRequiredScope]` (see [Generated Code Example](#generated-code-example)). The tool still checks its scope when it runs.

These calls still get an `isError: true` result with the reason, as without sign-in discovery:

- a call to a tool that requires a scope with no `ScopeNames` entry, because a challenge naming only some of the scopes would send the user to sign in for too little;
- a call to a hand-written tool, which names no scope;
- a call whose body is larger than 1 MiB, which the endpoint does not read ahead of the SDK, so no request holds more than that in memory first and none goes to disk;
- every refused call when `ResourceMetadata` is not set.

### Listing the tools before signing in

`MapMcpEndpoint("mcp", allowAnonymous: true)` lets a client connect and list the tools without a token: those of endpoints [open to anonymous callers](#who-sees-which-tools). The metadata is still served, and a caller who sends a token is still signed in through the SDK's scheme, so the tools see that user. With `ClaimToScopeMapper` set, a tool call without a token gets the `401` challenge above, so the client signs the user in on the first call. Without it, nothing asks for a token.

⚠️ A tool of an endpoint that requires sign-in, with `[Authorize]` or a fallback policy, is not listed before the user signs in, so this fits an API whose endpoints are open and whose tools are guarded by scopes alone.

⚠️ This needs the default stateless session mode. In a stateful mode (`HttpServerSessionMode.Stateful`, or `StatefulForInitializeClients` for clients that send `initialize`), the SDK ties a session to the user who started it. A client that starts one without a token and signs in when a tool call asks for it then gets `403` for the signed-in retry in that session. `MapMcpEndpoint` logs a warning for anonymous access with discovery on and a stateful mode.

### Checking it

```bash
curl -i -X POST https://api.example.com/mcp
curl https://api.example.com/.well-known/oauth-protected-resource/mcp
```

The first prints the `401` and its `WWW-Authenticate` header, the second the metadata. In Claude.ai or ChatGPT, add the endpoint's public HTTPS URL as a custom connector; the client finds the sign-in itself, and your authorization server has to accept the client's registration and redirect URI. For a local app, a tunnel gives the public URL; see the [demo](demo/README.md#testing-with-claude-web--chatgpt-web). The MCP Inspector starts the same sign-in when the endpoint answers `401` and you passed no `--header`; see [Auth and scopes](#auth-and-scopes).

## How Tools Call Your API

A generated tool calls its action by running a request through your app's own request pipeline, inside the process. The host builds that pipeline when it starts, from the middleware of every startup filter and of your `Program.cs`, and the tool runs the very pipeline the server runs for every request it receives. So the tool's request passes every middleware a request sent to the server passes, in the same order: forwarded headers, host filtering, exception handling, HTTPS redirection, authentication, authorization, routing and MVC filters among them. Nothing goes over a socket, and there is no address to configure.

The request is addressed as the MCP request was:

| | |
|---|---|
| Scheme, host and path base | The MCP request's, as your app saw them after its forwarded-headers middleware, so the app routes, filters and redirects the tool's request as it did the MCP request. The part of the path base that `Map` or `UsePathBase` took from the MCP request's path is put back in front of the path, so the request takes the same branch; one from `X-Forwarded-Prefix` or the IIS application stays its path base |
| Connection | The MCP request's: the client's address and port, the server's, the client certificate, and a [Windows sign-in](#windows-sign-in) |
| Method, path, query string and body | The tool's: a JSON body, or the `[FromForm]` arguments as a form; see [Where each argument is sent](#where-each-argument-is-sent) |
| Headers | `Authorization`, copied from the MCP request unless it is a [Windows sign-in](#windows-sign-in), `X-MCP-Internal-Call: true`, and the `[FromHeader]` arguments, then the `DefaultRequestHeaders` of the invoker's `HttpClient` and what its message handlers set; see [What the tool's request carries](#what-the-tools-request-carries). Behind IIS out of process, also the MCP request's `MS-ASPNETCORE-TOKEN`; see [Under IIS](#under-iis) |

It gets its own `HttpContext`, `RequestServices` scope and `TraceIdentifier`, and starts in an execution context of its own, as a request the server receives does. It also gets what ASP.NET Core's hosting gives such a request, through hosting's own instruments: the log entries `Request starting` and `Request finished`, a server span of its own, a child of the tool call's `Activity`, and its place in the metrics `http.server.request.duration` and `http.server.active_requests`. Each marks it with `api_to_mcp.tool_request`, so dashboards and log searches count it with no change and can still tell it apart; see [Correlating Tool Calls with API Logs](#correlating-tool-calls-with-api-logs). The server's checks of a connection, such as Kestrel's connection middleware, its connection limits and the TLS handshake, do not apply: the request runs on the MCP request's connection, which already passed them. Native IIS modules do not run for it, and the Windows user IIS authenticated does not reach it; see [Under IIS](#under-iis). Hosting's `EventSource` counters, such as `total-requests` in `dotnet-counters`, do not count it. The server's limits of a single request do apply, as [below](#the-servers-limits); a request they refuse gets no hosting log, span or metric, as Kestrel's refusal gets none.

What Kestrel decides about a request it serves holds for the tool's request too:

- An exception your API lets escape before the response starts is answered with a bare `500`, or with the status a `BadHttpRequestException` carries, such as the `413` of a body over an action's `[RequestSizeLimit]` or the server's `MaxRequestBodySize`.
- What the app wrote to `Response.BodyWriter` is sent when it ends, flushed or not.
- Reading or writing the body synchronously throws, unless the server's `AllowSynchronousIO` option or the request's `IHttpBodyControlFeature` allows it.
- The response headers are read-only once the response has started.

A redirect is followed as `HttpClient` follows one, up to 50 times: a `303` turns the request into a `GET` without a body, as a `300`, `301` or `302` does a `POST`, and a `307` or `308` keeps the method and the body. It is followed only when it leads back into the app: to the scheme, host and port of the tool's request, under any path base a proxy or the server gave the MCP request. The next request then keeps `Authorization`, which `HttpClient` drops on every redirect. Any other redirect comes back as it is, as an error result such as `HTTP 302: Found`, and nothing is sent to its `Location`.

The tool sends the request through the invoker's `HttpClient`, and its message handlers run around the request as they do around one they send to a server (see [Custom HTTP Invocation](#custom-http-invocation)). The client applies its `Timeout`, 100 seconds unless you configure it, and fails a call that outlasts it as it fails any other. Canceling the call ends it at once, even when your action does not watch `HttpContext.RequestAborted`, as long as the client's message handlers pass the cancellation token on; the request is aborted, and finishes and is cleaned up in the background. A handler that sends the request on without the token keeps the call waiting for your action, past the `Timeout` too, as it would keep waiting for a server.

The request carries the MCP request's connection, so a rate limiter partitioned by client address or connection counts it against the same client, which still holds the MCP request. With a per-address concurrency limit of 1, every tool call gets `429`, and a per-address window counts each tool call twice. Give the tool's requests a partition of their own for each client, as [Telling a tool's request apart](#telling-a-tools-request-apart) shows.

The request never leaves the process. `AddMcpTools` gives the invoker's client a primary handler that refuses every request, so no handler of the client sends it anywhere, whatever host the MCP request names, which is the client's to set (https://github.com/Kebechet/Api.ToMcp/issues/48). When the client cannot serve the request in process, because code that ran after `AddMcpTools` took away the filter that adds the handler serving it, or registered an `IHttpClientFactory` of its own, the tool serves the request in process without the client, and the log has a warning once the host has started; see [Custom HTTP Invocation](#custom-http-invocation). The host builds the pipeline when it starts: a tool called before then, or in a host that is no ASP.NET Core web host, fails with an `InvalidOperationException` that says so, and a host that started without building the pipeline logs an error once it has started; see [Troubleshooting](#troubleshooting). Before 3.0, a tool could send its request to your API's address instead; see [Migrating from 2.x](#migrating-from-2x).

### Telling a tool's request apart

The tool's request carries `IMcpToolRequestFeature`, which the invoker sets on the request's own features. No client can send it, unlike the `X-MCP-Internal-Call` header, so your code can rely on it, in a rate limiter's partition, a middleware or a logger:

```csharp
using Api.ToMcp.Runtime;

if (context.IsMcpToolRequest())
{
    var toolName = context.Features.Get<IMcpToolRequestFeature>()!.ToolName;
}
```

`ToolName` is the name of the tool whose call sent the request, as the MCP client called it, or the tool a request of [the tool list](#how-a-rule-is-checked) is about. It is `null` only when code of your own calls the invoker outside a tool call, which includes work a tool call started, such as a task or a timer, once that call has ended. The MCP endpoint refuses a request that carries the feature; see [What the tool's request carries](#what-the-tools-request-carries).

A rate limiter that covers the MCP endpoint, such as a global one, counts the MCP request against the client already, so give the tool's requests a partition of their own for each client, keyed by the mark and the client's address:

```csharp
using System.Threading.RateLimiting;
using Api.ToMcp.Runtime;

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var address = context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
        var partitionKey = context.IsMcpToolRequest() ? "mcp-tool:" + address : address;

        return RateLimitPartition.GetConcurrencyLimiter(partitionKey, _ => new ConcurrencyLimiterOptions { PermitLimit = 1 });
    });
});

var app = builder.Build();
app.UseRateLimiter();
```

Do not leave the tool's requests without a limiter: a client that drops its MCP request frees its permit while the tool's request keeps running, so the client could run any number of them at once.

When only your API's endpoints are limited, with `RequireRateLimiting` or `[EnableRateLimiting]`, the MCP request holds no permit, so the client's own partition needs no change: the tool's request counts against the client as its own request to the API does. If you want the tool's requests in a partition of their own anyway, key it by the tool and the client together, such as `ToolName` and the address, never by `ToolName` alone, which every client would share.

### The server's limits

The limits the server holds a single request to hold the tool's request too, as they hold the same request sent to the server. The server is the one the host runs, the `IServer` it starts, not one whose options are configured: a `TestServer` under `WebApplicationFactory` holds the request to no limit, though the web host configures Kestrel's options there as well.

| Server | Limits that hold the tool's request |
|---|---|
| Kestrel | `KestrelServerOptions.Limits`: `MaxRequestLineSize` (8 KB), `MaxRequestHeadersTotalSize` (32 KB), `MaxRequestHeaderCount` (100) and `MaxRequestBodySize` (30,000,000 bytes) |
| IIS in process | `IISServerOptions.MaxRequestBodySize` (30,000,000 bytes). IIS's request filtering in `web.config`, its `maxAllowedContentLength`, `maxUrl`, `maxQueryString` and header limits, and the limits HTTP.sys takes from the registry under IIS hold a request outside the app, so they do not apply |
| HTTP.sys | `HttpSysOptions.MaxRequestBodySize` (30,000,000 bytes). The limits HTTP.sys takes from the registry, such as `MaxFieldLength` and `MaxRequestBytes`, do not apply |
| `TestServer`, or a server of another kind | None |

The tool's request is an HTTP/1.1 request, as `HttpContext.Request.Protocol` tells the app, and Kestrel's limits measure it as `HttpClient` writes one:

- The request line is the method, the target and `HTTP/1.1`, separated by spaces and ended by a line break. The target is the path and the query string, percent-encoded as sent, such as `/api/users/a%40b?q=x%20y`, without a path base that a proxy gave the MCP request through a header such as `X-Forwarded-Prefix`.
- Each header is one line of its name, `: ` and its values separated by `, `, ended by a line break. Every header counts, `Host`, `X-MCP-Internal-Call`, `Authorization`, the `DefaultRequestHeaders` of the invoker's `HttpClient`, the headers its message handlers set and the body's `Content-Type` and `Content-Length` among them; the empty line that ends them does not.

A request at a limit passes. One that is a byte or a header over is answered before the app sees it, as Kestrel answers it, without a body: `414` for the request line and `431` for the headers. The tool returns `HTTP 414: URI Too Long` or `HTTP 431: Request Header Fields Too Large` as its error result, and the refusal is logged at `Debug`, the level Kestrel logs its own at, under the category `Api.ToMcp.Runtime.Services.InProcessApiPipeline`.

The body is held to the server's `MaxRequestBodySize` unless an action's `[RequestSizeLimit]` or `[DisableRequestSizeLimit]` sets another limit for it. Reading a larger body throws a `BadHttpRequestException`, which is answered `413` unless the app handles it.

### Windows sign-in

With ASP.NET Core's `AddNegotiate()` on Kestrel, a tool runs as the Windows user who signed in to the MCP endpoint. The sign-in belongs to the connection, which the tool's request shares. The `Negotiate` token itself is not copied, as it works only once.

⚠️ **The MCP endpoint has to require sign-in**, or nothing asks the client to sign in: tools that need it stay hidden, and their calls get `401`. It does if your app has a fallback policy that requires sign-in. Otherwise, map it in a group that does:

```csharp
app.MapGroup("").RequireAuthorization().MapMcpEndpoint("mcp");
```

If Negotiate is not your default scheme, name it: `RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = NegotiateDefaults.AuthenticationScheme })`.

⚠️ **Do not use it behind a proxy that sends the requests of several users over one connection.** Your app would take one user for another.

- **NTLM** needs nothing else.
- **Kerberos** signs in each request on its own, so a tool that requires sign-in gets `401` and is not listed, until your app keeps the sign-in for the connection:

  ```csharp
  builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme)
      .AddNegotiate(options => options.PersistKerberosCredentials = true);
  ```
- **A tool called outside an MCP request** has no connection, so no user.

⚠️ A browser signs in to Windows by itself, for any page that asks. Other sites cannot call the MCP endpoint as your user, as long as your CORS policy does not let them in.

### Under IIS

Behind IIS out of process, the ASP.NET Core Module forwards every request to Kestrel with its pairing token in the header `MS-ASPNETCORE-TOKEN`, and `UseIISIntegration`, which the default host turns on there, answers `400` to a request without it. The tool's request carries the token of the MCP request, which counts toward Kestrel's header limits, as on the request the module forwards. A tool called outside an MCP request has no token to carry, so it gets `HTTP 400: Bad Request`.

The Windows user IIS authenticated does not reach the tool's request, so an action that needs Windows authentication is not served through a tool:

- Out of process, the module passes each request's user as a token handle in `MS-ASPNETCORE-WINAUTHTOKEN`, which `UseIISIntegration` closes once it has read it, so the tool's request comes without a user, and IIS's `Windows` scheme challenges it with `401`.
- In process, IIS's `Windows` authentication handler reads the user from the request IIS gave the app and throws on the tool's request, so the tool gets `HTTP 500` wherever that handler runs: when an action challenges the request, and on every call once `AddAuthentication(IISServerDefaults.AuthenticationScheme)` makes it the default scheme, which `UseAuthentication` runs for each request.

## Base URL Resolution

A tool's request takes the scheme, host and path base of its MCP request (see [How Tools Call Your API](#how-tools-call-your-api)). When it has no MCP request to take them from, it takes them from a base URL: when code of your own calls the tool or the invoker outside an MCP request, such as in a background service; when a stateful session runs its tool calls without their requests (see [When the link breaks](#when-the-link-breaks)); and when the MCP request has no `Host`. The base URL only names the request to your app, which sees its scheme and host as the request's. Nothing is sent there: the request runs in process like any other.

The base URL comes from `ISelfBaseUrlProvider`. The default implementation, `DefaultBaseUrlProvider`, which `AddMcpTools` registers, takes:

1. The `McpTools:BaseUrl` configuration value, if set (e.g. in `appsettings.json`), as given. A path in it, such as `/v1` in `https://api.example.com/v1`, goes in front of the tool's route, for `UsePathBase` or `Map` to take.
2. Otherwise the first `https://` address the server is bound to, and without one the first `http://` address, with a wildcard host (`+`, `*`, `0.0.0.0`, `[::]`) named `localhost`: a container bound to `http://+:8080` names the request `http://localhost:8080/...`. A unix socket's or a named pipe's address, such as `http://unix:/run/app.sock` or `http://pipe:/name`, names no host, and is skipped.

It resolves the address once. With neither, as under `TestServer`, which is bound to no address, `GetBaseUrl()` throws an `InvalidOperationException` that says to set `McpTools:BaseUrl`, and the tool call fails.

Set `McpTools:BaseUrl` when the bound address is not how your app should see the request: an `http://` address that `UseHttpsRedirection` redirects, which comes back as an error result such as `HTTP 307: Temporary Redirect`; a host that a restricted `AllowedHosts` answers with `400`; or an absolute URL your API builds from the request, with `Url.Link`, `LinkGenerator` or for pagination, which should name your public address:

```json
{
  "McpTools": {
    "BaseUrl": "https://api.example.com"
  }
}
```

**Providing your own resolver** — register a replacement after `AddMcpTools` (the last registration wins):

```csharp
builder.Services.AddMcpTools(Assembly.GetExecutingAssembly());
builder.Services.AddSingleton<ISelfBaseUrlProvider, MyBaseUrlProvider>();
```

```csharp
public sealed class MyBaseUrlProvider : ISelfBaseUrlProvider
{
    public string GetBaseUrl() => "https://api.example.com";
}
```

## Custom HTTP Invocation

Every generated tool depends on `IMcpHttpInvoker`, the contract that actually performs the API call. The default implementation (`McpHttpInvoker`), which only `AddMcpTools` creates, runs the request in process (see [How Tools Call Your API](#how-tools-call-your-api)), forwards the incoming `Authorization` header, adds the `X-MCP-Internal-Call` loop-prevention header, and runs scope validation via `BeforeInvokeAsync`.

```csharp
public interface IMcpHttpInvoker
{
    Task<CallToolResult> GetAsync(string route, CancellationToken ct = default);
    Task<CallToolResult> PostAsync(string route, string? jsonBody, CancellationToken ct = default);
    Task<CallToolResult> PutAsync(string route, string? jsonBody, CancellationToken ct = default);
    Task<CallToolResult> PatchAsync(string route, string? jsonBody, CancellationToken ct = default);
    Task<CallToolResult> DeleteAsync(string route, CancellationToken ct = default);

    // Called by each generated tool before its API call.
    // Validates scope only when a scope mapper is configured (see Scope-Based Access Control).
    Task BeforeInvokeAsync(McpScope requiredScope, CancellationToken ct = default);
}
```

You rarely need to implement this yourself, but you can substitute it — for example to stub calls in tests — by registering your own implementation after `AddMcpTools`. One that calls another server is shown in [Migrating from 2.x](#migrating-from-2x).

The tool of an action with `[FromHeader]` or `[FromForm]` parameters sends request headers or a form, which these methods cannot carry. It builds an `McpHttpRequest` and sends it through `IMcpHttpRequestInvoker`, which extends `IMcpHttpInvoker` and which the default invoker implements:

```csharp
public interface IMcpHttpRequestInvoker : IMcpHttpInvoker
{
    // The request's Method, Route, JsonBody or FormBody (application/x-www-form-urlencoded), and Headers.
    Task<CallToolResult> SendAsync(McpHttpRequest request, CancellationToken ct = default);
}
```

An invoker of your own that implements only `IMcpHttpInvoker`, such as a decorator, keeps working: such a tool calls its method for the HTTP method when the call carries no header and no form, as when an optional header is left out, and otherwise returns an error result that names `IMcpHttpRequestInvoker`. The app logs a warning from `Api.ToMcp.Runtime.Services.McpRequestInvokerCheck` at the first call of such a tool through each such invoker. Implement `IMcpHttpRequestInvoker` as well to serve those calls. Its `McpHttpRequest` holds the headers, the JSON body or the form, in `FormCulture` the culture the form's numbers and dates are written in, and in `HeaderArguments` the argument each header comes from, for an error result to name; the default invoker answers a header the app trusts from its proxy with such an error result, as [Headers a tool never sets](#headers-a-tool-never-sets) says, and names the culture of a form as [Limitations](#limitations) says.

The invoker's `HttpClient` is the named client `IMcpHttpInvoker`. Configure it by that name, before or after `AddMcpTools`, as in `services.AddHttpClient(nameof(IMcpHttpInvoker)).AddHttpMessageHandler(...)`. The invoker sends every call through it, so its `Timeout`, its `DefaultRequestHeaders` and its message handlers apply to every call: a handler added with `AddHttpMessageHandler` to set an API key, `AddStandardResilienceHandler` with its retries, timeouts and circuit breaker, a logger added with `AddLogger`, the handlers `ConfigureHttpClientDefaults` gives every client, as .NET Aspire's service defaults give `AddStandardResilienceHandler`, the handlers another package adds to every client through an `IHttpMessageHandlerBuilderFilter`, such as Sentry's, which by default reports each request that gets a `5xx` response as an error event of its own, and the client factory's own logging, which logs a request served in process as `Sending HTTP request GET https://...`, as any other. A default header does not replace a header the request carries: `Authorization` from the MCP request, `X-MCP-Internal-Call` and the `[FromHeader]` arguments keep their values, and a default `Authorization` reaches your action when the MCP request had none.

`AddMcpTools` adds the handler that serves the request in process below every other handler of the client, the factory's logging handlers and those of `AddLogger` included, right above the primary handler. Your handlers run outside it, in their order: each sees the request before it is served and its response after. One that retries runs the request through your app again, whatever its method: `AddStandardResilienceHandler` does so after a `5xx`, `408` or `429` response, up to 3 times. It also cancels each attempt after 10 seconds and tries it again, and fails the whole call after 30 seconds with Polly's `TimeoutRejectedException`, within the client's default `Timeout` of 100 seconds. Its circuit breaker opens once at least 10% of at least 100 attempts within 30 seconds got such a response or failed, and then for 5 seconds every tool call through this client fails with Polly's `BrokenCircuitException`, also those your API would answer: the tool throws it, so the MCP client gets `An error occurred invoking '<tool>'.` instead of your API's answer. To keep the resilience handlers that `ConfigureHttpClientDefaults` gives every client, such as .NET Aspire's `AddStandardResilienceHandler`, off the tool's request, remove them from this client with `services.AddHttpClient(nameof(IMcpHttpInvoker)).RemoveAllResilienceHandlers()`, available from Microsoft.Extensions.Http.Resilience 9.2.0 and marked experimental, so suppress `EXTEXP0001` where you call it. A redirect back into the app is followed inside the pipeline, below your handlers, as `SocketsHttpHandler` follows one below them when it follows redirects itself, so a handler sees the request once and gets the last response. The primary handler never runs: `AddMcpTools` puts one in its place that refuses every request, so a primary handler you set with `ConfigurePrimaryHttpMessageHandler`, such as a `TestServer` handler, or one `ConfigureHttpClientDefaults` sets for every client, never gets a request. The client serves only the requests the invoker marks as its own, and refuses any other with an `InvalidOperationException`: a request your own code sends through it, or one of an invoker of your own registered as a typed client with `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>()`, which takes this client's name. Give such a client a name of its own, as in `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>("MyInvoker")`. The handler that serves the request comes from an `IHttpMessageHandlerBuilderFilter` that `AddMcpTools` registers ahead of the others, and code that runs after `AddMcpTools` can take it away: `services.RemoveAll<IHttpMessageHandlerBuilderFilter>()`, or `services.Replace(...)` with a filter of your own, which removes the first filter registered. An `IHttpClientFactory` of your own registered after `AddMcpTools`, as a test may register one to stub outgoing calls, creates the invoker's client itself, and its handlers cannot be checked, so the client counts as one without that handler, even when your factory hands the call on to the default one. A tool then still serves its request in process, never through the primary handler, but without the client: its message handlers and `DefaultRequestHeaders` do not apply, its `Timeout` does, and once the host has started the log has a warning from `Api.ToMcp.Runtime.Services.McpToolsStartupCheck` that names the cause. The check builds the client's handlers then, rather than before the server starts, so a primary handler that needs the started server, as `TestServer.CreateHandler()` does, can be created. To keep the handlers, register a filter of your own with `services.TryAddEnumerable(...)` instead of `Replace`, turn the factory's logging off with `services.ConfigureHttpClientDefaults(http => http.RemoveAllLoggers())` instead of `RemoveAll`, and stub outgoing calls with `services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(...))` instead of a client factory of your own. `AddMcpTools` alone creates the invoker: `services.AddHttpClient<IMcpHttpInvoker, McpHttpInvoker>()`, which registers it again as a typed client, makes every tool call fail with an `InvalidOperationException` that says to remove that call.

### Error handling

The invoker methods return a `CallToolResult`. When the invoked API returns a non-success (non-2xx) status, that result has **`isError: true`** with the status code and body as its content — so the AI client knows the call failed (and can react — e.g. re-authenticate on a `401`) rather than treating an error payload as a valid result. This is done by conditioning on the status, not by throwing, since an HTTP status is an expected outcome. An exception your API lets escape before its response starts comes back as Kestrel would answer it, with a bare `500` or the status of a `BadHttpRequestException`, and the app logs the exception. A redirect that does not lead back to the address the tool called comes back as it is, such as `HTTP 302: Found`. A call that gets no status still surfaces as an exception, which the MCP server likewise reports as `isError: true`: a request your API aborts, one whose response fails after it started, one that outlasts the client's `Timeout`, and one the host has built no pipeline for.

## Correlating Tool Calls with API Logs

A tool call reaches your API as two requests: the MCP client's `POST /mcp`, and the request the tool runs for your controller, such as `GET /api/products/{id}`, [in process](#how-tools-call-your-api). Each has its own `HttpContext.TraceIdentifier`, logged as `RequestId`, and its own server span, but the tool's request's span is a child of the tool call's `Activity`, so both belong to one W3C trace, with nothing to switch on, and no correlation ID has to be built by hand.

### What the tool's request carries

| Header | Where it comes from |
|---|---|
| `Authorization` | Copied from the MCP request, when it parses as an authentication header, except a `Negotiate` token; see [Windows sign-in](#windows-sign-in) |
| `X-MCP-Internal-Call: true` | Added by the invoker, so that with `UseMcpLoopPrevention` a tool's request to any path under `/mcp` is refused; see below |
| The action's `[FromHeader]` headers | The tool's arguments; see [Where each argument is sent](#where-each-argument-is-sent) |
| `Accept-Language` | With a form, when the MCP request ran `UseRequestLocalization`: the culture it picked for the MCP request, which the tool writes the form's numbers and dates in, so that the app reads the form in it; see [Limitations](#limitations). Such a tool's request also runs in the MCP request's UI language, while a tool's request without a form runs in the app's default |
| The client's `DefaultRequestHeaders`, and the headers its message handlers set | The invoker's `HttpClient`. A default header never replaces one the request already carries; see [Custom HTTP Invocation](#custom-http-invocation) |

No other header is copied: not `X-Correlation-ID`, `X-Request-ID`, cookies, the client's own `Accept-Language`, `User-Agent`, `X-Forwarded-For` or `X-Forwarded-Host`. The request still carries the MCP request's connection, so `HttpContext.Connection.RemoteIpAddress` is the client's address; see [How Tools Call Your API](#how-tools-call-your-api). The forwarding headers that `UseForwardedHeaders` reads under their default names, and the method override headers `UseHttpMethodOverride` reads, are among the [headers a tool never sets](#headers-a-tool-never-sets), and a call that would send a header under a name the app gives `ForwardedHeadersOptions` or `CertificateForwardingOptions` in its services gets an error result, so no tool argument changes the client's address, the scheme, the host or the method that way. Names the app passes straight to that middleware, and the form field `UseHttpMethodOverride` can read, stay out of sight; see that section. If your API logs a correlation ID taken from a header of its own, the tool's request has none unless a message handler of the invoker's client sets it; use the trace ID, or have the client send the ID as W3C `baggage` and read it with `Activity.Current?.GetBaggageItem(...)`, which returns it in both requests.

`X-MCP-Internal-Call` is loop prevention, not a security boundary: any client can send it, and the API serves such a request as usual (with `UseMcpLoopPrevention`, only the MCP endpoint and paths under `/mcp` refuse it), so never let it skip authentication or authorization. To tell a tool's request apart from a direct API call, for example in a middleware that adds it to the log scope, use `HttpContext.IsMcpToolRequest()`, which no client can fake; see [Telling a tool's request apart](#telling-a-tools-request-apart).

Loop prevention keeps a tool from starting an MCP request inside a tool call. The endpoint `MapMcpEndpoint` maps refuses a tool's request, with `400` and `MCP endpoints cannot be called internally to prevent loops.`, with or without `UseMcpLoopPrevention`, at whatever pattern it is given, route parameters included, and wherever `UseRouting` sits in the pipeline. `UseMcpLoopPrevention` refuses a request that carries `X-MCP-Internal-Call`, as every tool's request does, on any path under `/mcp`, as it always has, which covers an endpoint mapped there with the SDK's `MapMcp` directly, which does not look for the feature. With it, the endpoint `MapMcpEndpoint` maps also refuses a request that carries the header, whoever sent it.

### Logs

The default host already puts `TraceId`, `SpanId` and `ParentId` on the scope of every log entry, and ASP.NET Core adds `RequestPath` and `RequestId`. The entries of the tool's request get the same, as those of a request the server receives: your API route as its `RequestPath`, a `RequestId` and a `SpanId` of their own, and the tool call's span as their `ParentId`. Their scope also holds `api_to_mcp.tool_request: true`. ASP.NET Core's request log, `Request starting` and `Request finished` (event ids 1 and 2 of the category `Microsoft.AspNetCore.Hosting.Diagnostics`), logs the tool's request too, in that scope. Two defaults get in the way: the console logger leaves scopes out, and the templates' `"Microsoft.AspNetCore": "Warning"` drops that request log. In `appsettings.json`:

```json
{
  "Logging": {
    "LogLevel": {
      "Microsoft.AspNetCore.Hosting.Diagnostics": "Information"
    },
    "Console": {
      "FormatterName": "simple",
      "FormatterOptions": { "IncludeScopes": true }
    }
  }
}
```

Keep `FormatterName`: without it, `FormatterOptions:IncludeScopes` has no effect. `builder.Logging.AddSimpleConsole(o => o.IncludeScopes = true)` does what the `Console` part does, in code, and `"FormatterName": "json"` writes `TraceId`, `SpanId` and `RequestId` as fields of the entries in each log entry's `Scopes` array instead.

A failed call of the demo's `Products_GetById`, abridged: the `ConnectionId` scope and some entries are left out, among them the four the invoker's `HttpClient` logs under `System.Net.Http.HttpClient.IMcpHttpInvoker`, from `Start processing HTTP request GET ...` to `End processing HTTP request after ...`, and the `HTTP GET ...` scope it puts on the entries logged while the request runs, `InProcessApiPipeline`'s among them. The two entries in the middle are ASP.NET Core's request log of the tool's request, with a `SpanId` of its own, the MCP request's as its `ParentId`, and the marker in its scope.

```
info: Microsoft.AspNetCore.Hosting.Diagnostics[1]
      => SpanId:4b28ad1f505a8341, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:0000000000000000 => RequestPath:/mcp RequestId:0HNQ3OTICATR7:00000001
      Request starting HTTP/1.1 POST http://localhost:5344/mcp - application/json 141
info: Microsoft.AspNetCore.Hosting.Diagnostics[1]
      => SpanId:bed12b1a93c68243, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:4b28ad1f505a8341 => RequestPath:/api/products/d0000000-0000-0000-0000-000000000000 RequestId:0HNQ3OTIDVIKG api_to_mcp.tool_request:true
      Request starting HTTP/1.1 GET http://localhost:5344/api/products/d0000000-0000-0000-0000-000000000000 - - -
info: Microsoft.AspNetCore.Hosting.Diagnostics[2]
      => SpanId:bed12b1a93c68243, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:4b28ad1f505a8341 => RequestPath:/api/products/d0000000-0000-0000-0000-000000000000 RequestId:0HNQ3OTIDVIKG api_to_mcp.tool_request:true
      Request finished HTTP/1.1 GET http://localhost:5344/api/products/d0000000-0000-0000-0000-000000000000 - 404 - application/problem+json;+charset=utf-8 25.6663ms
info: Api.ToMcp.Runtime.Services.InProcessApiPipeline[0]
      => SpanId:4b28ad1f505a8341, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:0000000000000000 => RequestPath:/mcp RequestId:0HNQ3OTICATR7:00000001
      Served the tool's API request GET http://localhost:5344/api/products/d0000000-0000-0000-0000-000000000000 in process with 404 in 31.5829 ms.
warn: Api.ToMcp.Runtime.Services.McpHttpInvoker[0]
      => SpanId:4b28ad1f505a8341, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:0000000000000000 => RequestPath:/mcp RequestId:0HNQ3OTICATR7:00000001
      MCP HTTP call failed with status 404: {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"traceId":"00-7b1d0571716e37fffd8e3d8d8c322bc2-bed12b1a93c68243-00"}
info: ModelContextProtocol.Server.McpServer[2065726448]
      => SpanId:4b28ad1f505a8341, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:0000000000000000 => RequestPath:/mcp RequestId:0HNQ3OTICATR7:00000001
      "Products_GetById" completed. IsError = True.
info: Microsoft.AspNetCore.Hosting.Diagnostics[2]
      => SpanId:4b28ad1f505a8341, TraceId:7b1d0571716e37fffd8e3d8d8c322bc2, ParentId:0000000000000000 => RequestPath:/mcp RequestId:0HNQ3OTICATR7:00000001
      Request finished HTTP/1.1 POST http://localhost:5344/mcp - 200 - text/event-stream 69.6422ms
```

The demo's controller logs nothing of its own. An entry your controller logs during the tool's request carries the scope and the `SpanId` of that request's `Request starting`.

To find the tool's request of a tool call:

1. Find the call by its tool name. The MCP SDK logs `"<tool name>" completed. IsError = <True|False>.` (category `ModelContextProtocol.Server.McpServer`, with `ToolName` and `IsError` as fields), and Api.ToMcp logs the method, URL, status and duration of the tool's request (category `Api.ToMcp.Runtime.Services.InProcessApiPipeline`). Both log at `Information`, which the templates keep, in the scope of the `POST /mcp` request.
2. Take the `TraceId` of that entry.
3. Search for it. The entries whose scope holds `api_to_mcp.tool_request`, with your API route as their `RequestPath`, are the tool's request: ASP.NET Core's request log of it and your controller's own entries.

Code that wants the trace ID itself, to put it in its own messages or responses, reads `Activity.Current?.TraceId` from `System.Diagnostics`; it is the same in the MCP request and the tool's.

Match on `TraceId`, not on `SpanId` or `ParentId`. The tool's request logs a `SpanId` of its own, and as its `ParentId` the `SpanId` of the tool call: the MCP request's, as above, or its `tools/call` span's when the MCP SDK's `ActivitySource` is listened to (see [OpenTelemetry](#opentelemetry)).

`POST /mcp` finishes with `200` even when the tool failed, because the failure is `isError: true` inside the JSON-RPC result. Look for `IsError = True` and the invoker's `MCP HTTP call failed with status ...` warning instead. When the API answers with a ProblemDetails body, as `[ApiController]` does for `NotFound()` or `Problem()`, its `traceId` is `00-<trace ID>-<span ID>-<flags>`, and it reaches the MCP client in the error text: a user who reports a failed call can hand you the trace ID.

### OpenTelemetry

With tracing on, the link shows as one trace. Add the packages `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http` and an exporter, such as `OpenTelemetry.Exporter.OpenTelemetryProtocol`:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddSource("Experimental.ModelContextProtocol") // optional: a span per MCP request, named after the tool
        .AddOtlpExporter())
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddOtlpExporter());
```

A call of `Products_GetById` is then one trace:

```
POST mcp/                              server   the MCP request
└─ tools/call Products_GetById         server   only with AddSource("Experimental.ModelContextProtocol")
   └─ GET api/Products/{id:guid}       server   the tool's request, with api_to_mcp.tool_request = true
      └─ (spans your API starts)
```

The tool's request gets the server span a request the server receives gets: hosting's `Microsoft.AspNetCore.Hosting.HttpRequestIn`, from the `ActivitySource` and the `DiagnosticListener` hosting uses, so `AddAspNetCoreInstrumentation()` records it, names it after its route, and sets its tags and status as for any request, its `Filter` and `EnrichWithHttpRequest` included. Its parent is the tool call's span: `tools/call`, or `POST mcp/` without the MCP SDK's source. It carries the tag `api_to_mcp.tool_request = true`, which a sampler can read, as the span is created with it. Code in the request reaches the span as in any request, with `HttpContext.Features.Get<IHttpActivityFeature>()`, and a span your controller, or a library it calls, starts, such as a database query or an outgoing `HttpClient` request, is a child of it.

The tool's request is measured as a request the server receives, with hosting's own instruments of the meter `Microsoft.AspNetCore.Hosting`, which `AddAspNetCoreInstrumentation()` in `WithMetrics` listens to: `http.server.request.duration`, with its route, status and `error.type`, and `http.server.active_requests`. Its duration carries `api_to_mcp.tool_request = true` beside the tags your middleware adds through `IHttpMetricsTagsFeature`, so a dashboard can leave the tools' requests out or show them alone. `http.server.active_requests` carries only the method and the scheme, as for every request. On .NET 9 and later, `DisableHttpMetrics()`, `[DisableHttpMetrics]` and `IHttpMetricsTagsFeature.MetricsDisabled` leave its duration out, as they do any request's. Hosting's `EventSource` counters (`requests-per-second`, `total-requests`, `current-requests` and `failed-requests` of the `Microsoft.AspNetCore.Hosting` event source) do not count it, as ASP.NET Core keeps that source internal.

A call the client cancels aborts its request, which is logged, measured and ends its span when your action ends, with the status `499` when its response had not started, as Kestrel answers the request of a client that went away. An exception your action lets escape gives its request `500`, or the status of a `BadHttpRequestException`, and its type as `error.type`, as on Kestrel.

`Experimental.ModelContextProtocol` is the MCP SDK's `ActivitySource`, and its name says the SDK may still change it. With that `AddSource`, when the request's `params._meta` carries a `traceparent`, the `tools/call` span continues that trace context instead, and is only linked to the `POST mcp/` span. A client that sends it in the same trace as its `traceparent` header still gets every span in one trace. A client that sends only `_meta.traceparent` gets the tool call and the tool's request in its own trace and `POST mcp/` in another, joined by that link; the tool call's log entries follow the `tools/call` span, so their `TraceId` still matches the tool's request's.

### When the link breaks

With `HttpServerTransportOptions.PerSessionExecutionContext = true` and a stateful session (`SessionMode = HttpServerSessionMode.Stateful`, `StatefulForInitializeClients` for clients that send `initialize`, or the older `Stateless = false`), every tool call runs in the context of the session's `initialize` request. The MCP SDK marks the option obsolete, and the default stateless mode ignores it. The tool's request then joins the trace of that `initialize` request, and the invoker's log entries carry its `RequestId`. That request's `HttpContext` is gone by then, so the tool's request is addressed at the [base URL](#base-url-resolution), carries no connection of the client and no `Authorization` header, and with scope validation on every call is refused with `Scope validation needs the HTTP request of the tool call, and the call runs outside one, ...`. The host logs a startup warning when the option is set this way. Leave the option at its default, `false`.

## Limitations

- **Minimal API endpoints as the code maps them.** The generator reads the endpoints at build time (https://github.com/Kebechet/Api.ToMcp/issues/11), so it does not find one mapped in a referenced assembly. These route builders get `MCP010`, as the generator cannot tell their routes at build time: one a library hands to your code, such as a Carter module's; one held in a field or a property; a variable assigned more than once; a conditional other than a parameter's null check, such as `versioned ? app.MapGroup("/v1") : app`; and what a referenced assembly's method returns, unless it has the shape of ASP.NET Core's conventions. It reads `.WithName`, `.WithDescription` and `.WithSummary` only when chained to the `Map*` call, not from a later statement or from a route group, and does not read `.Produces<T>()`. It cannot see which types the app registers as services; see [Where each argument of an endpoint is sent](#where-each-argument-of-an-endpoint-is-sent).
- **One route per action.** MVC serves an action at every route and HTTP method its attributes give it. Its tool takes the first method a tool sends, in the order of the routes, `GET` for `[HttpHead] [HttpGet]` and `PUT` for `[AcceptVerbs("HEAD", "PUT", "POST")]`, and calls it at the first route serving that method with a template of its own, else at the controller's route: `[HttpGet(Name = "find")] [Route("{id}")]`, which MVC serves for GET at both, is called at `{id}`. Of a controller with several `[Route]` attributes, it takes the first. A value that MVC binds from another route alone never reaches the action through the tool: with `[ApiController]`, `[HttpGet("by-id/{id}")] [HttpGet("by-slug/{slug}")] Get(int? id, string? slug)` gets a tool that calls `by-id/{id}` and sends `slug` in the query string, where MVC does not read it. Info [`MCP014`](#troubleshooting) reports such a route when it serves the HTTP method the tool sends; give it an action of its own to make it a tool. A value only a route of another method names, as `[HttpPost("{id}/{slug}")]` next to `[HttpGet("{id}")]`, is lost to the `GET` tool too, as `[ApiController]` reads it from the route all the same, and is not reported. See https://github.com/Kebechet/Api.ToMcp/issues/61.
- **No file uploads.** An action with a parameter that is or holds an `IFormFile`, `IFormFileCollection` or `IFormCollection` gets no tool and `MCP009`, unless MVC reads that parameter from the JSON body. `[FromForm]` values are sent as an `application/x-www-form-urlencoded` form, to actions only: a Minimal API endpoint that reads a form gets `MCP010`, and an action whose `[Consumes]` takes only `multipart/form-data` gets `MCP009`. See [Where each argument is sent](#where-each-argument-is-sent).
- **Form values and the request's culture.** MVC reads a form with the culture the API request runs under, and the tool writes numbers and dates in the culture of the tool call, the MCP request's. Without `UseRequestLocalization` both are the server's culture, so they match, and the tool sends the form as it is. With it, the app picked the MCP request's culture from the client's `Accept-Language`, a culture cookie or a `?culture=` query value, so a tool's request with a form carries `Accept-Language` naming that culture, which the app reads when its `RequestCultureProviders` include `AcceptLanguageHeaderRequestCultureProvider`, as the defaults do. The query string, the route and headers are read with the invariant culture, so they are not affected.
  - With `UseRequestLocalization`, a call whose own request would pick another culture for a form whose text depends on it, one with a date or a number with anything but digits, such as `1.5` or `-12`, gets an error result before any request: an `Accept-Language` argument, `[FromHeader(Name = "Accept-Language")]`, or a `culture` or `ui-culture` query value, that names anything but the MCP request's culture, a list with quality values included. Left out, the action gets the MCP request's culture, in `Accept-Language` too. A form of text alone, or of numbers of digits alone such as `12`, reads the same in every culture, so the argument is sent as it is, as it always is without `UseRequestLocalization`.
  - The app does not read the `Accept-Language` when its providers leave out the `Accept-Language` one, such as `RequestCultureProviders = [new QueryStringRequestCultureProvider()]`: a client whose culture comes from the MCP endpoint's `?culture=`, a cookie or a header of the app's own then gets the app's default culture for the tool's request, which reads `1.5` written in `en-US` as `15` without an error.
  - It does not cover a culture the app picks from anything else in the tool's request: a route value that `RouteDataRequestCultureProvider` reads, a query key of a `QueryStringRequestCultureProvider` set up with other keys, or a provider of the app's own that reads an argument. Such an action reads its form in the culture the AI names.
  - The MCP request's culture is one the app supports, as it picked it. An MCP endpoint that runs outside `UseRequestLocalization` while the API runs inside it, as in a `UseWhen` branch, gives the tool no culture of the app's to name: the tool writes the form in the server's culture, and the app reads it in the culture it picks for the tool's request, its default.
  - A date is written in the culture's calendar, which may not hold it: the Persian calendar of `fa-IR` and other cultures starts in 622, and the Umm al-Qura one of `ar-SA` spans 1900 to 2077. Such a date returns an error result without calling the API, `The argument 'a' holds a date that the tool cannot write in the calendar of the MCP request's culture, ...`, also for 0001-01-01, the date a property the AI leaves out gets.
- **Antiforgery filters added globally.** An action whose `[ValidateAntiForgeryToken]`, `[AutoValidateAntiforgeryToken]` or `[RequireAntiforgeryToken]` the generator sees, on the action or its controller, gets no tool for a form, as its token check refuses every tool's request. One added as a global filter, `options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute())`, it cannot see: such an action keeps its tool, and every call gets `HTTP 400`.
- **API versioning is partial.** URL-segment versioning (`[Route("api/v{version:apiVersion}/[controller]")]`) is supported — the concrete version from `[ApiVersion]` is baked into the generated route (defaulting to `1.0` if the attribute is absent), so each tool targets a fixed version. Query-string (`?api-version=`) and header/media-type versioning are **not** sent by the generated tools, so those rely on the API's default version.

## Debugging & Inspecting Your Tools

You don't need Claude, ChatGPT or another AI client to see what the generator produced. The official [MCP Inspector](https://github.com/modelcontextprotocol/inspector) connects to any MCP server: point it at your running app and it shows each tool exactly as a client receives it, and calls it against your API. The commands below were checked with Inspector 2.11.0, which declares Node.js 22.19 or later. They ask for `@latest` because on an older Node a bare `npx @modelcontextprotocol/inspector` runs the deprecated v1 instead, which prints `@modelcontextprotocol/inspector v1 is deprecated` and lacks some of the flags used here. On such a Node, `@latest` still runs; npm only prints `npm warn EBADENGINE Unsupported engine` for the Inspector and for `undici` when it installs them.

### Connecting

The endpoint URL is the app's address plus the pattern passed to `MapMcpEndpoint`, and the transport is Streamable HTTP. Run the app on plain HTTP and start the Inspector with that URL:

```bash
dotnet run --urls http://localhost:5080
npx @modelcontextprotocol/inspector@latest --transport http --server-url http://localhost:5080/mcp
```

The Inspector opens in the browser at `http://127.0.0.1:6274` with the connection filled in. Where it cannot open a browser, open the full URL it prints, which carries the `MCP_INSPECTOR_API_TOKEN` the page asks for. Turn on the server's connection switch, open the **Tools** tab, pick a tool (listed by its title, with its name beneath), fill in its arguments and press **Execute Tool**. The result shows the text content and, under **Structured Output**, the structured content.

**HTTPS.** The Inspector runs on Node, which does not trust the ASP.NET Core development certificate, so an `https://localhost` URL fails with `fetch failed` (cause: `self-signed certificate`). Inspect over HTTP as above, or export the certificate (only the certificate, not its key) and let Node trust it:

```bash
dotnet dev-certs https --export-path ./aspnetcore-dev.pem --format Pem
NODE_EXTRA_CA_CERTS=./aspnetcore-dev.pem npx @modelcontextprotocol/inspector@latest --transport http --server-url https://localhost:5001/mcp
```

### From the command line

The same package has a CLI that prints the raw JSON, which suits scripts and CI:

```bash
npx @modelcontextprotocol/inspector@latest --cli http://localhost:5080/mcp --method tools/list
npx @modelcontextprotocol/inspector@latest --cli http://localhost:5080/mcp --method tools/call --tool-name Products_GetById --tool-arg id=a1b2c3d4-e5f6-7890-abcd-ef1234567890
```

- The transport is inferred from a URL ending in `/mcp`; for another pattern add `--transport http`.
- `--tool-arg` converts each value to the type the tool's input schema declares: numbers and booleans are parsed (`days=3` is a number), and an object or array argument is parsed as JSON, `--tool-arg 'request={"city":"Brno","temperatureC":21}'`. Anything else stays a string. `--tool-args-json` passes the arguments verbatim instead.
- A call whose result is an error exits with code `5`. `--format json` prints one JSON object, with the whole output under a `result` key of its own; that is the CLI's envelope, separate from the `{"result": ...}` wrapping of structured content described below.
- `tools/list` also prints a schema portability summary, and `--strict` its details. The usual warnings are nullable properties written as a type array, `"type": ["string", "null"]`: valid JSON Schema, which a client that allows one type per property may reject or simplify.

### What to check

| Look at | What it tells you |
|---|---|
| The tool list | One tool per selected action [the caller may use](#who-sees-which-tools), named by `toolNameFormat`, plus every hand-written `[McpServerTool]`. If one is missing, see [A tool is missing](#a-tool-is-missing). |
| `description`, and each argument's | The `<summary>` and `<param>` text, which is what the model reads. `Invokes Controller.Action` or `Parameter: name` is the generic fallback: the XML comment is missing or the project does not generate XML docs. See [Tool Descriptions](#tool-descriptions). |
| `title` and `annotations` | The title derived from the action name, and the read-only, destructive, idempotent and open-world hints derived from the scope and HTTP method. See [Tool annotations](#tool-annotations) and [Tool titles](#tool-titles). |
| `inputSchema` | One property per route, query, header, form and body parameter. A request DTO's properties carry their XML `<summary>` as `description`; see [Request fields](#request-fields-dto-properties-nested-objects-array-items). |
| `outputSchema` | The action's response type. A tool without one returns text only; see [Which type](#which-type). |
| A call's `structuredContent` | The response body as JSON, next to the same body as text. |
| A call with `isError: true` | `HTTP <status>: <reason> - <body>` is your API's own answer, for example `HTTP 404: Not Found - {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,...}`. `An error occurred invoking '<tool>'.` means the tool threw instead; see [A call fails](#a-call-fails). |

The Inspector negotiates protocol `2025-11-25` unless told otherwise, so a tool whose result is not an object, such as a list or a body that can be `null`, shows its `outputSchema` and `structuredContent` wrapped in `{"result": ...}` (see [Clients on an older protocol](#clients-on-an-older-protocol)). Add `--protocol-era modern` to negotiate `2026-07-28` and see them unwrapped. In that mode Inspector 2.11.0 rejects a success without a body: the server sends `"structuredContent": null`, which the schema allows and protocol `2026-07-28` permits, as structured content "can be any JSON value (object, array, string, number, boolean, or null)" ([specification](https://github.com/modelcontextprotocol/modelcontextprotocol/blob/5f5440bb26a62e2cf3440b92da5a667efa03b267/docs/specification/2026-07-28/server/tools.mdx#L498)). The Inspector's own check takes `null` for no structured content ([`structured == null`](https://github.com/modelcontextprotocol/inspector/blob/074b8108f340590268f2900741403755e923a11c/core/mcp/toolOutputValidation.ts#L29-L35)) and reports `declares an output schema but returned no structured content`. That is a limitation of the client, not an error of the server. The TypeScript SDK's 2.x client tests for a missing value only and validates `null` against the schema ([client.ts](https://github.com/modelcontextprotocol/typescript-sdk/blob/fcef852f6cdafea07f36cf6fae69b37c8adf85be/packages/client/src/client/client.ts#L2446-L2455), v2.3.1), while its 1.x client rejects it as the Inspector does ([index.ts](https://github.com/modelcontextprotocol/typescript-sdk/blob/ff07b001194fe60ee9deb2121cf119057565796d/src/client/index.ts#L732-L738), 1.32.1). The default mode shows the same call as `{"result": null}`.

### Auth and scopes

The list holds the tools of endpoints the caller may use; see [Who Sees Which Tools](#who-sees-which-tools). Scopes are checked when a tool is called, not when the list is built. To list and call tools behind auth, send the header your API expects; the generated tools forward it to the API call:

```bash
npx @modelcontextprotocol/inspector@latest --cli http://localhost:5080/mcp --header "Authorization: Bearer <token>" --method tools/call --tool-name Products_GetAll
```

The web UI takes the same `--header` flag, and needs it at launch: a session started with a server URL is read-only, so a header cannot be added in the UI afterwards. If your API uses JWT bearer authentication (`AddAuthentication().AddJwtBearer()`), `dotnet user-jwts create --claim "permissions=mcp:read" -o token`, run in the API project, prints a token the app accepts in the Development environment.

If your app requires authentication on the MCP endpoint itself, such as through a fallback authorization policy, `tools/list` already needs `--header`. Without it the endpoint answers `401`, and the CLI reports `auth_required` and exits with code `3`; in an interactive terminal the Inspector tries to start an OAuth sign-in instead. That sign-in finds your authorization server only when the endpoint serves the protected resource metadata; see [OAuth Sign-In](#oauth-sign-in-claudeai-chatgpt-mcp-inspector).

A refused call comes back as `isError: true`:

| Situation | Result text | Where the reason is |
|---|---|---|
| No scope validation, and the API refuses the call | `HTTP 401: Unauthorized` | In the result |
| Scope validation on, no token | `User is not authenticated. Scope validation requires authentication.` | In the result |
| The token has no `ClaimName` claim | `Claim 'permissions' not found. Required scope: Read` | In the result |
| The claim grants too little | `Insufficient scope. Required: Write, Granted: Read` | In the result |
| A stateful session with `PerSessionExecutionContext = true`, or a tool called outside an HTTP request | `Scope validation needs the HTTP request of the tool call, and the call runs outside one, ...` | In the result, and a startup warning; see [When the link breaks](#when-the-link-breaks) |

A scope rejection comes back like a failed API call, as an error result whose text is the reason: the scope the tool requires, the scope the caller was granted, or the claim it lacks, never the token or the claim's value. The app logs the same reason as a warning from `Api.ToMcp.Runtime.Services.McpHttpInvoker`: `MCP tool call refused by scope validation: <reason>`. `IMcpHttpInvoker.BeforeInvokeAsync` still throws an `UnauthorizedAccessException`; a call filter that `AddMcpTools` adds to the MCP server turns the default invoker's into that result. See [Scope-Based Access Control](#scope-based-access-control).

With [OAuth sign-in discovery](#oauth-sign-in-claudeai-chatgpt-mcp-inspector) on, the three middle rows are HTTP responses instead of results: no token gets a `401` challenge, and a missing claim or too little scope a `403` `insufficient_scope` challenge, with the reason in its `error_description`. See [Scope challenges](#scope-challenges).

### A tool is missing

- The caller may not use its endpoint: a tool behind `[Authorize(Roles = "Admin")]` is listed for admins only. List the tools with the token of a user who may; see [Who Sees Which Tools](#who-sees-which-tools). ASP.NET Core logs which requirement refused the caller, at level `Information`, in the category `Microsoft.AspNetCore.Authorization`.
- The app does not serve its endpoint, or an older version of this package generated it, or an authorization handler or a middleware failed. The app logs a warning that the tool is `not listed`; see [Troubleshooting](#troubleshooting).
- The Inspector lists what the running app registered. After changing `generator.json` or an attribute, rebuild, restart the app and connect again.
- The `generator.json` the package creates on the first build is `SelectedOnly` with an empty `include`, so it exposes only `[McpExpose]` actions until you list others or switch to `AllExceptExcluded`. The build that creates it warns with `MCP100`, and `MCP006` follows while no tool is generated.
- A `generator.json` that is not valid JSON (a trailing comma is enough) means the defaults, `SelectedOnly` with nothing included, so again only `[McpExpose]` actions. A `mode` other than those two is read as `SelectedOnly`, with the file's `include` list. Both give build warning `MCP001`, pointing at what could not be read; see [Troubleshooting](#troubleshooting).
- An action at `/mcp` or under it, in any letter case, such as `mcp/status`, is never exposed, not even with `[McpExpose]` (loop prevention). The generator compares whole segments from the start of the route, so `api/mcp`, `api/mcpservers` and `api/settings/mcp-status` get their tools: the MCP endpoint that `MapMcpEndpoint` maps refuses a tool's request wherever it is mapped (see [What the tool's request carries](#what-the-tools-request-carries)).
- An action that is not `public` is skipped without a diagnostic, as is one MVC serves only for HTTP methods a tool does not send (`[HttpHead]`, `[HttpOptions]`, `[AcceptVerbs("HEAD")]`), for every method (a `[Route]` alone), or through conventional routing. Attributes derived from MVC's routing attributes, or implementing their interfaces, count like MVC's own; see [Controllers and Actions](#controllers-and-actions).
- An action declared on a base controller is a tool of each concrete controller that inherits it, named after that controller (`Products_GetAll`, not `Crud_GetAll`); an abstract base class gets none. Classes and methods MVC does not serve get no tool, among them `[NonController]` classes, `[NonAction]` methods, overrides of `ToString`, `Equals` or `GetHashCode`, and the `IDisposable.Dispose` implementation. See [Controllers and Actions](#controllers-and-actions).
- Tools that share a name are listed as one, as the MCP SDK keeps only one of them. The build warns with `MCP007`; see [Troubleshooting](#troubleshooting).
- An `include` entry that names no controller or action, through a typo or a base controller's name, selects nothing. The build warns with `MCP008`; see [Troubleshooting](#troubleshooting).
- An action whose route the generator cannot build, such as one with a route value no parameter fills, or whose request a tool cannot send, such as one that reads a form file or requires a header a tool never sets and its request does not carry, gets no tool. The build warns with `MCP009`; see [Troubleshooting](#troubleshooting).
- A Minimal API endpoint gets a tool in `AllExceptExcluded` mode only with `"minimalApis": true`, or when an `include` entry names it or `[McpExpose]` marks it; info message `MCP012` lists those left out. See [Minimal API Endpoints](#minimal-api-endpoints-1).
- A Minimal API endpoint whose route the generator cannot tell, or whose request it cannot send, gets no tool. The build warns with `MCP010`; see [Minimal API Endpoints](#minimal-api-endpoints).
- `AdditionalFiles` and include names: see [Troubleshooting](#troubleshooting).

To read the generated code, set `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` in the project. A build then writes it to `obj/<Configuration>/<TargetFramework>/generated/Api.ToMcp.Generator/Api.ToMcp.Generator.McpToolGenerator/`, one file per tool, such as `ProductsController_GetByIdTool.g.cs`. A project can move it with `<CompilerGeneratedFilesOutputPath>`: the demo sets `$(BaseIntermediateOutputPath)Generated`, so its files are in `obj/Generated/Api.ToMcp.Generator/Api.ToMcp.Generator.McpToolGenerator/`. A file stays there after its tool is gone; `McpToolsRegistration.g.cs` lists the current tools.

### A call fails

`An error occurred invoking '<tool>'.` means the generated tool threw, and the exception is in the app's log. Usually the cause is your API: it aborted the tool's request, or its response failed after it started; an exception it lets escape before then comes back as `HTTP 500: ...` instead. Or a message handler of the invoker's `HttpClient` threw, such as the `TimeoutRejectedException` or `BrokenCircuitException` of `AddStandardResilienceHandler`; see [Custom HTTP Invocation](#custom-http-invocation). An `InvalidOperationException` names a cause in the setup, such as a host that has not built the app's request pipeline; see [Troubleshooting](#troubleshooting).

`HTTP <status>: ...` means the call reached your API and it answered with that status, so look at the API itself: its logs, auth and validation. `HTTP 414: URI Too Long` and `HTTP 431: Request Header Fields Too Large` are the exception: the server's limits refused the request before your API saw it; see [Troubleshooting](#troubleshooting).

## Troubleshooting

The build reports these warnings:

| Code | From | When |
|------|------|------|
| `MCP001` | Generator | `generator.json` cannot be used as written: malformed JSON, a value of the wrong type, an unknown `mode`, an empty file, or an unreadable one |
| `MCP006` | Generator | The config selects none of the project's actions, or only actions `MCP009` or `MCP010` leaves without a tool, so no tools are generated |
| `MCP007` | Generator | Two or more generated tools get the same name, and the MCP SDK keeps only one of them |
| `MCP008` | Generator | An `include` or `exclude` entry names no controller or action of the project, so it selects or excludes nothing |
| `MCP009` | Generator | An action gets no tool, as the generator cannot build its route or send what it reads: a route value no parameter fills, a routing attribute whose code it cannot read, a form file, a required header a tool never sets and its request does not carry, a JSON body next to a form, or a form the action's `[Consumes]` or antiforgery check refuses |
| `MCP010` | Generator | A Minimal API endpoint gets no tool, as the generator cannot tell its route or cannot send what it reads |
| `MCP011` | Generator | A Minimal API endpoint that `MapMethods` maps for several HTTP methods a tool sends gets a tool for the first of them only |
| `MCP012` | Generator (info) | `AllExceptExcluded` mode leaves the project's Minimal API endpoints out, as `generator.json` does not set `minimalApis` |
| `MCP013` | Generator (info) | An `include` entry names a controller and a class that declares Minimal API endpoints, and selects only the controller's actions |
| `MCP014` | Generator (info) | An action's tool does not call it at one of its routes, where MVC binds a value of the action from the route alone that the route the tool calls lacks |
| `MCP015` | Generator | Another `AdditionalFiles` item named `generator.json` is not read, as the config at `ApiToMcpConfigPath` is |
| `MCP100` | Build | The build created a starter config, which generates no tools until its `include` is filled |
| `MCP101` | Build | The config was found at a path that differs from `ApiToMcpConfigPath` only in letter case |

Suppress one with `<NoWarn>$(NoWarn);MCP100</NoWarn>`. To keep one a warning while `TreatWarningsAsErrors` or `-warnaserror` turns warnings into errors, list it in `<WarningsNotAsErrors>`.

**No tools are generated.**
- Look for build warning `MCP006`, which names the mode and the cause: an empty `include`, `include` entries that match no controller or action, an `exclude` list that covers every action, or no config among the `AdditionalFiles`. A `generator.json` the generator cannot use as written gets `MCP001` instead (see below). `MCP006` points at the config file it read, and comes only when the project has an action that could become a tool, so a project without controllers, or whose actions are all `[McpIgnore]` or under `/mcp`, gets none.
- Confirm the config is at `ApiToMcpConfigPath`, `Mcp/generator.json` by default, which the build adds to `AdditionalFiles`. A config elsewhere is read only when it is an `AdditionalFiles` item named `generator.json` and no file is at `ApiToMcpConfigPath`; otherwise `MCP015` says it is passed over. See [Config file location](#config-file-location).
- In `SelectedOnly` mode, only endpoints listed in `include` are exposed — check the names match `Controller.Action`, including their case, where `Controller` is the controller that serves the action, not a base class it inherits the action from.
- Each `include` entry that names no controller or action gets build warning `MCP008`, which says what is wrong with it; `MCP006` then only points there.
- When every action the config selects gets build warning `MCP009`, as its route cannot be built, no tool is generated either, and `MCP006` says so and points at `MCP009`, naming the `include` entries that select only such actions.
- Ensure the endpoint lives on a controller MVC serves: a public, non-abstract, non-generic `ControllerBase`-derived class (or one with `[ApiController]`) without `[NonController]`; see [Controllers and Actions](#controllers-and-actions). A Minimal API endpoint is named by the class that declares its handler, `Program` for a lambda in top-level statements; see [Minimal API Endpoints](#minimal-api-endpoints).
- With `TreatWarningsAsErrors`, `MCP006` fails the build until the config selects an action. To build with no tools on purpose, add `MCP006` to `<NoWarn>` or `<WarningsNotAsErrors>`.

**Build warning `MCP001`: `generator.json cannot be used as written`.**
- The file is not valid JSON (a missing bracket, a trailing comma), has a value of the wrong type (a string where `include` expects a list), names a `mode` other than `SelectedOnly` or `AllExceptExcluded`, is empty or holds only `null`, or could not be read. The warning quotes the parser's error and points at where the parser stopped, or at the unknown `mode`.
- The generator falls back as the warning says: to the default config, `SelectedOnly` mode with an empty `include`, so only `[McpExpose]` actions become tools; or, for an unknown `mode`, to `SelectedOnly` mode with the file's lists. `MCP006` is not reported as well, as its advice would describe the fallback rather than your file.

**Build warning `MCP007: Tool name '...' is given to N tools`.**
- Several generated tools have the same name, and the MCP SDK keeps only one of them, dropping the others without an error. The warning names every action that produces the name and points at its declaration, or, for an action declared in a referenced assembly, at the controller that inherits it. The generator still generates them all, so a name a client already calls does not change under it.
- The usual causes: a `ToolName` on a base action that several controllers inherit, two actions with the same `ToolName`, overloads (both get `{Controller}_{Action}`), or a `toolNameFormat` without `{Controller}`. Give each tool its own name with `[McpExpose(ToolName = ...)]`, on an override for an inherited action, or exclude the ones you do not need.
- To accept a collision, suppress the warning like any other: `#pragma warning disable MCP007` in the file it points at, `dotnet_diagnostic.MCP007.severity = none` in an `.editorconfig` section for that file, or `<NoWarn>` for the project.

**Build warning `MCP008: The include entry '...' in generator.json names no controller or action of the project`.**
- The entry matches nothing, so an `include` entry selects nothing, and an `exclude` entry hides nothing: in `AllExceptExcluded` mode, what it was meant to hide is exposed. The warning points at the entry in `generator.json`, and covers both lists whichever one the mode reads, as the other takes effect once the mode changes.
- A typo: entries are case-sensitive, so `"products"` or `"ProductsController.getById"` match nothing. The warning names the nearest name the project has, when one differs from the entry by a letter or two, case aside.
- A base controller: an action a controller inherits is matched by that controller's name, not by its base class's. An entry such as `"CrudController"` or `"Crud.Delete"` matched the base's own tools while the generator gave base classes tools, before https://github.com/Kebechet/Api.ToMcp/pull/43, and matches nothing since then, so an `exclude` entry like it now exposes the base's actions under every controller that inherits them. The warning names those controllers and how to write the entry: `"ProductCrud.Delete"` and `"OrderCrud.Delete"` for `"Crud.Delete"`, or a whole controller.
- An entry naming a controller or action that `[McpIgnore]` or an `/mcp` route keeps from MCP, an action MVC serves only for HTTP methods no tool sends (`[HttpHead]`, a `[Route]` alone, conventional routing), or a controller without `[Http*]` actions, names something and gets no `MCP008`. A public method that is no action, such as a `[NonAction]` one, does get it. When no tool is generated, `MCP006` says that it names no action that can become one.
- With `TreatWarningsAsErrors`, `MCP008` fails the build until the entry is fixed or removed. To keep an entry anyway, add `MCP008` to `<NoWarn>` or `<WarningsNotAsErrors>`.

**Build warning `MCP009: No MCP tool is generated for action '...'`.**
- The generator cannot build the request MVC serves the action at, so it generates no tool for it rather than one that would not compile, would call another endpoint, or would not send what the action reads. The warning gives the reason and points at the action, or, for an action declared in a referenced assembly, at the controller that inherits it; the other tools are generated as usual.
- `no parameter or property fills the route value '{id}'`: no parameter of the action, and no property of one, fills a placeholder of its route, such as `[HttpGet("z/{id}")] public IActionResult Z()`, which reads the value from `RouteData` itself. Give the action a parameter for it, `Z(int id)`, or `Z([FromRoute(Name = "id")] int orderId)` for an argument of another name. An optional route value nothing fills only gets the warning before the end of the route, where MVC needs it; at the end, the URL leaves it out, unless another action may be served at the URL without it, which the message then says.
- `the generator cannot read the route template of its [...] attribute, as ...` (or `of the [...] attribute on <controller>`, or `the HTTP methods of ...`): a routing attribute of your own gives the template or the HTTP methods through code the generator cannot follow, and the rest of the message says which: `the referenced assembly '...' holds no code of the constructor of ...` for an attribute declared in another assembly, whose metadata holds no constructor code; `it is computed by '...', which the generator cannot evaluate` for code other than constants, parameters and strings joined from them; `it is computed from '...', a double, which C# writes in the culture the app runs under` for a number whose text depends on the culture. Route the action, or its controller, with MVC's `[Route]` and `[Http*]` attributes, declare the attribute in the project, or pass the template as a string. See [Controllers and Actions](#controllers-and-actions).
- `its parameter '...' is read from the request header '...', which a tool never sets from an argument and its request does not carry`: the action requires a header that the AI never chooses, such as one a front-end proxy sets, and the tool's request never carries it, so MVC would refuse every call. Make the parameter optional, nullable or with a default, so the action runs without it, or keep the action from MCP. See [Headers a tool never sets](#headers-a-tool-never-sets). `which is no valid HTTP header name`: the `Name` of `[FromHeader]` is no HTTP token, such as one with a space.
- `it reads '...' from a form, which its [Consumes] does not accept`: MVC answers `415` to the `application/x-www-form-urlencoded` form a tool sends. Add that content type to the `[Consumes]`, or keep the action from MCP. `it reads '...' from a form, and its [ValidateAntiForgeryToken] checks an antiforgery token`: MVC answers `400`, as a tool's request carries neither the antiforgery cookie nor its token; `[IgnoreAntiforgeryToken]` on the action lifts the check.
- `its parameter '...' is read from a header as ...`: MVC reads a header only into a type it reads from one string, or an array of such, so it fills no object from one. Read the headers into parameters of their own.
- `its parameter '...' is a form file` or `holds a form file in its property '...'`: a tool sends no file. See [Limitations](#limitations).
- `it reads '...' from a JSON body and '...' from a form`: one request carries one body: with a form MVC answers 415 for the JSON body, and with JSON it binds nothing from the form.
- To keep the action from MCP without the warning, mark it `[McpIgnore]` or exclude it in `generator.json`, or suppress the warning like any other.

**Build warning `MCP010: No MCP tool is generated for endpoint '...'`.**
- The generator cannot tell where the Minimal API endpoint is served, or cannot send what it reads, so it generates no tool for it. The warning gives the reason and points at the `Map*` call; the other tools are generated as usual. It names the endpoint as a `generator.json` entry does, such as `Program.GetApiOrdersById`.
- `the generator cannot read its route pattern` or `the prefix of the route group '...'`: pass a constant string, such as a literal or a `const` field.
- `the generator cannot tell which route group '...' is`, `... gives`, `the generator finds no call of '...'` or `'...' calls itself`: the generator follows the builder through `MapGroup`, ASP.NET Core's conventions, your own methods that return a builder, local variables assigned once, a parameter's null check, and the calls of your own methods in the project. A builder held in a field or a property, one a library passes to your method, such as Carter's, what a library's method returns, another condition, and a method nothing in the project calls end that path. Map the endpoint on a builder that a call in the project passes down from `app`.
- `it reads '...' from a form`, `from a header as ...`, `the request body of '...' as a stream` or `binds '...' through ....BindAsync`: a tool sends a JSON body, the route, the query string and headers of one value only. A form needs the antiforgery token a Minimal API checks by default; see [Where each argument of an endpoint is sent](#where-each-argument-of-an-endpoint-is-sent).
- `it reads '...' from the request header '...', which a tool never sets from an argument and its request does not carry`: as for `MCP009`; see [Headers a tool never sets](#headers-a-tool-never-sets).
- `the generator cannot tell which of '...' and '...' it reads from the body`: mark the services `[FromServices]`, or the body `[FromBody]`. See [Where each argument of an endpoint is sent](#where-each-argument-of-an-endpoint-is-sent).
- `no parameter or property fills the route value '{id}'`: as for `MCP009`, give the handler a parameter of that name, or one with `[FromRoute(Name = "...")]`.
- To keep the endpoint from MCP without the warning, mark its handler `[McpIgnore]` or exclude it in `generator.json`, or suppress the warning like any other.

**Info `MCP012: AllExceptExcluded mode selects none of the project's N Minimal API endpoints`.**
- `AllExceptExcluded` mode selects Minimal API endpoints only when `generator.json` opts in, so that updating the package exposes no endpoint you did not choose. Set `"minimalApis": true` to give every endpoint no `exclude` entry names a tool, or name the endpoints you want in `include`. `"minimalApis": false` keeps them out without the message. See [Minimal API Endpoints](#minimal-api-endpoints-1).
- The count reads each `Map*` call's own pattern, not the groups it is mapped in. It leaves out an endpoint mapped on the app itself at `/mcp` or under it, which never gets a tool, but counts one mapped in a group at `/mcp`, such as `app.MapGroup("/mcp").MapGet("/status", ...)`, which gets none either.

**Info `MCP013: The include entry '...' in generator.json names a controller and the class '...'`.**
- The entry, such as `"Orders"`, names a controller, `OrdersController`, and a class of the same name that declares Minimal API endpoints. It selected the controller before endpoints became tools, so it selects only the controller's actions, rather than expose the endpoints too. To select an endpoint as well, name it by an entry no controller has, such as `"Orders.Reset"`, or mark its handler `[McpExpose]`. See [Minimal API Endpoints](#minimal-api-endpoints).

**Info `MCP014: The MCP tool of action '...' calls it at ..., not at .... MVC binds ... from the route alone, and the route the tool calls has no such route value`.**
- MVC serves the action at several routes, and its tool calls one: the first, as declared, that serves the HTTP method the tool sends, under the first `[Route]` of the controller. MVC binds the value the message names from a route value alone, which the route the tool calls lacks, so no call of the tool reaches the action with it. Another route of the same HTTP method has it; each such route gets an info of its own. The info points at the action.
- It reports a value only where the generator is sure MVC binds it from that one route value. Where it cannot be sure, it stays quiet.
- MVC binds a value from the route alone when it is a simple value, an array of such, or a collection of such MVC creates as a `List<T>`, such as `List<string>` or `IReadOnlyList<int>`, and is:
  - a parameter without a binding attribute of an `[ApiController]` action, when a route of the action names the parameter by its own name, as `[ApiController]` then infers `[FromRoute]` for a simple one;
  - a parameter with `[FromRoute]`, under the name it binds under, such as `productCode` for `[FromRoute(Name = "productCode")] string code`;
  - a property with `[FromRoute]` of a parameter MVC binds property by property, the MVC form of `[AsParameters]`, with or without `[ApiController]`, `[FromQuery]` or `[FromForm]` on the parameter; or a property without a binding attribute of a `[FromRoute]` parameter. MVC reads such a property under its own name, or under the parameter's name before it, `key.Version`, when a binding attribute names the parameter, which no route value is.
- A value MVC reads elsewhere as well is not reported: a simple parameter of a controller without `[ApiController]`, which MVC reads from the query string, where the tool sends it; a parameter with `[FromQuery]`, also one named after the route value; and one whose own name no route names, such as `[ModelBinder(Name = "slug")] string? s`, which `[ApiController]` reads from the query string under `slug`. Nor is a route value no parameter takes, such as a `{culture}` middleware reads, nor a route at `/mcp` or under it, where no tool calls.
- Nor is a value MVC does not bind from that route value, or that the generator cannot be sure it binds from it:
  - a complex value, a collection of such, or a dictionary, which MVC binds from keys such as `Slug.City` or `tags[0]`; and a collection type MVC does not create as a `List<T>`, such as `HashSet<string>`;
  - a value that a binder type binds, named by `[ModelBinder]` or `[BindProperty]` on the value or on its type, as the generator cannot see what the binder reads;
  - a property MVC never binds: one with `[BindNever]`, or a binding behavior attribute that passes `BindingBehavior.Never`, or of a type with `[BindNever]` and no binding behavior of its own;
  - a property without a public setter that a record's constructor does not set. MVC fills a collection there in place, but only one the instance already holds, which the generator cannot see;
  - a property a `[Bind]` include list of the parameter or of its type leaves out, matched by name, case and all, and every property of a parameter with another property filter, a class derived from `[Bind]` included;
  - a property of a type MVC cannot create, which makes the action fail at every route: an abstract class, or a class without a public constructor without parameters that is not a record with a primary constructor; and a property of a struct, which MVC creates only through a constructor without parameters declared on it;
  - in an `[ApiController]`, a property a record's constructor sets, of a parameter without a binding attribute. `[ApiController]` reads such a parameter from the body, whatever the HTTP method, unless a property outside the constructor names a binding source.
- It assumes `[ApiController]`'s default inference. An app that sets `ApiBehaviorOptions.SuppressInferBindingSourcesForParameters` binds such a parameter from the query string too, so suppress `MCP014` there.
- To make the route a tool, give it an action of its own, with the route's attribute alone. A tool that picks one of several routes per call is not generated, as the generator cannot tell for sure that no other endpoint of the app is served at a route's URL.

**Build warning `MCP015: The generator reads its config from '...', the file at ApiToMcpConfigPath, and not from '...'`.**
- The project lists a `generator.json` among its `AdditionalFiles` at another path than `ApiToMcpConfigPath`, and a file is at `ApiToMcpConfigPath` too, often the starter config the build wrote at the default `Mcp/generator.json`. The generator reads the file at `ApiToMcpConfigPath`. Earlier versions read the listed one, so the tools can have changed, or be gone if the file it reads is the starter. The warning points at the file it passes over.
- To read that file, set `ApiToMcpConfigPath` to it, and delete the starter if the build wrote one. Otherwise remove it from `AdditionalFiles`.

**Build warning `MCP011: The MCP tool of endpoint '...' calls it with GET only`.**
- `MapMethods` maps the endpoint for several HTTP methods a tool sends, and its tool calls it with the first of them, so the others have no tool. Map each method with a call of its own, such as `MapGet` and `MapPost`, to give each one a tool, or suppress the warning.

**Build warning `MCP100`: `Api.ToMcp created a starter config at ...`.**
- No config existed at `ApiToMcpConfigPath`, so the build wrote a starter one there, which generates no tools until you fill in its `include`. The warning points at that file, and comes only from the build that writes it. `TreatWarningsAsErrors` leaves it a warning, as it covers compiler warnings only, while `-warnaserror` makes it fail that build unless `MCP100` is in `<WarningsNotAsErrors>`.
- If your config is somewhere else, set `ApiToMcpConfigPath` to it and delete the created file. See [Config file location](#config-file-location).

**Build warning `MCP101`: `Api.ToMcp found no config at ... but found ...`.**
- On a case-sensitive file system, the config is at a path that differs from `ApiToMcpConfigPath` only in the letter case of its folder or file name, such as `mcp/generator.json` for the default `Mcp/generator.json`. The build gives the generator that file, and the warning points at it. The build writes no starter config, and replaces an `AdditionalFiles` item that names the missing configured path. It generates the same tools as on Windows or macOS.
- Set `ApiToMcpConfigPath` to that file, or rename it to match, and the warning goes away.

**`InvalidOperationException: The tool's API request ... cannot run: a tool runs its API request in process, through the app's request pipeline, and the host has not built it`.**
- The host builds the app's request pipeline when it starts, and a tool runs its API request through it. The tool was called before the app started, or in a host that is no ASP.NET Core web host, or an `IApplicationBuilderFactory` registered after `AddMcpTools` took the place of the one that hands the pipeline to the tools. Call tools once the app has started, with `app.Run()`, `app.StartAsync()` or `WebApplicationFactory`, and register no `IApplicationBuilderFactory` of your own after `AddMcpTools`.
- A host that starts without building the pipeline logs the error `The host started without building the app's request pipeline ...` from `Api.ToMcp.Runtime.Services.McpToolsStartupCheck` once it has started.

**`InvalidOperationException: McpHttpInvoker is registered as a typed client`.**
- The app, often a test, calls `services.AddHttpClient<IMcpHttpInvoker, McpHttpInvoker>()` after `AddMcpTools`, as tests for 2.x did to hand the invoker a `TestServer` handler. Remove the call; see [Migrating from 2.x](#migrating-from-2x).

**`InvalidOperationException: The request ... was sent through the HttpClient named IMcpHttpInvoker by code other than the invoker AddMcpTools registers`.**
- That client serves only the invoker's requests, in process. Your code sent another request through it, most often through an invoker of your own registered as a typed client with `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>()`, whose client takes the name `IMcpHttpInvoker`. In 2.x its requests went to its client's address; served in process, this app would run them, so they are refused. Give the client a name of its own, as in `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>("MyInvoker")`; see [Custom HTTP Invocation](#custom-http-invocation).

**Warning `The invoker's HttpClient, IMcpHttpInvoker, comes from an IHttpClientFactory registered after AddMcpTools ...` or `... lacks the handler that serves a tool's API request in process ...`.**
- Logged once the host has started. The tools still serve their API requests in process, never through a primary handler, but without the invoker's client, so its message handlers and `DefaultRequestHeaders` do not apply to them. The warning names the code that caused it and the fix; see [Custom HTTP Invocation](#custom-http-invocation).

**`InvalidOperationException: The tool's API request ... reached the primary handler of the invoker's HttpClient`.**
- The handler that serves the tool's request in process was missing from the invoker's client, though the check once the host started found it there: the client's handlers changed since, as when a handler builder filter of yours, put ahead of the others, removes it from some builds only. The request is refused rather than sent over the network. Leave the handlers of the client named `IMcpHttpInvoker` as `AddMcpTools` gives them.

**`InvalidOperationException: Unable to determine base URL`.**
- A tool's request had no MCP request to take its address from, as outside an MCP request (see [When the link breaks](#when-the-link-breaks)), and the server is bound to no address to name it at, as the `TestServer` of `WebApplicationFactory` is bound to none. Set `McpTools:BaseUrl` in configuration. See [Base URL Resolution](#base-url-resolution).
- The variant `The server is bound only to a unix socket or a named pipe` means the server has no TCP address to name the request at. Set `McpTools:BaseUrl`.

**`MissingMethodException` on `AddMcpTools` at startup** (e.g. `Method not found: '...McpServerServiceCollectionExtensions.AddMcpServer(...)'`).
- Your app references a different version of `ModelContextProtocol.*` than the one this package targets (`2.2.0`). Remove your explicit reference so the correct version flows transitively, or pin it to the exact same version. See [Requirements](#requirements).

**Startup warning `Assembly '...' has types in MCP tool schemas but no XML documentation file`.**
- A type used in a tool argument or response lives in a project built without `<GenerateDocumentationFile>true</GenerateDocumentationFile>`, comes from a NuGet package while the app lacks `<CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>`, or the `.xml` was not deployed next to the assembly. Enable the matching property and check the publish output; see [Request fields](#request-fields-dto-properties-nested-objects-array-items). Set `options.ArePropertyDescriptionsFromXmlDocs = false` to turn the feature (and the warning) off.
- The variant `... could not be read (...)` means the file is there but damaged; rebuild and redeploy it.

**Startup warning `MVC writes responses with Newtonsoft.Json (AddNewtonsoftJson), but the output schemas of generated tools are built from MVC's System.Text.Json options ...`.**
- The output schemas follow `System.Text.Json`, while MVC writes the structured content with Newtonsoft.Json, so the two can disagree on property names, left-out properties and enums. Set `"structuredOutput": false` in `generator.json`; see [Turning it off](#turning-it-off). It names the generated tools with an output schema. Those of Minimal API endpoints are among them, though `System.Text.Json` writes their responses, so their schemas are right; with no controller's tool named, the warning does not apply.

**Startup warning `HttpServerTransportOptions.PerSessionExecutionContext is true and SessionMode is ...`.**
- A stateful session then runs every tool call without the HTTP request that carried it, so the tools forward no `Authorization` header and scope validation refuses every call. Set `PerSessionExecutionContext` to `false`, its default; see [When the link breaks](#when-the-link-breaks).

**Warning `The tool ... is not listed: ...` or `The tools ... are not listed: ...`, when a client lists the tools.**
- `the app serves no endpoint at ...`: the tool's endpoint is not mapped, so its access rules cannot be read and every call would fail. Map it, as with `app.MapControllers()`.
- `the app sets MvcOptions.EnableEndpointRouting to false`: with MVC's old routing, the app cannot be asked who may use a tool without running its action. Remove the setting, and replace `app.UseMvc()` with `app.MapControllers()`.
- `an older version of Api.ToMcp generated it`: rebuild the project or library the tool is in with the version of the package the app uses.
- `whether the caller may use its endpoint ... could not be found out`: your app answered the list's request with the status in the entry. `500` means that a middleware, an authorization handler or a filter threw, and the exception is in the entry before. Any other status comes from a middleware that does not let the request through, such as one that needs a body or a value from the route; if it lets the tool's calls through, have it let these requests through too, by `IsMcpToolListing()`. A plain refusal, `401`, `403` or a redirect to sign in, is logged at `Debug` only, as is every entry after the first for a tool. See [How a rule is checked](#how-a-rule-is-checked).
- `a message handler of the HttpClient ... failed, or did not pass the request on`: the message handlers you added to the invoker's client run once for each list, and one of them threw or answered the request itself.

**Tool calls return `401`/`403`.**
- Auth forwarding only works when the MCP request itself carries an `Authorization` header — it is forwarded to the API call verbatim. The API call also carries the MCP request's client certificate and [Windows sign-in](#windows-sign-in); cookies are never forwarded.
- When scope validation is enabled, the request must be authenticated and the mapped scope must cover the tool's required scope (`Read`/`Write`/`Delete`).

**Tool calls return `429`, or `503`, from a rate limiter.**
- The tool's request carries the MCP request's connection, so a limiter partitioned by client address or connection counts it against the client that still holds the MCP request. `503` is the status the limiter refuses with unless `RejectionStatusCode` is set. Give the tool's requests a partition of their own for each client, by `HttpContext.IsMcpToolRequest()` and the client's address; see [Telling a tool's request apart](#telling-a-tools-request-apart).

**Tool calls return `HTTP 414: URI Too Long` or `HTTP 431: Request Header Fields Too Large`.**
- The tool's request is over a limit of the server, which refuses it as it refuses the same request sent to it, before your API sees it; see [The server's limits](#the-servers-limits). Kestrel answers `414` for a request line over `MaxRequestLineSize`, 8 KB by default, which long route values or query string arguments make, percent-encoded. It answers `431` for headers over `MaxRequestHeadersTotalSize`, 32 KB, or more than `MaxRequestHeaderCount`, 100: the `[FromHeader]` arguments and the `Authorization` header copied from the MCP request count, with `Host`, `X-MCP-Internal-Call`, the `DefaultRequestHeaders` of the invoker's `HttpClient` and the headers its message handlers set.
- Raise the limit for the server, such as `builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestLineSize = 16 * 1024)`, or have the action read such a value from the body, which only `MaxRequestBodySize` limits.
- `TestServer` has none of these limits, so a test under `WebApplicationFactory` passes a call that Kestrel refuses.

## How It Works

1. **Compile Time**: The source generator scans your controllers for HTTP actions, and your code for the Minimal API endpoints it maps
2. **Code Generation**: For each selected endpoint, a tool class is generated with `[McpServerToolType]` attribute
3. **Startup**: `AddMcpTools` registers every `[McpServerToolType]` class of the assembly (generated and hand-written) and builds the tools and their argument schemas when the host starts, so a tool that cannot be created fails at startup rather than at the first request
4. **Runtime**: When an MCP client calls a tool, the tool runs your API's request through your app's own middleware pipeline, inside the process; see [How Tools Call Your API](#how-tools-call-your-api)
5. **Loop Prevention**: The MCP endpoint refuses a tool's own request, marked by `IMcpToolRequestFeature`, and with `UseMcpLoopPrevention` by the `X-MCP-Internal-Call` header on any path under `/mcp`, so it is not called recursively

### Where each argument is sent

A tool takes the action's parameters as its arguments and sends each one where MVC binds it from:

- `[FromRoute]`, `[FromQuery]` and `[FromBody]` decide for themselves. `[FromQuery(Name = "q")]` is sent as `q`, and a `[FromQuery]` object as one key per property (`filter.City=...`). MVC reads a `[FromRoute]` property of a `[FromQuery]` object, such as one a record's constructor parameter `[FromRoute(Name = "orderId")]` sets, only when no query value carries the object's prefix, so when such a property fills the route, the object goes out without its prefix: the property in the route, the others under their own names. A `[FromQuery(Name = "f")]` object MVC always binds under `f.`, where such a property finds no route value and stays at its default. A `[FromRoute]` object fills the route from its properties, by the names they bind under, and sends a `[FromQuery]` property in the query string under its binder name: `c` for `[FromQuery(Name = "c")]`.
- A parameter is sent under the name MVC binds it under: the `Name` of the first of its attributes implementing `IModelNameProvider` that gives one, then of its type's, such as `[FromQuery(Name = "q")]`, `[FromRoute(Name = "productId")]` and `[ModelBinder(Name = "q")]`, or the `Prefix` of `[Bind(Prefix = "f")]`, else its own name. That name is its query key, `?q=...`, and the prefix of its properties, `f.City=...`. It is the route value the parameter fills when MVC reads the parameter from the route as one value: `[FromRoute(Name = "productId")] int id` fills `{productId}`, and so does a parameter with a model binder of its own, or a simple one without a binding attribute that names a source, which an `[ApiController]` reads from the route only when the route names its own name. A parameter MVC binds under a route value's name from the query string or a header takes that route value from no parameter MVC reads from the route: with `([FromQuery(Name = "id")] int x, int id)` on `{id}`, the route carries `id` and the query string `?id=` carries `x`. MVC binds a parameter such a name gives only under it, so none of its properties fills a route value by its own name, and the `[FromQuery(Name = "c")]` property of a `[FromRoute(Name = "o")]` object is sent as `o.c`. An empty name, `[Bind(Prefix = "")]` or `[FromQuery(Name = "")]`, is a name too, which MVC binds the properties under without a prefix, whatever the type's own `[Bind(Prefix)]` says: the tool sends them as `City=...`. A property's type names its key the same way, after the property's own attributes: a property `Inner` of a type with `[Bind(Prefix = "pf")]` is sent as `w.pf.City`. The tool's argument keeps the parameter's own name, `id`, which the input schema and the tool's errors use. An `[ApiController]` decides by that own name whether a parameter without a binding attribute that names a source comes from the route: it infers `[FromRoute]` only for one its route names so, and `[FromQuery]` otherwise. So `[ModelBinder(Name = "code")] string value` on `{code}` is read from `?code=`, which the tool sends besides the route value.
- `[FromHeader]` is sent as a request header, under the name MVC binds it under, such as `X-Tenant` for `[FromHeader(Name = "X-Tenant")]`, else the parameter's, and left out when the argument is null.

  ⚠️ **The AI chooses every `[FromHeader]` value**, and the tool's request never passes the reverse proxy in front of the app, which strips a client's copy of the headers it sets. So never read a header that the app trusts for identity or authorization, such as one a front end that signs the user in sets, with `[FromHeader]` in an action exposed to MCP: the AI could act as another user. The generator leaves the [headers a tool never sets](#headers-a-tool-never-sets) out of the tool, but no list holds every proxy's headers.

  MVC reads a header only into a type it reads from one string or an array of such, and the value is written as a query value is, without the spaces and tabs around it, which Kestrel drops, so the action gets the value it would get from a request sent to Kestrel. An array sends one value per item, which MVC reads back by splitting the header at its commas: an item that holds a comma goes in quotes, which MVC removes. A value with a character an HTTP header cannot carry, anything but visible ASCII characters, spaces and tabs, returns an error result without calling the API: `The argument 'tenant' is sent as the request header 'X-Tenant', which can hold only visible ASCII characters, spaces and tabs.` So does an array item that MVC would read back otherwise: an empty one, which it drops, or one with a `"`, which it removes or splits at. `[FromHeader]` on an object gives the action no tool and build warning [`MCP009`](#troubleshooting).
- `[FromForm]` is sent as a form, `application/x-www-form-urlencoded`, on every HTTP method, under the key MVC's form binding reads: the name MVC binds the parameter under, `f` for `[FromForm(Name = "f")]` or `[Bind(Prefix = "f")]`, else its own, with an object's properties under it as a prefix (`review.Rating=5`), a collection's items under it repeated, as in the query string. An object's property that MVC reads from somewhere else, such as a `[FromQuery]` or `[FromHeader]` one, is not sent. A `[FromRoute]` property fills the route as of a `[FromQuery]` object: then the object goes out without its prefix, the other properties under their own names. Unlike the query string, MVC reads a form with the culture of the request, so a number or a date goes out in the culture the tool call runs under, `1234,25` under `de-DE`, and with `UseRequestLocalization` the request names that culture in `Accept-Language`; see [Limitations](#limitations). An action that reads a JSON body as well gets no tool and `MCP009`, as one request cannot carry both, and so does one whose `[Consumes]` takes no `application/x-www-form-urlencoded` or whose `[ValidateAntiForgeryToken]`, `[AutoValidateAntiforgeryToken]` or `[RequireAntiforgeryToken]` checks a token a tool's request does not carry.
- A parameter that is a form file, `IFormFile`, `IFormFileCollection`, `IFormCollection` or a collection of `IFormFile`, or whose type holds one in a property, gives the action no tool and `MCP009`, which names the parameter and the property: a tool sends no file. A type MVC reads from the JSON body, `[FromBody]` or inferred, is sent without its files, as MVC never reads one into it.
- A parameter without a binding attribute goes where MVC infers it from. Named in the route template, it fills the route. Otherwise a **simple** type goes to the query string on every HTTP method.
- A parameter with a model binder of its own, `[ModelBinder(typeof(OrderIdBinder))]` on the parameter or on its type, goes to the query string as one value under its name, `?id=...`, or the `Name` the attribute gives, on every HTTP method: MVC infers no source for it, not even the body in an `[ApiController]`, and hands the binder the route, query and form values. The value is written like a route value, by the type's `[TypeConverter]`, else its `ToString()`, which has to be what the binder parses; a collection repeats the key for each item. Named in the route template, by the name it binds under, it fills the route instead.
- In an `[ApiController]`, a **complex** class or struct without a binding attribute, such as a DTO or a `List<T>`, is the JSON body of a POST, PUT or PATCH. `[ApiController]` counts on the controller, a base class or the assembly, as does any attribute implementing `IApiBehaviorMetadata`. On a GET or DELETE, which send no body, the tool cannot fill such a parameter, so a filter object read from the query string needs `[FromQuery]`. An array, an interface such as `IEnumerable<T>`, or `object` is not sent on any method, although `[ApiController]` reads it from the body: mark a collection `[FromBody]` to send it as the body, or `[FromQuery]` to send it in the query string (`?ids=1&ids=2`).
- MVC reads a complex parameter from the route, query and form values instead of the body in a controller without `[ApiController]`, and in an `[ApiController]` when a property of its type, an inherited one included, has a binding attribute of its own that names a binding source, such as `[FromRoute]` or `[FromQuery]`, or its type does: a type with `[ModelBinder(typeof(...))]`, such as a strongly-typed id with a binder of its own, or one MVC binds from a source of its own, `IFormFile`, `IFormFileCollection`, `IFormCollection`, a collection of `IFormFile` or a `CancellationToken`. A nullable struct, `OrderId?`, does not carry the attributes of `OrderId`. `[ModelBinder]` and `[BindProperty]` name one only with a binder type, so `[ModelBinder(Name = "c")]` alone leaves the type in the body. Neither does an attribute on a property that a record's primary constructor sets count, whether it targets the constructor parameter or, with `[property: FromQuery]`, the property: MVC binds such properties through the constructor and still reads the record from the body. When it does read the record from the route and query, it binds such a property with the constructor parameter's attributes, `[FromQuery(Name = "c")]` included, and ignores a `[property: ...]` one, and the tool sends it the same way. The tool then sends the parameter in the query string on every HTTP method, as `filter.City=...`, or `f.City=...` for `[Bind(Prefix = "f")]`, unless its type holds a form file, which gives the action no tool, as above. A `[FromRoute]` property binds only when no value carries the `filter.` prefix, whichever parameter fills that route value, so such a parameter goes out without the prefix: the tool fills the route from the property, unless another parameter does, and sends the other properties under their own names, `City=...` or the name `[FromQuery(Name = "...")]` gives. A property without a binding attribute named like a placeholder reads the route value only without the prefix, but under it reads `filter.Id` from the query string, so the tool drops the prefix only when that property is the one filling the route; otherwise the parameter keeps the prefix and its own value. A property read from a header, a form field or a service is not sent, nor, with the prefix or without it, is one whose getter is not public, which MVC does not bind.
- A placeholder no parameter and no property MVC reads from the route fills, such as `{id}` with a `[FromQuery] Id` property, is filled so that the URL is complete, in this order: from a property of that name of a `[FromBody]` parameter; from a parameter of that name that MVC binds under another name, such as `[FromQuery(Name = "q")] int id`, unless that name fills another route value of the template; from a simple parameter MVC binds under that name from the query string, such as `[FromQuery(Name = "id")] int x`; and from any property of that name. Each is still sent where MVC reads it. A property MVC does read from the route comes before one of the body: with `([FromBody] Shipment body, AttributedQuery q)` on `{id}`, the route carries `q.Id` and the body `body.Id`.
- A placeholder that nothing fills, neither a parameter nor a property of any name, leaves the action without a tool and gets build warning [`MCP009`](#troubleshooting), as the URL cannot be built. An optional one at the end of the route, `{id?}`, `{id=5}` or a catch-all `{*path}`, is left out of the URL instead, as MVC serves the action without it, unless the URL without it may be another action's, as [Required and optional arguments](#required-and-optional-arguments) describes. A catch-all value (`{*path}`, `{**path}`) keeps its slashes, which MVC reads back from the path.
- A property sent under its own name shares the query string with the action's other parameters and with the properties of other parameters sent that way: a parameter or property of the same name binds the same value, the first one sent. With `Find(AttributedQuery q, string city)`, `city` gets `q.City`. Rename one of them, or bind it with `[FromQuery(Name = "...")]`.
- A simple type is one MVC reads from a single string: `string`, the numeric types, `bool`, `Guid`, the date and time types, enums, `Uri`, `Version`, their nullable forms, and any type with a `[TypeConverter]` that converts from string, on the type, a base class or a public interface, or with a `bool TryParse(string, out T)` or `TryParse(string, IFormatProvider, out T)` that MVC finds: public and static on the type or a base class, an explicit `IParsable<T>` implementation, or a static method with a body that exactly one of its interfaces offers. A strongly-typed id is one, and is sent as one value:

  ```csharp
  [TypeConverter(typeof(OrderIdConverter))]
  public readonly record struct OrderId(Guid Value)
  {
      public override string ToString() => Value.ToString();   // the text OrderIdConverter reads back
  }

  [HttpGet("orders")]
  public Task<ActionResult<Order>> Find(OrderId orderId) { ... }   // sent as ?orderId=0189dfd3-...
  ```

Route and query values are written with the invariant culture. A type with a `[TypeConverter]` is written by the converter's `ConvertTo`, and a converter that implements only `ConvertFrom` leaves that to the type's `ToString()`. A type MVC reads through `TryParse` is written with its `ToString()`, the invariant-culture one when it is `IFormattable`. Either way the text has to be what the converter or `TryParse` reads back. A record's generated `ToString()` (`OrderId { Value = 0189dfd3-... }`) is not: a converter or `TryParse` that rejects that text fails the binding, which an `[ApiController]` answers with 400, and one that accepts any text binds a value made from it. So give such a type a converter that also converts to string, or a `ToString()` that returns the parseable form. A record derived from a record that overrides it gets its own generated `ToString()` again, unless the base override is `public sealed override string ToString()`.

The generator finds the converter in the type's `[TypeConverter]` at compile time. One registered at runtime with `TypeDescriptor.AddAttributes` is invisible to it, so mark such a parameter `[FromQuery]`. What a converter answers MVC is only known when it runs, so the generator counts as simple two types MVC treats as complex: one whose converter overrides `CanConvertFrom` to accept only another source type, such as an `int`, and one whose `[TypeConverter("...")]` names a type that does not exist. Give such a parameter the binding attribute MVC should use.

An object sent in the query string under its prefix (`filter.City=...`) carries only the properties MVC reads from there. It leaves out a property MVC binds from another source, `[FromHeader]`, `[FromForm]`, `[FromServices]`, `[FromBody]` or, on a record's constructor parameter, `[FromKeyedServices]`; one that `[BindNever]` on the property or on its class excludes, the class's not covering a property a record's constructor sets, which MVC binds as the constructor parameter; and one of a type MVC binds from a source of its own, a `CancellationToken`, an `IFormFile`, `IFormFileCollection`, `IFormCollection` or a collection of `IFormFile`. The tool does not read into such a value either: reading a `CancellationToken`'s `WaitHandle` creates an event that nothing disposes.

A value of a type with a model binder of its own, `[ModelBinder(typeof(OrderIdBinder))]` on the type or on the property, goes out as one value under its own key: `filter.Id=...` as a property, in a nested object too, and the key repeated, `filter.Ids=...`, for each item of a collection, whether the items have the binder or the collection property does (`[ModelBinder(typeof(IdsBinder))] int[] Ids`), whose binder finds them all among the key's values. That key is what the binder reads; MVC binds no property of such a type. The binder receives the value written like any route or query value above: by the type's `[TypeConverter]`, else by its `ToString()`. A record's generated `ToString()`, `OrderId { Value = 0189dfd3-... }`, is rarely what a binder parses, so give the type a `ToString()` or a converter that writes the form its binder reads. A nullable `OrderId?` carries none of the attributes of `OrderId`, and MVC binds it from no query value at all.

A generated tool's input schema leaves out the properties of an argument that the tool sends in no form, so a client is not asked for them: one of a type MVC binds from a source of its own, as above, which a JSON body cannot carry either, such as a `CancellationToken` (an argument that holds a form file gives the action no tool), and one without a public getter, which `JsonSerializer` leaves out of a body as well. Neither is listed in `required`, and a client that sends one anyway has it ignored, where an `IFormFile` used to fail the call with `An error occurred invoking '<tool>'.`. A property bound from another source, such as `[FromHeader]`, stays in the schema: the tool sends it when the object is the JSON body of a `[FromBody]` parameter, though not in the query string, and the runtime cannot tell the two apart. A `Uri`, as an argument or a property of one, has no `uri` format in that schema, which would require an absolute URI: the tool reads a relative one, such as `/images/1.png`, and MVC binds it. A string keeps the format of an attribute MVC validates, `uri` for `[Url]`, which requires an absolute `http`, `https` or `ftp` URL, and `email` for `[EmailAddress]`, but not the one a `[DataType]` gives it, such as `uri` for `[DataType(DataType.Url)]` or `date-time` for `[DataType(DataType.DateTime)]`, as MVC never validates a `[DataType]`. A hand-written tool's input schema is the SDK's: it receives the argument itself, so every property it can set counts.

### Headers a tool never sets

A `[FromHeader]` parameter that names one of these headers, in any letter case, is no argument of the tool, as a `[FromServices]` one is not: the action gets the value the tool's request carries of its own, or none. An action that reads `[FromHeader(Name = "Authorization")]` gets the token the tool forwards from the MCP request, and one that reads `X-MS-CLIENT-PRINCIPAL-ID` gets nothing. The runtime's invoker refuses these headers in an `McpHttpRequest` too.

| Headers | Why |
|---|---|
| `Authorization`, `Proxy-Authorization`, `Cookie` | They carry the caller's credentials: the invoker forwards the MCP request's `Authorization`, and never sends the others. |
| `Host`, `X-MCP-Internal-Call` | The tool's request carries them of its own: the host it is addressed at and the [loop prevention](#what-the-tools-request-carries) mark. |
| `traceparent`, `tracestate`, `baggage`, `Correlation-Context` | The trace context: the tool's request belongs to the trace of the tool call, which the AI does not choose. |
| `Content-Type`, `Content-Length`, `Transfer-Encoding`, `Content-Encoding`, `Content-Language`, `Content-Location`, `Content-MD5`, `Content-Range`, `Content-Disposition`, `Allow`, `Expires`, `Last-Modified` | They frame or describe the body the tool writes, and `HttpClient` keeps them with the body's own headers. The request carries `Content-Type` and `Content-Length` when it has a body. |
| `Connection`, `Upgrade`, `TE`, `Keep-Alive`, `Trailer`, `Proxy-Connection` | They belong to the connection, which the invoker and the server manage. |
| `X-HTTP-Method-Override`, `X-HTTP-Method`, `X-Method-Override` | `UseHttpMethodOverride` turns a POST into the method one names, which would run another action than the tool's, past its scope check and the MCP selection. |
| `Forwarded`, `X-Forwarded-*`, `X-Original-*`, `X-Real-IP`, `True-Client-IP`, `CF-Connecting-IP`, `X-Client-IP`, `X-Cluster-Client-IP` | `UseForwardedHeaders` and the like take the client's address, the scheme and the host from them, which would let the AI pick the client an IP allow list or a rate limit sees. |
| `X-MS-CLIENT-PRINCIPAL*`, `X-MS-TOKEN-*`, `X-ARR-ClientCert`, `X-Client-Cert`, `X-SSL-CERT`, `X-Auth-Request-*`, `Remote-*`, `X-Remote-*`, `X-Goog-Authenticated-User-*`, `X-Goog-IAP-*`, `X-Amzn-Oidc-*`, `X-Amzn-Mtls-*`, `Cf-Access-*`, `X-Pomerium-*`, `X-SSL-Client-*`, `ssl-client-*` | A front end that signs the user in, or terminates TLS, sets them for the app and strips a client's copy: App Service Authentication, `AddCertificateForwarding` with its default header and the ones Microsoft's docs name for a custom proxy and for nginx, oauth2-proxy, Authelia and other forward-auth proxies, Kubernetes front-proxy authentication, Google IAP, the AWS Application Load Balancer, Cloudflare Access, Pomerium, and the client certificate, subject and verification of nginx and the NGINX ingress. A value the AI chose would act as another user. |

The app may give the forwarding and client certificate headers names of its own. The runtime's invoker reads the names configured in the app's services for `ForwardedHeadersOptions`, each `*HeaderName` including the `Original*` ones, and for `CertificateForwardingOptions.CertificateHeader`, through `Configure<ForwardedHeadersOptions>` or `AddCertificateForwarding`. A call that gives such an argument a value gets an error result before any request, which names the argument: `The argument 'ip' is sent as the request header 'X-Azure-ClientIP', which the app trusts from its proxy: ...`. The generator cannot see these names, so such an argument stays in the tool's input schema.

⚠️ No list holds every proxy's headers: a header your app trusts because its own front end sets it must not be a `[FromHeader]` argument of an action exposed to MCP. See [Where each argument is sent](#where-each-argument-is-sent).

⚠️ Two kinds of names stay out of sight of both the generator and the invoker, so an action exposed to MCP must not read them as an argument:

- Options passed straight to the middleware, as in `app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedForHeaderName = "X-Azure-ClientIP" })`, rather than configured in the services. Configure them with `builder.Services.Configure<ForwardedHeadersOptions>(...)` and call `app.UseForwardedHeaders()` instead, and the invoker refuses them.
- The form field of `app.UseHttpMethodOverride(new HttpMethodOverrideOptions { FormFieldName = "_method" })`, which turns a POST with a form into the method the field names. A `[FromForm]` argument under that name lets the AI run another action than the tool's, past its scope check and the MCP selection, as the method override headers would.

A required parameter of such a header, without a default and not nullable, or with `[BindRequired]` or `[Required]`, that the tool's request never carries gives an action of an `[ApiController]` no tool and build warning [`MCP009`](#troubleshooting), as MVC answers every call without it with `400`; a Minimal API endpoint gets `MCP010`. Without `[ApiController]`, MVC runs the action with the parameter null and the error in `ModelState`, so the action keeps its tool. The generator cannot see `ApiBehaviorOptions.SuppressModelStateInvalidFilter`, under which an `[ApiController]` runs it too. The request may carry `Authorization`, `Host` and `X-MCP-Internal-Call`, and with a body `Content-Type` and `Content-Length`. A header name that is no HTTP token, such as one with a space, gets `MCP009` as well. To keep such an action from MCP without the warning, mark it `[McpIgnore]`.

The generator gives no build message for each header argument: one at every `If-Match` or `Idempotency-Key` would teach people to ignore it, and only the app knows which headers it trusts.

### Required and optional arguments

An argument is optional when the action's parameter has a default value or a nullable type, and required otherwise, except for the route values below. The tool declares the required arguments first, as C# wants, so a nullable parameter before a required one, as in `Find(string name, int? count, OrderId orderId)`, moves behind it; MCP passes arguments by name, so this changes only the order the input schema lists them in. A client that leaves an optional argument out gets the action's default value, which the tool writes into its own signature, constants and enum members included (`OrderStatus status = OrderStatus.Open`). A struct parameter with a default value accepts `null` as well, which sends nothing, so MVC binds the action's default: `Point origin = default` becomes `Point? origin = null`, as a struct's `default` has no constant to write. A `NaN` or infinite default becomes `null` too: the MCP SDK writes defaults into the input schema as JSON, which has neither, and would fail at startup. The tool sends no query value equal to the action's default, nor an optional route value that is the whole last segment of the URL, `{status?}`: MVC applies the default itself to a value it is not sent, and may refuse the same value as text, as it does `(OrderStatus)99`, which no member of the enum has. A body, a required route value and an optional one that shares its segment, as `{ext?}` of `{name}.{ext?}` does, are sent as they are, and so is a parameter MVC requires a value for, which it answers with 400 when it gets none: one with `[BindRequired]`, `[Required]`, `[BindingBehavior(BindingBehavior.Required)]`, or an attribute of the project derived from `BindingBehaviorAttribute` whose constructors pass it `BindingBehavior.Required`. Of such an attribute from a referenced assembly, whose constructor code the generator cannot read, the tool cannot tell whether it requires a value, so it sends the default, which MVC binds as it would apply it, unless MVC refuses that default as text: an enum value that no member has, nor, of a `[Flags]` enum, a combination of members makes, which MVC answers with 400 whenever it is sent. An optional route value that shares its segment and is `null` or empty goes without the dot before it: MVC serves `{name}.{ext?}` at `report`, and answers `report.` with 404.

A URL without one of its route values is another URL, which the app may serve with another action of the same HTTP method, even one that `[McpIgnore]` or the config's `exclude` keeps out of MCP: a call to `[HttpDelete("{id}")] Delete(Guid? id)` without `id` would run `[HttpDelete] DeleteAll()`. So:

- An argument that fills a route value the template requires, such as `{id}`, is required whatever its type or default, and so is a parameter whose property fills one. It stays optional when another route of the same action leaves the value out at the end: `[HttpGet("{id}")] [HttpGet] Get(int? id)` is served without `id` too.
- An optional route value at the end of the template, `{id?}`, `{id=5}` or a catch-all, is required when another action of the same HTTP method may be served at the URL without it, such as `[HttpDelete("opt")]` next to `[HttpDelete("opt/{id?}")]`. When nothing fills such a value, the action gets no tool and warning [`MCP009`](#troubleshooting).
- No route value can be `.` or `..`, nor have such a segment, as a catch-all value can: `System.Uri` removes a dot segment from the URL, and with `..` the segment before it, so `files/../secret` becomes `secret`. Escaping does not help, as it decodes `%2E` first. A required route value cannot be empty either.

To tell whether another action may be served at a URL, the generator compares the templates of all actions it sees, of controllers and Minimal API endpoints alike, those kept out of MCP included. It compares their structure: literal segments ignoring case, and route values by position, whatever their names, constraints and defaults. The app serves a URL with the route that comes first where routes differ: a literal segment comes before a route value. Where the structure cannot tell, the value is required. The generator does not see an action served for every HTTP method, such as one with `[Route]` and no HTTP method attribute, nor routes from conventional routing or a Minimal API's `Map`, and it does not compare a route's `Order`.

A client can still send such a value, `null` or an empty string for a required one. The tool then calls no API and returns an error result: `The argument 'id' fills the route value {id} of the API's URL, which cannot be empty, '.' or '..'.` For a property that fills the value, it names the parameter, as the input schema does: `The argument 'q' has a property that fills the route value {id} ...`. So it does a parameter that fills a route value of another name: `The argument 'id' fills the route value {productId} ...` for `[FromRoute(Name = "productId")] int id`.

### Generated Code Example

For `ProductsController.GetById(Guid id)` in the demo, the generator creates:

```csharp
[McpServerToolType]
public static class ProductsController_GetByIdTool
{
    [McpServerTool(Name = "Products_GetById", Title = "Get by id", UseStructuredContent = true, OutputSchemaType = typeof(global::DemoApi.Models.Product), ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [global::Api.ToMcp.Runtime.McpGeneratedTool(IsOutputNullable = false)]
    [global::Api.ToMcp.Runtime.McpRequiredScope(McpScope.Read)]
    [global::Api.ToMcp.Runtime.McpToolEndpoint("GET", "/api/products/{id:guid}", Controller = "DemoApi.Controllers.ProductsController", Action = "GetById")]
    [Description("Gets a product by its unique identifier.")]
    public static async Task<object> InvokeAsync(
        IMcpHttpInvoker invoker,
        [Description("The unique identifier of the product to retrieve.")] System.Guid id,
        System.Threading.CancellationToken cancellationToken = default
    )
    {
        var routeid = System.Uri.EscapeDataString(global::Api.ToMcp.Runtime.Services.McpRequestValueFormatter.Format(id));
        if (global::Api.ToMcp.Runtime.Services.McpRequestValueFormatter.ChangesThePath(routeid, isRequired: true))
            return new CallToolResult { IsError = true, Content = { new TextContentBlock { Text = "The argument 'id' fills the route value {id} of the API's URL, which cannot be empty, '.' or '..'." } } };
        var route = $"/api/products/{routeid}";
        await invoker.BeforeInvokeAsync(McpScope.Read, cancellationToken);
        return global::Api.ToMcp.Runtime.Services.McpStructuredOutput.FromResult(await invoker.GetAsync(route, cancellationToken));
    }
}
```

On success `McpStructuredOutput.FromResult` returns the parsed body, which the SDK sends as structured content; on an error it returns the invoker's `CallToolResult` unchanged. A route value that would change the URL's path, empty where the route needs one, `.` or `..`, returns an error result before the API is called, as [Required and optional arguments](#required-and-optional-arguments) describes. `[McpGeneratedTool]` is for `AddMcpTools`, which builds the output schema from it. `[McpRequiredScope]` names the scope the tool passes to `BeforeInvokeAsync`, which [OAuth sign-in discovery](#oauth-sign-in-claudeai-chatgpt-mcp-inspector) reads before the tool runs. `[McpToolEndpoint]` names the endpoint the tool calls, whose access rules decide [who sees the tool](#who-sees-which-tools). Every generated tool has both. A tool without an output schema returns the invoker's `CallToolResult` directly, as `Task<CallToolResult>`.

The tool's arguments keep the names of the action's parameters, as MCP passes them by name. The tool's own parameters and variables, `invoker`, `cancellationToken`, `route`, `queryParts`, `bodyJson`, `headers`, `formParts`, `request` and `route<name>` for each route value, give way to them: one that an action parameter already has gets a number, such as `route2`, and a type the tool refers to, `System`, `JsonSerializer` or `McpScope`, is written as `global::...` when a parameter has its name.

## Migrating from 3.x

4.0 lists a caller only the tools of endpoints they may use; 3.x listed every tool to everyone. See [Who Sees Which Tools](#who-sees-which-tools). Calls are unchanged. Check these:

- ⚠️ **`MapMcpEndpoint(..., allowAnonymous: true)`.** A caller without a token no longer sees the tools of endpoints that require sign-in. Remove `allowAnonymous` to have the MCP endpoint ask for sign-in.
- ⚠️ **Authorization handlers that need the call's arguments**, such as a record's owner. Their tools are hidden until the handler lets the list through with `IsMcpToolListing()`; see [How a rule is checked](#how-a-rule-is-checked).
- **An invoker of your own that signs the API request in as someone else.** The list goes by the caller of the MCP endpoint, so that caller needs the access themselves to see the tools.
- ⚠️ **Middleware, authorization handlers and filters that do something about each request**, such as to write an audit log or lock an account after refusals. They now also run for each tool whenever a client lists the tools, and have to leave those requests out with `IsMcpToolListing()`; see [How a rule is checked](#how-a-rule-is-checked).
- **A library with generated tools.** Rebuild it with 4.0; tools generated by an older version are not listed.
- **`AddNegotiate()`.** In 3.x, every tool call got `HTTP 500`. Now a tool runs as the caller's Windows user; see [Windows sign-in](#windows-sign-in).
- **An authentication handler of your own that reads `Negotiate` tokens.** A tool's request no longer carries the caller's.
- **`EnableEndpointRouting = false`, as `app.UseMvc()` needs.** Such an app lists no generated tools. Remove the setting, and replace `app.UseMvc()` with `app.MapControllers()`.

## Migrating from 2.x

3.0 removes the HTTP path: a tool's API request always runs in process, through your app's own request pipeline, and nothing in the package sends it over the network. `McpScopeOptions.AreApiCallsInProcess`, the public constructor of `McpHttpInvoker` and the `X-Forwarded-Proto` header the invoker sent to a loopback address are gone, so remove `options.AreApiCallsInProcess = ...` from `AddMcpTools`. For each reason to call over HTTP in 2.x, this is what to do now:

- **Message handlers, default headers and timeout of the invoker's `HttpClient`.** Nothing: they apply in process. A handler added with `AddHttpMessageHandler`, `AddStandardResilienceHandler` and `AddLogger`, the `DefaultRequestHeaders` and the `Timeout` of the client `IMcpHttpInvoker` run around every tool's request. See [Custom HTTP Invocation](#custom-http-invocation).
- **A rate limiter partitioned by client address or connection.** The tool's request carries the MCP request's connection, so such a limiter counts it against the client that holds the MCP request. Tell it apart with `HttpContext.IsMcpToolRequest()` and give it a partition of its own for each client; see [Telling a tool's request apart](#telling-a-tools-request-apart).
- **An IP allow list that let the tool's request in because it came from loopback.** Over HTTP the tool's request came from the server itself; now it carries the MCP client's address. A list that holds the MCP endpoint and your API alike needs nothing, as the client passed it on the MCP request. A list that admitted the tool's request only for its loopback address now refuses it: admit a request for which `HttpContext.IsMcpToolRequest()` is true instead, which no client can fake, and which, as loopback did, lets in every client of the MCP endpoint.
- **Hosting's request logs, span and metrics.** They cover the tool's request in process, marked with `api_to_mcp.tool_request = true`, so dashboards and alerts count each tool's API request; filter `http.server.request.duration`, the logs and the spans on that tag to leave them out. Two counts differ from 2.x: `http.server.active_requests` carries no such tag, as it carries only the method and the scheme, so it counts a tool's request with no way to leave it out; and hosting's `EventSource` counters, such as `total-requests` and `requests-per-second` in `dotnet-counters`, no longer count it. Count requests with `http.server.request.duration` instead. See [Correlating Tool Calls with API Logs](#correlating-tool-calls-with-api-logs).
- **The server's request limits.** Kestrel's `MaxRequestLineSize`, `MaxRequestHeadersTotalSize` and `MaxRequestHeaderCount`, and the server's `MaxRequestBodySize`, hold the tool's request in process; see [The server's limits](#the-servers-limits). What held a request outside the app no longer holds the tool's: under IIS, its request filtering in `web.config`, such as `maxAllowedContentLength`, `maxUrl` and `maxQueryString`, and the limits HTTP.sys takes from the registry, there and under HTTP.sys, such as `MaxFieldLength` and `MaxRequestBytes`. Give the body a limit of the app's own with `IISServerOptions.MaxRequestBodySize`, `HttpSysOptions.MaxRequestBodySize` or `[RequestSizeLimit]`, and check a URL or a header limit you rely on in a middleware of your own.
- **The Windows user under IIS.** A tool's request over HTTP had no Windows user either, unless the invoker's client sent the app pool's credentials, as an `HttpClientHandler` with `UseDefaultCredentials` does. In process the tool's request never has one, so an action that requires Windows authentication answers `401` or `500`; see [Under IIS](#under-iis). Keep such an action from MCP with `[McpIgnore]`, or authorize it by the token the MCP request's `Authorization` carries.
- **Your API at another host or port of the same app**, which tools reached through `McpTools:BaseUrl`, as when its endpoints answer only there with `RequireHost`. The tool's request now takes the MCP request's host and connection, and `McpTools:BaseUrl` names only a request that has no MCP request; see [Base URL Resolution](#base-url-resolution). For `RequireHost`, name the request at the API's host with a message handler of the invoker's client, below; the app sees the `Host` it sets. A branch on `HttpContext.Connection.LocalPort` sees the MCP request's port: let a request for which `HttpContext.IsMcpToolRequest()` is true into the API's branch too, or serve the MCP endpoint at the API's port.

  ```csharp
  builder.Services.AddHttpClient(nameof(IMcpHttpInvoker)).AddHttpMessageHandler(() => new ApiHostHandler());

  public sealed class ApiHostHandler : DelegatingHandler
  {
      protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
      {
          request.Headers.Host = "api.example.com:5000";
          return base.SendAsync(request, cancellationToken);
      }
  }
  ```

- **Tools that called another server through `McpTools:BaseUrl`.** `McpTools:BaseUrl` now only names a request that has no MCP request to take its address from, and nothing is sent there; see [Base URL Resolution](#base-url-resolution). Register an invoker of your own that sends the request to that server, after `AddMcpTools`:

  ```csharp
  builder.Services.AddMcpTools(Assembly.GetExecutingAssembly());
  builder.Services.AddHttpClient<RemoteApiInvoker>(client => client.BaseAddress = new Uri("https://api.internal.example.com/"));
  builder.Services.AddTransient<IMcpHttpInvoker>(services => services.GetRequiredService<RemoteApiInvoker>());
  ```

  ```csharp
  using System.Net.Mime;
  using System.Text;
  using Api.ToMcp.Abstractions.Scopes;
  using Api.ToMcp.Runtime;
  using Microsoft.Net.Http.Headers;
  using ModelContextProtocol.Protocol;

  public sealed class RemoteApiInvoker : IMcpHttpRequestInvoker
  {
      private readonly HttpClient _httpClient;
      private readonly IHttpContextAccessor _httpContextAccessor;

      public RemoteApiInvoker(HttpClient httpClient, IHttpContextAccessor httpContextAccessor)
      {
          _httpClient = httpClient;
          _httpContextAccessor = httpContextAccessor;
      }

      public Task<CallToolResult> GetAsync(string route, CancellationToken ct = default) =>
          SendAsync(new McpHttpRequest(HttpMethod.Get, route), ct);

      public Task<CallToolResult> PostAsync(string route, string? jsonBody, CancellationToken ct = default) =>
          SendAsync(new McpHttpRequest(HttpMethod.Post, route) { JsonBody = jsonBody }, ct);

      public Task<CallToolResult> PutAsync(string route, string? jsonBody, CancellationToken ct = default) =>
          SendAsync(new McpHttpRequest(HttpMethod.Put, route) { JsonBody = jsonBody }, ct);

      public Task<CallToolResult> PatchAsync(string route, string? jsonBody, CancellationToken ct = default) =>
          SendAsync(new McpHttpRequest(HttpMethod.Patch, route) { JsonBody = jsonBody }, ct);

      public Task<CallToolResult> DeleteAsync(string route, CancellationToken ct = default) =>
          SendAsync(new McpHttpRequest(HttpMethod.Delete, route), ct);

      public Task BeforeInvokeAsync(McpScope requiredScope, CancellationToken ct = default) => Task.CompletedTask;

      public async Task<CallToolResult> SendAsync(McpHttpRequest request, CancellationToken ct = default)
      {
          using var message = new HttpRequestMessage(request.Method, request.Route.TrimStart('/'));
          var authorization = _httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();
          if (!string.IsNullOrEmpty(authorization))
          {
              message.Headers.TryAddWithoutValidation(HeaderNames.Authorization, authorization);
          }

          foreach (var (name, value) in request.Headers)
          {
              message.Headers.TryAddWithoutValidation(name, value);
          }

          if (request.JsonBody is not null)
          {
              message.Content = new StringContent(request.JsonBody, Encoding.UTF8, MediaTypeNames.Application.Json);
          }
          else if (request.FormBody is not null)
          {
              message.Content = new StringContent(request.FormBody, Encoding.UTF8, MediaTypeNames.Application.FormUrlEncoded);
          }

          using var response = await _httpClient.SendAsync(message, ct);
          var body = await response.Content.ReadAsStringAsync(ct);

          return new CallToolResult
          {
              IsError = !response.IsSuccessStatusCode,
              Content = { new TextContentBlock { Text = response.IsSuccessStatusCode ? body : $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase} - {body}" } }
          };
      }
  }
  ```

  The base address ends with `/`, so a path in it stays in front of the route. The invoker forwards the caller's `Authorization`, as the default one does, but runs no scope validation, which the default invoker runs in `BeforeInvokeAsync` when `ClaimToScopeMapper` is set, and sends every header of `McpHttpRequest` as it is, where the default invoker refuses one the app trusts from its proxy. Give its `HttpClient` a name of its own, as the typed client `RemoteApiInvoker` has: the client named `IMcpHttpInvoker` serves only the default invoker's requests, in process, and refuses any other, so `services.AddHttpClient<IMcpHttpInvoker, RemoteApiInvoker>()`, which gives its client that name, would fail every call.
- **An invoker of your own registered as a typed client**, with `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>()`. Its client takes the name `IMcpHttpInvoker`, which `AddMcpTools` gives the default invoker's client: every request it sends through it now fails with an `InvalidOperationException`, rather than reaching the address it named, as in 2.x, or being run by your app. Give the client a name of its own: `services.AddHttpClient<IMcpHttpInvoker, MyInvoker>("MyInvoker")`.
- **Tests that gave the invoker a `TestServer` handler**, with `services.AddHttpClient<IMcpHttpInvoker, McpHttpInvoker>().ConfigurePrimaryHttpMessageHandler(...)`. Remove the registration: under `WebApplicationFactory` the tools run in process, through the test server's pipeline. Left in, it makes every tool call fail with an `InvalidOperationException` that says to remove it. A primary handler set with `services.AddHttpClient(nameof(IMcpHttpInvoker)).ConfigurePrimaryHttpMessageHandler(...)` never gets a request any more, and can go too.
- **Code that created `McpHttpInvoker` with its constructor.** Resolve `IMcpHttpInvoker` from the app's services instead. Called outside an MCP request, as from a test, it names the request at the [base URL](#base-url-resolution), which under `WebApplicationFactory` needs `McpTools:BaseUrl`, as the test server is bound to no address. A decorator that wrapped an invoker it created must not resolve `IMcpHttpInvoker` in its own registration: that resolves the decorator itself, again and again, until the stack overflows. Register it over the registration `AddMcpTools` made:

  ```csharp
  builder.Services.AddMcpTools(Assembly.GetExecutingAssembly());
  var invokerRegistration = builder.Services.Last(x => x.ServiceType == typeof(IMcpHttpInvoker));
  builder.Services.AddTransient<IMcpHttpInvoker>(services =>
      new AuditingInvoker((IMcpHttpRequestInvoker)invokerRegistration.ImplementationFactory!(services)));
  ```

  `AuditingInvoker` is your decorator; implement `IMcpHttpRequestInvoker` and hand its `SendAsync` on too, or the tools that send headers or a form return an error result, as [Custom HTTP Invocation](#custom-http-invocation) says.
- **An app behind a TLS-terminating proxy**, which needed `McpTools:BaseUrl` or loopback among its `KnownProxies`: nothing. The tool's request takes the MCP request's scheme and host, and is not redirected.

Two smaller changes come with it. `DefaultBaseUrlProvider` has one constructor, without the `IHttpContextAccessor`, and no longer fails for an `http://` binding off loopback under an HTTPS MCP request, as it names a request rather than calls it; nor does it prefer a binding on loopback. And an action of an `[ApiController]` that requires a `traceparent`, `tracestate`, `baggage`, `Correlation-Context` or `X-Forwarded-Proto` header now gets no tool and build warning [`MCP009`](#troubleshooting), and a Minimal API endpoint that requires one `MCP010`, as the tool's request never carries one; make the parameter optional. An action without `[ApiController]` keeps its tool, as MVC runs it with the parameter null; see [Headers a tool never sets](#headers-a-tool-never-sets).

## Requirements

- .NET 8.0 or later
- ASP.NET Core with controllers or Minimal API endpoints (see [Limitations](#limitations))
- `ModelContextProtocol.AspNetCore` **`2.2.0`** — this is a transitive dependency of the package. **Do not add a different version of any `ModelContextProtocol.*` package to your app.** The MCP SDK makes breaking API changes between versions; a version mismatch causes a `MissingMethodException` at startup (see [Troubleshooting](#troubleshooting)). Either omit the reference entirely and let it flow transitively, or pin the exact same version.

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
