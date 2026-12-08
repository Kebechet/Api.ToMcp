using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Api.ToMcp.Generator.Models;

namespace Api.ToMcp.Generator.Parsing
{
    internal static partial class ActionMethodAnalyzer
    {
        private const string McpExposeAttributeFullName = "Api.ToMcp.Abstractions.McpExposeAttribute";
        private const string McpIgnoreAttributeFullName = "Api.ToMcp.Abstractions.McpIgnoreAttribute";
        private const string McpToolsetAttributeFullName = "Api.ToMcp.Abstractions.McpToolsetAttribute";
        private const string NonActionAttributeFullName = "Microsoft.AspNetCore.Mvc.NonActionAttribute";
        private const string ActionNameAttributeName = "ActionNameAttribute";
        private const string ApiVersionAttributeName = "ApiVersionAttribute";
        private const string ScopePropertyName = "Scope";
        private const string XmlDocSummaryStartTag = "<summary>";
        private const string XmlDocSummaryEndTag = "</summary>";

        /// <summary>
        /// A <c>&lt;param name="..."&gt;</c> element of an XML doc comment: its name, then its text.
        /// </summary>
        private const string XmlDocParamPattern = "<param name=\"([^\"]+)\">(.*?)</param>";
        private const string ToolNamePropertyName = "ToolName";
        private const string TitlePropertyName = "Title";
        private const string DescriptionPropertyName = "Description";
        private const string AsyncSuffix = "Async";
        private const string ReadOnlyHintPropertyName = "ReadOnly";
        private const string DestructiveHintPropertyName = "Destructive";
        private const string IdempotentHintPropertyName = "Idempotent";
        private const string OpenWorldHintPropertyName = "OpenWorld";
        private const string AttributeUsageInheritedPropertyName = "Inherited";
        private const string PropertyPathSeparator = ".";
        private const string SystemNamespaceName = "System";
        private const string MicrosoftNamespaceName = "Microsoft";

        /// <summary>
        /// The HTTP methods a tool calls an action with, the ones <c>IMcpHttpInvoker</c> sends.
        /// </summary>
        private static readonly HashSet<string> ToolHttpMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            HttpMethodNames.Get,
            HttpMethodNames.Post,
            HttpMethodNames.Put,
            HttpMethodNames.Patch,
            HttpMethodNames.Delete
        };

        /// <summary>
        /// The HTTP method and route templates each action declaration's routing attributes give, and its XML docs. Like the
        /// flow analysis of its body, they are the declaration's, the same for every controller that inherits the action,
        /// so they are read once per compilation; the route's tokens and prefix are each controller's.
        /// </summary>
        private static readonly CompilationCache<IMethodSymbol, HttpMethodInfo?> HttpMethodInfos =
            new CompilationCache<IMethodSymbol, HttpMethodInfo?>(SymbolEqualityComparer.Default);

        /// <summary>
        /// The types MVC binds from a source of their own, resolved once per compilation, and whether a property's type is
        /// assignable to one of them, which every complex parameter of every action asks of each of its properties.
        /// </summary>
        private static readonly CompilationCache<Compilation, ImmutableArray<ITypeSymbol>> OwnBindingSourceTypes =
            new CompilationCache<Compilation, ImmutableArray<ITypeSymbol>>(EqualityComparer<Compilation>.Default);

        private static readonly CompilationCache<ITypeSymbol, bool> HasOwnBindingSourceByType =
            new CompilationCache<ITypeSymbol, bool>(SymbolEqualityComparer.Default);

        /// <summary>
        /// The form file types, resolved once per compilation, and where in each parameter type a form file is.
        /// </summary>
        private static readonly CompilationCache<Compilation, ImmutableArray<ITypeSymbol>> FormFileTypes =
            new CompilationCache<Compilation, ImmutableArray<ITypeSymbol>>(EqualityComparer<Compilation>.Default);

        private static readonly CompilationCache<ITypeSymbol, string?> FormFilePaths =
            new CompilationCache<ITypeSymbol, string?>(SymbolEqualityComparer.Default);

        private static readonly CompilationCache<IMethodSymbol, string?> XmlDocSummaries =
            new CompilationCache<IMethodSymbol, string?>(SymbolEqualityComparer.Default);

        private static readonly CompilationCache<IMethodSymbol, IReadOnlyDictionary<string, string>> XmlDocParams =
            new CompilationCache<IMethodSymbol, IReadOnlyDictionary<string, string>>(SymbolEqualityComparer.Default);

        /// <param name="routePrefixProblem">
        /// Why the controller's route template cannot be read, as a clause of MCP009's message, or null when it can.
        /// </param>
        /// <param name="otherRoutePrefixes">The templates of the controller's other routes, which MVC serves each action at too.</param>
        public static ImmutableArray<ActionInfoModel> GetActions(
            INamedTypeSymbol controller,
            string? routePrefix,
            string? routePrefixProblem,
            Compilation compilation,
            CancellationToken ct,
            IReadOnlyList<string>? otherRoutePrefixes = null)
        {
            var builder = ImmutableArray.CreateBuilder<ActionInfoModel>();
            var controllerMcpExposeAttr = FindNearestAttribute(controller, x => x.BaseType, IsMcpExposeAttribute);
            var controllerScope = GetDeclaredScope(controllerMcpExposeAttr);
            var controllerToolset = FindNearestAttribute(controller, x => x.BaseType, IsMcpToolsetAttribute);
            var isApiController = IsApiController(controller);

            foreach (var method in GetPublicMethods(controller))
            {
                ct.ThrowIfCancellationRequested();

                if (!IsAction(method))
                    continue;

                var httpInfo = HttpMethodInfos.GetOrAdd(compilation, method.OriginalDefinition, x => GetHttpMethodInfo(x, compilation, ct));
                if (httpInfo == null)
                    continue;

                // An absolute template replaces the controller's, so an unreadable one does not matter to it.
                var routeProblem = httpInfo.Value.Problem ??
                    (IsAbsoluteTemplate(httpInfo.Value.Template) ? null : routePrefixProblem);

                var (parameters, parameterProblem) = AnalyzeParameters(method, httpInfo.Value.Method, isApiController, compilation, ct);
                parameterProblem ??= GetFormProblem(method, controller, parameters, httpInfo.Value.Method);
                var returnType = AnalyzeReturnType(method);
                var responseType = ResponseTypeResolver.Resolve(method, controller, compilation);

                var fullRoute = BuildFullRoute(routePrefix, httpInfo.Value.Template, controller.Name, GetRouteActionName(method));
                fullRoute = ResolveApiVersionInRoute(fullRoute, controller, method);
                var servedRoutes = httpInfo.Value.ServedRoutes
                    .Select(x => new ServedRouteModel
                    {
                        Template = ResolveApiVersionInRoute(BuildFullRoute(routePrefix, x.Template, controller.Name, GetRouteActionName(method)), controller, method),
                        HttpMethods = x.HttpMethods.ToImmutableArray()
                    })
                    .ToImmutableArray();

                // MVC combines each route of the action with each of the controller's, unless the action's is absolute.
                var otherControllerRoutes = (otherRoutePrefixes ?? Array.Empty<string>())
                    .SelectMany(prefix => httpInfo.Value.ServedRoutes
                        .Where(x => !IsAbsoluteTemplate(x.Template))
                        .Select(x => new ServedRouteModel
                        {
                            Template = ResolveApiVersionInRoute(BuildFullRoute(prefix, x.Template, controller.Name, GetRouteActionName(method)), controller, method),
                            HttpMethods = x.HttpMethods.ToImmutableArray()
                        }))
                    .ToImmutableArray();

                string? customToolName = null;
                string? customTitle = null;
                string? customDescription = null;
                // An action that names a scope, McpScope.None included, overrides the controller's; None then means
                // the HTTP method's scope, so inheriting the controller's Read cannot open a POST to a read-only grant.
                var actionMcpExposeAttr = FindNearestAttribute(method, x => x.OverriddenMethod, IsMcpExposeAttribute);
                var declaredScope = GetDeclaredScope(actionMcpExposeAttr) ?? controllerScope;
                var requiredScope = declaredScope is null or McpScopeModel.None
                    ? GetRequiredScope(httpInfo.Value.Method)
                    : declaredScope.Value;

                // Like scope and hints, exposure, tool name, description and title follow the nearest action-level
                // [McpExpose], an overridden base action's included; a controller's title is never read, because one
                // title cannot name all its actions.
                if (actionMcpExposeAttr != null)
                {
                    foreach (var namedArg in actionMcpExposeAttr.NamedArguments)
                    {
                        if (namedArg.Key == ToolNamePropertyName && namedArg.Value.Value is string tn)
                            customToolName = tn;
                        if (namedArg.Key == DescriptionPropertyName && namedArg.Value.Value is string desc)
                            customDescription = desc;
                        if (namedArg.Key == TitlePropertyName && namedArg.Value.Value is string title && !string.IsNullOrWhiteSpace(title))
                            customTitle = title;
                    }
                }

                builder.Add(new ActionInfoModel
                {
                    Name = method.Name,
                    ControllerName = controller.Name,
                    HttpMethod = httpInfo.Value.Method,
                    RouteTemplate = fullRoute,
                    RouteProblem = routeProblem,
                    ParameterProblem = parameterProblem,
                    Parameters = parameters,
                    ReturnType = returnType,
                    HasMcpExposeAttribute = actionMcpExposeAttr != null,
                    HasMcpIgnoreAttribute = FindNearestAttribute(method, x => x.OverriddenMethod, IsMcpIgnoreAttribute) != null,
                    XmlDocSummary = XmlDocSummaries.GetOrAdd(compilation, method.OriginalDefinition, GetXmlDocSummary),
                    CustomToolName = customToolName,
                    Title = customTitle ?? ToolTitleBuilder.Build(customToolName, TrimSuffix(method.Name, AsyncSuffix)),
                    CustomDescription = customDescription,
                    IsApiController = isApiController,
                    RequiredScope = requiredScope,
                    Annotations = GetToolAnnotations(httpInfo.Value.Method, requiredScope, actionMcpExposeAttr, controllerMcpExposeAttr),
                    Toolsets = GetToolsets(FindNearestAttribute(method, x => x.OverriddenMethod, IsMcpToolsetAttribute) ?? controllerToolset),
                    OutputSchemaType = responseType.SuccessType is null ? null : ResponseTypeResolver.ToTypeOfOperand(responseType.SuccessType),
                    BodyToAnalyze = responseType.SuccessType is null || responseType.HasBodylessSuccess
                        ? null
                        : EmptyResponseAnalyzer.GetBodyToAnalyze(method, ct),
                    // An action of a referenced assembly has no place in source, so its warnings point at the controller
                    // that inherits it, where a #pragma or an .editorconfig section can suppress them.
                    SourceLocation = SourceLocationModel.From(
                        method.Locations.FirstOrDefault(x => x.IsInSource) ?? controller.Locations.FirstOrDefault(x => x.IsInSource)),
                    ServedRoutes = servedRoutes,
                    OtherControllerRoutes = otherControllerRoutes
                });
            }

            return builder.ToImmutable();
        }

        /// <summary>
        /// The names of the controller's actions, as MVC finds them, whatever HTTP methods MVC serves them for.
        /// </summary>
        public static ImmutableArray<string> GetActionNames(INamedTypeSymbol controller)
        {
            return GetPublicMethods(controller)
                .Where(IsAction)
                .Select(x => x.Name)
                .Distinct(StringComparer.Ordinal)
                .ToImmutableArray();
        }

        /// <summary>
        /// The public methods MVC lists for a controller, as reflection's <c>GetMethods()</c> lists them: the class's own,
        /// then those of each base class up to the framework's <c>ControllerBase</c>, whose own are never actions. A
        /// method an override replaces is listed once, as the most derived override; one hidden with <c>new</c> is
        /// listed beside the method that hides it, as reflection lists it.
        /// </summary>
        private static IEnumerable<IMethodSymbol> GetPublicMethods(INamedTypeSymbol controller)
        {
            var overriddenMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);

            for (var type = controller; type != null && !IsFrameworkBaseType(type); type = type.BaseType)
            {
                foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
                {
                    if (overriddenMethods.Contains(method))
                        continue;

                    for (var overriddenMethod = method.OverriddenMethod; overriddenMethod != null; overriddenMethod = overriddenMethod.OverriddenMethod)
                        overriddenMethods.Add(overriddenMethod);

                    if (method.DeclaredAccessibility == Accessibility.Public)
                        yield return method;
                }
            }
        }

        internal static bool IsFrameworkBaseType(INamedTypeSymbol type)
        {
            return type.SpecialType == SpecialType.System_Object ||
                type.ToDisplayString() is KnownTypeNames.ControllerBase or KnownTypeNames.Controller;
        }

        /// <summary>
        /// MVC's rule for which public methods of a controller are actions (<c>DefaultApplicationModelProvider.IsAction</c>):
        /// an ordinary instance method without type parameters and without <c>[NonAction]</c>, which an override inherits
        /// from the method it replaces, that was not first declared on <c>object</c>, such as an override of
        /// <c>ToString()</c>, and does not implement <c>IDisposable.Dispose</c>.
        /// </summary>
        private static bool IsAction(IMethodSymbol method)
        {
            var baseDefinition = GetBaseDefinition(method);

            return method.MethodKind == MethodKind.Ordinary &&
                !method.IsStatic &&
                !method.IsAbstract &&
                !method.IsGenericMethod &&
                baseDefinition.ContainingType.SpecialType != SpecialType.System_Object &&
                !IsDisposeImplementation(baseDefinition) &&
                FindNearestAttribute(method, x => x.OverriddenMethod, x => x.AttributeClass?.ToDisplayString() == NonActionAttributeFullName) is null;
        }

        /// <summary>
        /// Whether the method, as first declared, is how its class implements <c>IDisposable.Dispose</c>. MVC checks the
        /// first declaration, so an override of it is no action either, while a method hiding it with <c>new</c> is one.
        /// </summary>
        private static bool IsDisposeImplementation(IMethodSymbol baseDefinition)
        {
            var declaringType = baseDefinition.ContainingType;
            var dispose = declaringType.AllInterfaces
                .FirstOrDefault(x => x.SpecialType == SpecialType.System_IDisposable)?
                .GetMembers(nameof(IDisposable.Dispose))
                .FirstOrDefault();

            return dispose != null &&
                SymbolEqualityComparer.Default.Equals(declaringType.FindImplementationForInterfaceMember(dispose), baseDefinition);
        }

        /// <summary>
        /// The HTTP method and template a tool calls the action with, read from its routing attributes as MVC reads them.
        /// MVC takes the attributes that give a route template (<c>[Route]</c>, an <c>[Http*]</c>, <c>[AcceptVerbs]</c> or
        /// another <c>IRouteTemplateProvider</c>) as a whole: from the action if it declares any, else from the method it
        /// overrides as first declared, skipping the overrides in between, as reflection's <c>GetBaseDefinition()</c> does.
        /// Other <c>IActionHttpMethodProvider</c> attributes it reads as the action inherits them. Of the routes MVC serves
        /// the action at (<c>DefaultApplicationModelProvider.CreateSelectors</c>), the tool takes the first with an HTTP
        /// method it sends, and every route it serves the action at. Null when no route has one, such as a <c>[Route]</c>
        /// alone, which MVC serves for every method, or an <c>[HttpHead]</c>; a problem when the route that may have one
        /// cannot be read.
        /// </summary>
        private static HttpMethodInfo? GetHttpMethodInfo(IMethodSymbol method, Compilation compilation, CancellationToken ct)
        {
            var routedMethod = method.GetAttributes().Any(RouteAttributeReader.IsRouteTemplateProvider) ? method : GetBaseDefinition(method);
            var routeAttributes = routedMethod.GetAttributes()
                .Where(RouteAttributeReader.IsRouteTemplateProvider)
                .Select(x => RouteAttributeReader.Read(x, compilation, ct))
                .ToList();
            var httpMethodAttributes = GetInheritedAttributes(method)
                .Where(x => RouteAttributeReader.IsHttpMethodProvider(x) && !RouteAttributeReader.IsRouteTemplateProvider(x))
                .Select(x => RouteAttributeReader.Read(x, compilation, ct))
                .ToList();

            var selectors = GetRouteSelectors(routeAttributes, httpMethodAttributes);
            string? problem = null;
            string? httpMethod = null;
            foreach (var (route, httpMethodProviders) in selectors)
            {
                if (route is { IsTemplateKnown: false })
                {
                    problem ??= $"the generator cannot read the route template of its [{route.DisplayName}] attribute, as {route.TemplateProblem}";
                    continue;
                }

                httpMethod = httpMethodProviders
                    .Where(x => x.AreHttpMethodsKnown)
                    .SelectMany(x => x.HttpMethods)
                    .FirstOrDefault(ToolHttpMethods.Contains);
                if (httpMethod != null)
                    break;

                var unreadable = httpMethodProviders.FirstOrDefault(x => !x.AreHttpMethodsKnown);
                if (unreadable != null)
                {
                    problem ??= $"the generator cannot read the HTTP methods of its [{unreadable.DisplayName}] attribute, as {unreadable.HttpMethodsProblem}";
                }
            }

            if (httpMethod is null)
            {
                return problem is null ? null : new HttpMethodInfo("", null, problem, Array.Empty<(string?, IReadOnlyList<string>)>());
            }

            // MVC serves the method at each route that gives it, and at each that gives none, which serves every method.
            // Of those the tool takes the first with a template of its own: on the controller's route alone MVC would still
            // read a parameter another route names from a route value, which that URL lacks.
            var servingRoutes = selectors
                .Where(x => x.Route is not { IsTemplateKnown: false } &&
                    (x.HttpMethodProviders.Count == 0 || x.HttpMethodProviders.Any(provider => provider.AreHttpMethodsKnown && provider.HttpMethods.Contains(httpMethod))))
                .Select(x => x.Route)
                .ToList();
            var servingRoute = servingRoutes.FirstOrDefault(x => x?.Template != null) ?? servingRoutes.First();

            // A route whose HTTP methods cannot be read may serve any of them.
            var servedRoutes = selectors
                .Where(x => x.Route is not { IsTemplateKnown: false })
                .Select(x => (x.Route?.Template, (IReadOnlyList<string>)(x.HttpMethodProviders.All(provider => provider.AreHttpMethodsKnown)
                    ? x.HttpMethodProviders.SelectMany(provider => provider.HttpMethods).Distinct(StringComparer.Ordinal).ToList()
                    : new List<string>())))
                .ToList();

            return new HttpMethodInfo(httpMethod, servingRoute?.Template, null, servedRoutes);
        }

        /// <param name="Template">The template of the route the tool calls, or null for the controller's route alone.</param>
        /// <param name="ServedRoutes">
        /// Every route MVC serves the action at whose template can be read, with the HTTP methods it serves it for, or none
        /// for every method.
        /// </param>
        private readonly record struct HttpMethodInfo(
            string Method,
            string? Template,
            string? Problem,
            IReadOnlyList<(string? Template, IReadOnlyList<string> HttpMethods)> ServedRoutes);

        /// <summary>
        /// The routes MVC serves an action at, each with the attributes that give its HTTP methods, as
        /// <c>DefaultApplicationModelProvider.CreateSelectors</c> groups them: a route attribute that sets a template, a
        /// name or an order defines a route of its own, which an <c>[Http*]</c> one serves for its methods alone, and any
        /// other for the methods of the remaining attributes. Those, a bare <c>[HttpGet]</c> say, get a route of their own,
        /// the controller's, unless such an other attribute takes them, as <c>[Route("search")]</c> does.
        /// </summary>
        private static List<(RouteAttributeInfo? Route, List<RouteAttributeInfo> HttpMethodProviders)> GetRouteSelectors(
            List<RouteAttributeInfo> routeAttributes,
            List<RouteAttributeInfo> httpMethodAttributes)
        {
            var routeDefiningAttributes = routeAttributes.Where(x => x.DefinesRoute).ToList();
            var remainingHttpMethodProviders = routeAttributes
                .Where(x => !x.DefinesRoute && x.IsHttpMethodProvider)
                .Concat(httpMethodAttributes)
                .ToList();
            var hasRemainingRouteAttributes = routeAttributes.Any(x => !x.DefinesRoute) &&
                routeDefiningAttributes.All(x => x.IsHttpMethodProvider);

            var selectors = new List<(RouteAttributeInfo? Route, List<RouteAttributeInfo> HttpMethodProviders)>();
            foreach (var routeAttribute in routeDefiningAttributes)
            {
                selectors.Add((routeAttribute, routeAttribute.IsHttpMethodProvider
                    ? new List<RouteAttributeInfo> { routeAttribute }
                    : remainingHttpMethodProviders));
            }

            if (routeDefiningAttributes.Count == 0 || hasRemainingRouteAttributes)
            {
                selectors.Add((null, remainingHttpMethodProviders));
            }

            return selectors;
        }

        /// <summary>
        /// The method's attributes and those of the methods it overrides that reflection's <c>GetCustomAttributes(true)</c>
        /// returns for it: of an overridden method, those whose <c>[AttributeUsage]</c> leaves <c>Inherited</c> true.
        /// </summary>
        private static IEnumerable<AttributeData> GetInheritedAttributes(IMethodSymbol method)
        {
            for (var current = method; current != null; current = current.OverriddenMethod)
            {
                foreach (var attribute in current.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(current, method) || IsInheritedAttribute(attribute))
                        yield return attribute;
                }
            }
        }

        private static bool IsInheritedAttribute(AttributeData attribute)
        {
            if (attribute.AttributeClass is null)
                return false;

            var usage = FindNearestAttribute(
                attribute.AttributeClass,
                x => x.BaseType,
                x => x.AttributeClass?.ToDisplayString() == KnownTypeNames.AttributeUsage);

            return usage?.NamedArguments.FirstOrDefault(x => x.Key == AttributeUsageInheritedPropertyName).Value.Value is not false;
        }

        private static IMethodSymbol GetBaseDefinition(IMethodSymbol method)
        {
            var definition = method;
            while (definition.OverriddenMethod != null)
                definition = definition.OverriddenMethod;

            return definition;
        }

        /// <returns>
        /// The parameters, and why a tool cannot send what the action reads, as a clause of MCP009's message, or null when
        /// it can.
        /// </returns>
        private static (ImmutableArray<ParameterInfoModel> Parameters, string? Problem) AnalyzeParameters(
            IMethodSymbol method,
            string httpMethod,
            bool isApiController,
            Compilation compilation,
            CancellationToken ct)
        {
            var builder = ImmutableArray.CreateBuilder<ParameterInfoModel>();
            var paramDocs = XmlDocParams.GetOrAdd(compilation, method.OriginalDefinition, GetXmlDocParams);
            string? problem = null;
            var withheldHeaders = new List<(string ParameterName, string HeaderName, bool IsRequired)>();

            foreach (var param in method.Parameters)
            {
                var bindingAttributes = GetBindingAttributes(param);
                // After its own attributes MVC reads those of its type (ModelAttributes), where an id type names its binder.
                var modelAttributes = bindingAttributes.Concat(GetTypeAttributes(param.Type)).ToList();
                var bindingRequirement = GetBindingRequirement(bindingAttributes, compilation, ct);
                var declaredSource = GetDeclaredParameterSource(bindingAttributes) ??
                    (HasModelBinder(modelAttributes) ? ParameterSourceModel.Custom : null);

                // Skip service-injected parameters
                if (declaredSource == ParameterSourceModel.Services)
                    continue;

                // Skip CancellationToken
                if (param.Type.ToDisplayString() == KnownTypeNames.CancellationToken)
                    continue;

                var isSimpleType = SimpleTypeClassifier.IsSimpleType(param.Type);
                var modelName = modelAttributes.Select(GetModelName).FirstOrDefault(x => x is not null);

                // A [FromRoute] or [FromBody] parameter's properties fill route values whatever its type, as a body is JSON
                // even for a type MVC reads from one string. A complex parameter's also decide whether MVC reads it from
                // the body, and which of them fill the route or the query string when it does not.
                var properties = isSimpleType && declaredSource is not (ParameterSourceModel.Route or ParameterSourceModel.Body)
                    ? ImmutableArray<PropertyInfoModel>.Empty
                    : ExtractProperties(param.Type, compilation, ct);
                var includedPropertyNames = GetIncludedPropertyNames(modelAttributes);
                if (includedPropertyNames is not null)
                {
                    properties = properties.Select(x => includedPropertyNames.Contains(x.Name) ? x : x with { IsBindable = false }).ToImmutableArray();
                }

                // A binder of the project's binds the whole parameter, so MVC binds none of its properties one by one; and
                // MCP014 is not sure MVC binds a parameter whose own binding behavior is Never, or one it cannot follow.
                var hasBinderType = HasBinderType(modelAttributes);
                var parameterBindingBehavior = bindingAttributes.FirstOrDefault(IsBindingBehaviorAttribute);
                var isMaybeNeverBound = parameterBindingBehavior is not null && IsBindingNever(parameterBindingBehavior, compilation, ct) != false;
                if (hasBinderType || isMaybeNeverBound)
                {
                    properties = properties.Select(x => x with { IsBindable = false }).ToImmutableArray();
                }

                var source = declaredSource ?? InferParameterSource(param.Type, httpMethod, isApiController, properties);

                // The AI never chooses such a header, so it is no argument: the action gets the value the tool's request
                // carries of its own, or none, as it gets a service.
                var headerName = modelName ?? param.Name;
                if (source == ParameterSourceModel.Header && RequestHeaderRules.IsValidName(headerName) && RequestHeaderRules.IsNeverSetFromArguments(headerName))
                {
                    withheldHeaders.Add((param.Name, headerName, IsRequiredByMvc(param, bindingRequirement, isApiController)));
                    continue;
                }

                problem ??= GetParameterProblem(param, source, headerName, compilation);

                builder.Add(new ParameterInfoModel
                {
                    Name = param.Name,
                    Type = param.Type.ToDisplayString(),
                    IsNullable = param.Type.NullableAnnotation == NullableAnnotation.Annotated ||
                                 param.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T,
                    IsValueType = param.Type.IsValueType,
                    HasDefaultValue = param.HasExplicitDefaultValue,
                    DefaultValueExpression = param.HasExplicitDefaultValue ? DefaultValueExpressionBuilder.Build(param.ExplicitDefaultValue, param.Type) : null,
                    Source = source,
                    IsBindingRequired = bindingRequirement == true,
                    IsBindingRequirementUnknown = bindingRequirement is null,
                    IsDefaultRefusedAsText = param.HasExplicitDefaultValue && IsRefusedAsText(param.Type, param.ExplicitDefaultValue),
                    IsSimpleType = isSimpleType,
                    IsCollection = IsCollection(param.Type),
                    IsReadFromOneValue = !hasBinderType && !isMaybeNeverBound && IsReadFromOneValue(param.Type),
                    Properties = properties,
                    Description = paramDocs.TryGetValue(param.Name, out var doc) ? doc : null,
                    // MVC binds every parameter under the first name these give, whatever its source
                    // (BindingInfo.GetBindingInfo, then the model metadata, which reads the type's attributes too).
                    ModelName = modelName
                });
            }

            var parameters = builder.ToImmutable();
            var body = parameters.FirstOrDefault(x => x.Source == ParameterSourceModel.Body);
            var formField = parameters.FirstOrDefault(x => x.Source == ParameterSourceModel.Form);
            if (body is not null && formField is not null)
            {
                problem ??= $"it reads '{body.Name}' from a JSON body and '{formField.Name}' from a form, which one request cannot carry";
            }

            var hasBody = formField is not null || (body is not null && httpMethod is HttpMethodNames.Post or HttpMethodNames.Put or HttpMethodNames.Patch);
            var missingHeader = withheldHeaders.FirstOrDefault(x => x.IsRequired && !RequestHeaderRules.MayBeCarriedByTheRequest(x.HeaderName, hasBody));
            if (missingHeader.ParameterName is not null)
            {
                problem ??= $"its parameter '{missingHeader.ParameterName}' is read from the request header '{missingHeader.HeaderName}', {HeaderNeverCarried}";
            }

            return (parameters, problem);
        }

        /// <summary>
        /// Why the action refuses every form a tool sends, as a clause of MCP009's message, or null when it takes one: its
        /// <c>[Consumes]</c> takes no <c>application/x-www-form-urlencoded</c>, so MVC answers 415, or it checks an
        /// antiforgery token, which a tool's request does not carry, so MVC answers 400. The attribute nearest the action
        /// counts, its own before its controller's, as MVC applies them. A global filter the generator cannot see.
        /// </summary>
        private static string? GetFormProblem(IMethodSymbol method, INamedTypeSymbol controller, ImmutableArray<ParameterInfoModel> parameters, string httpMethod)
        {
            var formField = parameters.FirstOrDefault(x => x.Source == ParameterSourceModel.Form);
            if (formField is null)
            {
                return null;
            }

            var consumes = FindNearestAttribute(method, x => x.OverriddenMethod, IsConsumesAttribute) ??
                FindNearestAttribute(controller, x => x.BaseType, IsConsumesAttribute);
            if (consumes is not null && !GetConsumedContentTypes(consumes).Any(AcceptsUrlEncodedForm))
            {
                return $"it reads '{formField.Name}' from a form, which its [{RouteAttributeReader.GetDisplayName(consumes.AttributeClass!)}] does not accept: a tool sends {FormContentTypes.UrlEncoded}";
            }

            var antiforgery = FindNearestAttribute(method, x => x.OverriddenMethod, IsAntiforgeryAttribute) ??
                FindNearestAttribute(controller, x => x.BaseType, IsAntiforgeryAttribute);

            return antiforgery is not null && ChecksAntiforgeryToken(antiforgery, httpMethod)
                ? $"it reads '{formField.Name}' from a form, and its [{RouteAttributeReader.GetDisplayName(antiforgery.AttributeClass!)}] checks an antiforgery token, which a tool's request does not carry"
                : null;
        }

        private static bool IsConsumesAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass is not null && ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, KnownTypeNames.Consumes);
        }

        /// <summary>
        /// The content types a <c>[Consumes]</c> names: every string among its constructor arguments, its <c>params</c> array
        /// included.
        /// </summary>
        private static IEnumerable<string> GetConsumedContentTypes(AttributeData consumes)
        {
            return consumes.ConstructorArguments
                .SelectMany(x => x.Kind == TypedConstantKind.Array ? x.Values : ImmutableArray.Create(x))
                .Select(x => x.Value as string)
                .Where(x => x is not null)
                .Select(x => x!);
        }

        private static bool AcceptsUrlEncodedForm(string contentType)
        {
            var mediaType = contentType.Split(FormContentTypes.ParameterSeparator)[0].Trim();

            return string.Equals(mediaType, FormContentTypes.UrlEncoded, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mediaType, FormContentTypes.AnyApplication, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mediaType, FormContentTypes.Any, StringComparison.Ordinal);
        }

        private static bool IsAntiforgeryAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass is not null &&
                (ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, KnownTypeNames.ValidateAntiForgeryToken) ||
                    ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, KnownTypeNames.AutoValidateAntiforgeryToken) ||
                    ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, KnownTypeNames.IgnoreAntiforgeryToken) ||
                    ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, KnownTypeNames.RequireAntiforgeryToken));
        }

        /// <summary>
        /// Whether the antiforgery attribute makes MVC check a token: <c>[ValidateAntiForgeryToken]</c> always,
        /// <c>[AutoValidateAntiforgeryToken]</c> for every method a tool sends but GET, and <c>[RequireAntiforgeryToken]</c>
        /// unless its argument is false; <c>[IgnoreAntiforgeryToken]</c> never.
        /// </summary>
        private static bool ChecksAntiforgeryToken(AttributeData antiforgery, string httpMethod)
        {
            var attributeClass = antiforgery.AttributeClass!;
            if (ResponseTypeResolver.IsOrImplements(attributeClass, KnownTypeNames.IgnoreAntiforgeryToken))
            {
                return false;
            }

            if (ResponseTypeResolver.IsOrImplements(attributeClass, KnownTypeNames.AutoValidateAntiforgeryToken))
            {
                return httpMethod != HttpMethodNames.Get;
            }

            if (ResponseTypeResolver.IsOrImplements(attributeClass, KnownTypeNames.RequireAntiforgeryToken))
            {
                return antiforgery.ConstructorArguments.FirstOrDefault().Value is not false;
            }

            return true;
        }

        /// <summary>
        /// Whether MVC refuses a request without a value for the parameter, with <c>400</c>: an <c>[ApiController]</c> does
        /// for one with <c>[BindRequired]</c> or <c>[Required]</c>, or of a reference type that is not nullable, for which
        /// MVC adds <c>[Required]</c> itself. Without <c>[ApiController]</c> MVC runs the action with the parameter null and
        /// the error in <c>ModelState</c>.
        /// </summary>
        private static bool IsRequiredByMvc(IParameterSymbol parameter, bool? bindingRequirement, bool isApiController)
        {
            return isApiController &&
                (bindingRequirement == true ||
                    (parameter.Type.IsReferenceType && parameter.Type.NullableAnnotation == NullableAnnotation.NotAnnotated && !parameter.HasExplicitDefaultValue));
        }

        /// <summary>
        /// The end of MCP009's or MCP010's clause about a required header that the AI never sets and the tool's request does
        /// not carry, so MVC or the Minimal API refuses every call.
        /// </summary>
        private const string HeaderNeverCarried = "which a tool never sets from an argument and its request does not carry";

        /// <summary>
        /// The end of MCP009's or MCP010's clause about a header whose name HTTP does not allow.
        /// </summary>
        private const string InvalidHeaderName = "which is no valid HTTP header name";

        /// <summary>
        /// Why a tool cannot send the parameter, as a clause of MCP009's message, or null when it can: a form file, which
        /// the tool's form cannot carry, or a type holding one that MVC reads from the form or the value providers rather
        /// than from the JSON body, where it never fills a file; or a header of a type MVC reads from no header value
        /// (<c>HeaderModelBinderProvider</c> takes a simple type or a collection of one), or whose name HTTP does not allow.
        /// </summary>
        private static string? GetParameterProblem(IParameterSymbol parameter, ParameterSourceModel source, string headerName, Compilation compilation)
        {
            // MVC binds a form file type from the form's files whatever [ApiController] infers for a complex type.
            var formFilePath = FormFilePaths.GetOrAdd(compilation, parameter.Type, x => FindFormFile(x, compilation, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)));
            if (formFilePath is not null && (formFilePath.Length == 0 || source != ParameterSourceModel.Body))
            {
                return formFilePath.Length == 0
                    ? $"its parameter '{parameter.Name}' is a form file, which a tool cannot send"
                    : $"its parameter '{parameter.Name}' holds a form file in its property '{formFilePath}', which a tool cannot send";
            }

            if (source != ParameterSourceModel.Header)
            {
                return null;
            }

            var elementType = GetCollectionElementType(parameter.Type);
            if (!SimpleTypeClassifier.IsSimpleType(parameter.Type) && (elementType is null || !SimpleTypeClassifier.IsSimpleType(elementType)))
            {
                return $"its parameter '{parameter.Name}' is read from a header as {parameter.Type.ToDisplayString()}, and a tool sends a header only for a type MVC reads from one string, or an array of such";
            }

            return RequestHeaderRules.IsValidName(headerName)
                ? null
                : $"its parameter '{parameter.Name}' is read from the request header '{headerName}', {InvalidHeaderName}";
        }

        /// <summary>
        /// Where in the type a form file is, which MVC binds from a multipart form (<c>BindingSourceMetadataProvider</c>): an
        /// empty path for the type itself, else the path of the property that holds it, such as <c>Lines.Attachment</c>;
        /// null when it holds none. A collection holds what its items hold. The framework's own types hold none.
        /// </summary>
        private static string? FindFormFile(ITypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> visited)
        {
            if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                type = ((INamedTypeSymbol)type).TypeArguments[0];
            }

            if (FormFileTypes.GetOrAdd(compilation, compilation, GetFormFileTypes).Any(x => IsAssignableTo(type, x, compilation)))
            {
                return string.Empty;
            }

            if (SimpleTypeClassifier.IsSimpleType(type) || !visited.Add(type))
            {
                return null;
            }

            var elementType = GetCollectionElementType(type);
            if (elementType is not null)
            {
                return FindFormFile(elementType, compilation, visited);
            }

            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || IsFrameworkType(type))
            {
                return null;
            }

            foreach (var property in GetVisibleProperties(type))
            {
                var path = FindFormFile(property.Type, compilation, visited);
                if (path is not null)
                {
                    return path.Length == 0 ? property.Name : property.Name + PropertyPathSeparator + path;
                }
            }

            return null;
        }

        private static bool IsFrameworkType(ITypeSymbol type)
        {
            var rootNamespace = type.ContainingNamespace;
            while (rootNamespace?.ContainingNamespace is not null && !rootNamespace.ContainingNamespace.IsGlobalNamespace)
            {
                rootNamespace = rootNamespace.ContainingNamespace;
            }

            return rootNamespace?.Name is SystemNamespaceName or MicrosoftNamespaceName;
        }

        /// <summary>
        /// The type of the items of an array or another <c>IEnumerable&lt;T&gt;</c> but a string, as MVC's
        /// <c>ModelMetadata.ElementType</c> takes it, or null for any other type.
        /// </summary>
        private static ITypeSymbol? GetCollectionElementType(ITypeSymbol type)
        {
            if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                type = ((INamedTypeSymbol)type).TypeArguments[0];
            }

            var array = type as IArrayTypeSymbol;
            if (array is not null)
            {
                return array.ElementType;
            }

            if (type.SpecialType == SpecialType.System_String)
            {
                return null;
            }

            var enumerable = type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                ? type as INamedTypeSymbol
                : type.AllInterfaces.FirstOrDefault(x => x.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);

            return enumerable?.TypeArguments[0];
        }

        /// <summary>
        /// The attributes MVC reads a parameter's binding source and the name it binds under from: the parameter's own, then
        /// those of the parameter at its position in each method the action overrides, nearest first. MVC reads them as
        /// reflection inherits them, so an override without <c>[FromQuery]</c> binds as its base action declares, even
        /// under another parameter name, while a nearer attribute replaces a base one of the same class whole: an
        /// override's bare <c>[FromQuery]</c> drops the base's <c>[FromQuery(Name = "c")]</c>, name included.
        /// </summary>
        private static List<AttributeData> GetBindingAttributes(IParameterSymbol parameter)
        {
            var attributes = new List<AttributeData>(parameter.GetAttributes());
            for (var method = (parameter.ContainingSymbol as IMethodSymbol)?.OverriddenMethod; method != null; method = method.OverriddenMethod)
            {
                var nearerClasses = attributes.Select(x => x.AttributeClass).ToList();
                attributes.AddRange(method.Parameters[parameter.Ordinal].GetAttributes()
                    .Where(x => !nearerClasses.Contains(x.AttributeClass, SymbolEqualityComparer.Default)));
            }

            return attributes;
        }

        /// <summary>
        /// The properties MVC binds a type through, each with where its binding attribute makes MVC read it from and the
        /// name it binds it under.
        /// </summary>
        private static ImmutableArray<PropertyInfoModel> ExtractProperties(ITypeSymbol type, Compilation compilation, CancellationToken ct = default)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                return ImmutableArray<PropertyInfoModel>.Empty;
            }

            var properties = GetVisibleProperties(type);
            var constructorParameters = GetRecordConstructorParameters(type, properties);
            var isCreatedByMvc = IsCreatedByMvc(type, constructorParameters);

            return properties
                .Select(property =>
                {
                    // MVC binds a property the record's constructor sets through the constructor parameter, with the
                    // parameter's binding attributes; a [property: ...] one it ignores. After those it reads the attributes
                    // of the type (ModelAttributes), so a [ModelBinder(typeof(...))] on an id type binds every property of it.
                    var isSetByConstructor = constructorParameters.TryGetValue(property, out var constructorParameter);
                    var ownAttributes = isSetByConstructor ? constructorParameter!.GetAttributes() : property.GetAttributes();
                    var attributes = ownAttributes
                        .Concat(GetTypeAttributes(property.Type))
                        .ToList();

                    return new PropertyInfoModel
                    {
                        Name = property.Name,
                        Type = property.Type.ToDisplayString(),
                        IsNullable = property.Type.NullableAnnotation == NullableAnnotation.Annotated ||
                                     property.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T,
                        ModelName = attributes.Select(GetModelName).FirstOrDefault(x => x is not null),
                        Source = HasFileOrSpecialBindingSource(property.Type, compilation) ? ParameterSourceModel.Other : GetBindingSource(attributes),
                        IsSetByConstructor = isSetByConstructor,
                        IsBindable = isCreatedByMvc && IsBindable(property, ownAttributes, isSetByConstructor, type, compilation, ct),
                        IsReadFromOneValue = !HasBinderType(attributes) && IsReadFromOneValue(property.Type)
                    };
                })
                .ToImmutableArray();
        }

        /// <summary>
        /// Whether the generator is sure MVC's complex binder binds the property (<c>ComplexObjectModelBinder.CanBindItem</c>):
        /// <list type="bullet">
        /// <item>its binding behavior is not <c>Never</c>: its own first binding behavior attribute, else, unless a
        /// record's constructor sets it, the first of the type it is a property of, not of its own type
        /// (<c>DefaultBindingMetadataProvider.FindBindingBehavior</c>);</item>
        /// <item>a record's constructor sets it, or it has a public setter, <c>init</c> included. MVC sets no new value
        /// into a property without one; it fills a collection there in place, but only one the instance already holds
        /// (<c>CanUpdateReadOnlyProperty</c>), which the generator cannot see.</item>
        /// </list>
        /// False when the generator cannot follow the constructors of its binding behavior attribute.
        /// </summary>
        private static bool IsBindable(
            IPropertySymbol property,
            ImmutableArray<AttributeData> ownAttributes,
            bool isSetByConstructor,
            ITypeSymbol containerType,
            Compilation compilation,
            CancellationToken ct)
        {
            var bindingBehavior = ownAttributes.FirstOrDefault(IsBindingBehaviorAttribute) ??
                (isSetByConstructor ? null : GetTypeAttributes(containerType).FirstOrDefault(IsBindingBehaviorAttribute));
            if (bindingBehavior is not null)
            {
                var isBindingNever = IsBindingNever(bindingBehavior, compilation, ct);
                if (isBindingNever is null || isBindingNever.Value)
                {
                    return false;
                }
            }

            return isSetByConstructor || property.SetMethod?.DeclaredAccessibility == Accessibility.Public;
        }

        /// <summary>
        /// Whether MVC's complex binder creates a value of the type (<c>ComplexObjectModelBinder.CreateModel</c>): through a
        /// record's primary constructor, else a public one without parameters of a class that is not abstract. It throws
        /// for any other class, and for a struct without such a constructor declared on it; the generator counts no struct
        /// as created.
        /// </summary>
        private static bool IsCreatedByMvc(ITypeSymbol type, Dictionary<IPropertySymbol, IParameterSymbol> constructorParameters)
        {
            if (constructorParameters.Count > 0)
            {
                return true;
            }

            var namedType = type as INamedTypeSymbol;
            return namedType is not null &&
                namedType.TypeKind == TypeKind.Class &&
                !namedType.IsAbstract &&
                namedType.InstanceConstructors.Any(x => x.DeclaredAccessibility == Accessibility.Public && x.Parameters.IsEmpty);
        }

        /// <summary>
        /// Whether MVC binds a value of the type from one string, such as one route value: a type it reads from one string,
        /// an array of such, or a collection of such it creates as a <c>List&lt;T&gt;</c>. Of another collection type the
        /// generator is not sure what MVC creates, and it binds the items of a complex type, and a dictionary, from keys
        /// such as <c>tags[0].City</c>.
        /// </summary>
        private static bool IsReadFromOneValue(ITypeSymbol type)
        {
            if (SimpleTypeClassifier.IsSimpleType(type))
            {
                return true;
            }

            var elementType = GetCollectionElementType(type);
            if (elementType is null || !SimpleTypeClassifier.IsSimpleType(elementType))
            {
                return false;
            }

            return type.TypeKind == TypeKind.Array ||
                type.OriginalDefinition.ToDisplayString() == KnownTypeNames.ListOfT ||
                type.OriginalDefinition.SpecialType is SpecialType.System_Collections_Generic_IEnumerable_T
                    or SpecialType.System_Collections_Generic_ICollection_T
                    or SpecialType.System_Collections_Generic_IList_T
                    or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
                    or SpecialType.System_Collections_Generic_IReadOnlyList_T;
        }

        /// <summary>
        /// Whether an attribute of a value or of its type names a binder type (<c>BindingInfo.BinderType</c>), whatever
        /// the binding source: MVC then binds the value with that binder, whose reads the generator cannot see.
        /// </summary>
        private static bool HasBinderType(IEnumerable<AttributeData> attributes)
        {
            return attributes.Any(x => Implements(x, BindingAttributeNames.BinderTypeProviderMetadata) && GivesBindingSource(x));
        }

        /// <summary>
        /// The names of the properties every property filter of a parameter and of its type lets MVC's complex binder bind
        /// (<c>CanBindItem</c>), or null when none limits them. The generator reads the include list of <c>[Bind]</c>
        /// itself, which MVC splits at commas and matches by name, case and all; another filter lets none count.
        /// </summary>
        private static HashSet<string>? GetIncludedPropertyNames(IEnumerable<AttributeData> attributes)
        {
            HashSet<string>? includedNames = null;
            foreach (var attribute in attributes.Where(x => Implements(x, BindingAttributeNames.PropertyFilterProvider)))
            {
                var includeList = GetBindIncludeList(attribute);
                if (includeList is null)
                {
                    return new HashSet<string>(StringComparer.Ordinal);
                }

                // A [Bind] without an include list lets MVC bind every property.
                if (includeList.Count == 0)
                {
                    continue;
                }

                if (includedNames is null)
                {
                    includedNames = new HashSet<string>(includeList, StringComparer.Ordinal);
                }
                else
                {
                    includedNames.IntersectWith(includeList);
                }
            }

            return includedNames;
        }

        /// <returns>
        /// The names the include list of a <c>[Bind]</c> gives, each item split at commas and trimmed, as its constructor
        /// splits them; null for another property filter, a <c>[Bind]</c> of the project's included, whose list the
        /// generator does not follow.
        /// </returns>
        private static List<string>? GetBindIncludeList(AttributeData attribute)
        {
            if (attribute.AttributeClass?.ToDisplayString() != BindingAttributeNames.Bind || attribute.ConstructorArguments.Length != 1)
            {
                return null;
            }

            var includeList = attribute.ConstructorArguments[0];
            if (includeList.Kind != TypedConstantKind.Array || includeList.IsNull)
            {
                return null;
            }

            return includeList.Values
                .Select(x => x.Value as string)
                .Where(x => x is not null)
                .SelectMany(x => x!.Split(','))
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();
        }

        private static bool IsBindingBehaviorAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass is not null && ResponseTypeResolver.IsOrImplements(attribute.AttributeClass, BindingAttributeNames.BindingBehavior);
        }

        /// <summary>
        /// Whether a binding behavior attribute keeps MVC from binding, or null when the generator cannot follow its
        /// constructors.
        /// </summary>
        private static bool? IsBindingNever(AttributeData bindingBehavior, Compilation compilation, CancellationToken ct)
        {
            // Both are sealed, and their constructors, in MVC's assembly, pass a behavior of their own.
            if (ResponseTypeResolver.IsOrImplements(bindingBehavior.AttributeClass!, BindingAttributeNames.BindRequired))
            {
                return false;
            }

            if (ResponseTypeResolver.IsOrImplements(bindingBehavior.AttributeClass!, BindingAttributeNames.BindNever))
            {
                return true;
            }

            return RouteAttributeReader.TryReadArgumentPassedTo(
                    bindingBehavior,
                    BindingAttributeNames.BindingBehavior,
                    BindingAttributeNames.BindingBehaviorArgument,
                    compilation,
                    ct,
                    out var behavior)
                ? behavior is BindingAttributeNames.BindingBehaviorNever
                : null;
        }

        /// <summary>
        /// The attributes reflection's <c>GetCustomAttributes(true)</c> returns for a type: its own, and those of its base
        /// classes that are inherited. A <c>Nullable&lt;T&gt;</c> has none of <c>T</c>'s.
        /// </summary>
        private static IEnumerable<AttributeData> GetTypeAttributes(ITypeSymbol type)
        {
            return type.GetAttributes().Concat(GetBaseTypes(type).SelectMany(x => x.GetAttributes()).Where(IsInheritedAttribute));
        }

        private static IEnumerable<INamedTypeSymbol> GetBaseTypes(ITypeSymbol type)
        {
            for (var baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
                yield return baseType;
        }

        /// <summary>
        /// Whether MVC gives a value of the type a binding source of its own (<c>BindingSourceMetadataProvider</c>), over any
        /// attribute: a form file for <c>IFormFile</c>, <c>IFormFileCollection</c>, <c>IFormCollection</c> and any
        /// <c>IEnumerable&lt;IFormFile&gt;</c>, a special one for a <c>CancellationToken</c>; each counts for a type assigned
        /// to it.
        /// </summary>
        private static bool HasFileOrSpecialBindingSource(ITypeSymbol type, Compilation compilation)
        {
            return HasOwnBindingSourceByType.GetOrAdd(compilation, type, x =>
                OwnBindingSourceTypes.GetOrAdd(compilation, compilation, GetOwnBindingSourceTypes)
                    .Any(boundType => IsAssignableTo(x, boundType, compilation)));
        }

        private static ImmutableArray<ITypeSymbol> GetOwnBindingSourceTypes(Compilation compilation)
        {
            var cancellationToken = compilation.GetTypeByMetadataName(KnownTypeNames.CancellationToken);
            var formFileTypes = FormFileTypes.GetOrAdd(compilation, compilation, GetFormFileTypes);

            return cancellationToken is null ? formFileTypes : formFileTypes.Add(cancellationToken);
        }

        /// <summary>
        /// The types MVC binds from the files of a multipart form: <c>IFormFile</c>, <c>IFormFileCollection</c>,
        /// <c>IFormCollection</c> and any <c>IEnumerable&lt;IFormFile&gt;</c>, each counting for a type assigned to it.
        /// </summary>
        private static ImmutableArray<ITypeSymbol> GetFormFileTypes(Compilation compilation)
        {
            var formFile = compilation.GetTypeByMetadataName(KnownTypeNames.FormFile);
            var formFileTypes = new[]
            {
                formFile,
                compilation.GetTypeByMetadataName(KnownTypeNames.FormFileCollection),
                compilation.GetTypeByMetadataName(KnownTypeNames.FormCollection),
                formFile is null ? null : compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T).Construct(formFile)
            };

            return formFileTypes.OfType<ITypeSymbol>().ToImmutableArray();
        }

        /// <summary>
        /// Reflection's <c>IsAssignableFrom</c>: an identity, reference or boxing conversion, not a user-defined one.
        /// </summary>
        private static bool IsAssignableTo(ITypeSymbol type, ITypeSymbol target, Compilation compilation)
        {
            var conversion = compilation.ClassifyConversion(type, target);

            return conversion.IsIdentity || (conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing));
        }

        /// <summary>
        /// The properties MVC binds (<c>PropertyHelper.GetVisibleProperties</c>): public ones with a public getter, those
        /// the type inherits included, a property hiding a base one of the same name. A property whose getter is not
        /// public MVC never binds, and the generated tool could not read it.
        /// </summary>
        private static List<IPropertySymbol> GetVisibleProperties(ITypeSymbol type)
        {
            var properties = new List<IPropertySymbol>();
            var propertyNames = new HashSet<string>(StringComparer.Ordinal);
            for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (!(member is IPropertySymbol property))
                        continue;

                    if (property.DeclaredAccessibility != Accessibility.Public || property.IsStatic || property.IsIndexer)
                        continue;

                    if (property.GetMethod?.DeclaredAccessibility != Accessibility.Public)
                        continue;

                    if (!propertyNames.Add(property.Name))
                        continue;

                    properties.Add(property);
                }
            }

            return properties;
        }

        /// <summary>
        /// The properties a record's primary constructor sets, each with the parameter that sets it, which MVC binds
        /// through that constructor (<c>DefaultBindingMetadataProvider.GetBoundConstructor</c>): of a record class that is
        /// not abstract and has exactly one public constructor, every parameter of which has a property of the same name
        /// and type.
        /// </summary>
        private static Dictionary<IPropertySymbol, IParameterSymbol> GetRecordConstructorParameters(ITypeSymbol type, List<IPropertySymbol> properties)
        {
            var constructorParameters = new Dictionary<IPropertySymbol, IParameterSymbol>(SymbolEqualityComparer.Default);
            if (!(type is INamedTypeSymbol { IsRecord: true, IsAbstract: false, TypeKind: TypeKind.Class } record))
            {
                return constructorParameters;
            }

            var publicConstructors = record.InstanceConstructors
                .Where(x => x.DeclaredAccessibility == Accessibility.Public)
                .ToList();
            if (publicConstructors.Count != 1 || publicConstructors[0].Parameters.Length == 0)
            {
                return constructorParameters;
            }

            foreach (var parameter in publicConstructors[0].Parameters)
            {
                var property = properties.FirstOrDefault(x =>
                    string.Equals(x.Name, parameter.Name, StringComparison.Ordinal) &&
                    SymbolEqualityComparer.Default.Equals(x.Type, parameter.Type));
                if (property is null)
                {
                    // Not a primary constructor: MVC binds the record's properties like any other type's.
                    return new Dictionary<IPropertySymbol, IParameterSymbol>(SymbolEqualityComparer.Default);
                }

                constructorParameters[property] = parameter;
            }

            return constructorParameters;
        }

        /// <summary>
        /// The name an attribute implementing <c>IModelNameProvider</c>, such as <c>[FromQuery(Name = "q")]</c>, makes MVC
        /// bind a value under, or null when it names none. <c>[Bind]</c> names it with its <c>Prefix</c>. An empty name
        /// counts, as MVC takes the first that is not null: <c>[Bind(Prefix = "")]</c> binds without a prefix.
        /// </summary>
        private static string? GetModelName(AttributeData attribute)
        {
            if (!Implements(attribute, BindingAttributeNames.ModelNameProvider))
            {
                return null;
            }

            var namePropertyName = ResponseTypeResolver.IsOrImplements(attribute.AttributeClass!, BindingAttributeNames.Bind)
                ? BindingAttributeNames.BindPrefixPropertyName
                : BindingAttributeNames.ModelNamePropertyName;

            return attribute.NamedArguments
                .Where(x => x.Key == namePropertyName)
                .Select(x => x.Value.Value as string)
                .FirstOrDefault(x => x is not null);
        }

        /// <summary>
        /// Where the first of a property's or constructor parameter's attributes that gives a binding source makes MVC read
        /// it from, as <c>DefaultBindingMetadataProvider</c> takes that one.
        /// </summary>
        private static ParameterSourceModel GetBindingSource(IEnumerable<AttributeData> attributes)
        {
            foreach (var attribute in attributes)
            {
                switch (attribute.AttributeClass?.Name)
                {
                    case BindingAttributeNames.FromRoute:
                        return ParameterSourceModel.Route;
                    case BindingAttributeNames.FromQuery:
                        return ParameterSourceModel.Query;
                    case BindingAttributeNames.FromForm:
                        return ParameterSourceModel.Form;
                }

                if (GivesBindingSource(attribute))
                {
                    return ParameterSourceModel.Other;
                }
            }

            return ParameterSourceModel.Auto;
        }

        /// <summary>
        /// Whether an attribute implementing <c>IBindingSourceMetadata</c> gives a binding source. <c>[ModelBinder]</c> and
        /// <c>[BindProperty]</c> give one only together with a binder type, so <c>[ModelBinder(Name = "c")]</c> merely
        /// renames the key. Any other attribute, one derived from those two included, is taken to give one, as its
        /// <c>BindingSource</c> getter runs only in the app.
        /// </summary>
        private static bool GivesBindingSource(AttributeData attribute)
        {
            if (!Implements(attribute, BindingAttributeNames.BindingSourceMetadata))
            {
                return false;
            }

            if (attribute.AttributeClass?.ToDisplayString() is not (BindingAttributeNames.ModelBinder or BindingAttributeNames.BindProperty))
            {
                return true;
            }

            return attribute.ConstructorArguments.Any(x => x.Value is not null) ||
                attribute.NamedArguments.Any(x => x.Key == BindingAttributeNames.BinderTypePropertyName && x.Value.Value is not null);
        }

        /// <summary>
        /// Whether MVC requires a value for the parameter: its first binding behavior attribute is <c>[BindRequired]</c>,
        /// or passes <c>BindingBehavior.Required</c> to the constructor of <c>BindingBehaviorAttribute</c>, or it is
        /// <c>[Required]</c>. MVC reads the binding behavior of a parameter from the parameter's own attributes alone
        /// (<c>DefaultBindingMetadataProvider.FindBindingBehavior</c>). Null when the generator cannot tell: the binding
        /// behavior attribute's constructors are ones it cannot follow, as those of a referenced assembly.
        /// </summary>
        private static bool? GetBindingRequirement(IEnumerable<AttributeData> attributes, Compilation compilation, CancellationToken ct)
        {
            var attributeList = attributes.Where(x => x.AttributeClass != null).ToList();
            if (attributeList.Any(x => ResponseTypeResolver.IsOrImplements(x.AttributeClass!, BindingAttributeNames.Required)))
            {
                return true;
            }

            var bindingBehavior = attributeList.FirstOrDefault(x => ResponseTypeResolver.IsOrImplements(x.AttributeClass!, BindingAttributeNames.BindingBehavior));

            return bindingBehavior is null ? false : GetBehaviorRequirement(bindingBehavior, compilation, ct);
        }

        /// <summary>
        /// Whether a binding behavior attribute requires a value, or null when the generator cannot follow its constructors.
        /// </summary>
        private static bool? GetBehaviorRequirement(AttributeData bindingBehavior, Compilation compilation, CancellationToken ct)
        {
            // Both are sealed, and their constructors, in MVC's assembly, pass a behavior of their own.
            if (ResponseTypeResolver.IsOrImplements(bindingBehavior.AttributeClass!, BindingAttributeNames.BindRequired))
            {
                return true;
            }

            if (ResponseTypeResolver.IsOrImplements(bindingBehavior.AttributeClass!, BindingAttributeNames.BindNever))
            {
                return false;
            }

            return RouteAttributeReader.TryReadArgumentPassedTo(
                    bindingBehavior,
                    BindingAttributeNames.BindingBehavior,
                    BindingAttributeNames.BindingBehaviorArgument,
                    compilation,
                    ct,
                    out var behavior)
                ? behavior is BindingAttributeNames.BindingBehaviorRequired
                : null;
        }

        /// <summary>
        /// Whether MVC refuses the value when it is sent as text, as the tool writes it: an enum value that no member has,
        /// which C# writes as a number, and MVC's enum binder does not take (<c>EnumTypeModelBinder.IsDefinedInEnum</c>).
        /// Of a <c>[Flags]</c> enum, a combination of members C# writes as their names, which it does take.
        /// </summary>
        private static bool IsRefusedAsText(ITypeSymbol type, object? value)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            if (!(type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType) || value is null)
            {
                return false;
            }

            var memberValues = enumType.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(x => x.HasConstantValue)
                .Select(x => ToBits(x.ConstantValue!))
                .ToList();
            var bits = ToBits(value);
            if (memberValues.Contains(bits))
            {
                return false;
            }

            var isFlags = enumType.GetAttributes().Any(x => x.AttributeClass?.ToDisplayString() == KnownTypeNames.Flags);
            if (!isFlags || bits == 0)
            {
                return true;
            }

            // Enum.ToString takes the largest members first, and writes the number when they leave bits over.
            foreach (var memberValue in memberValues.Where(x => x != 0).OrderByDescending(x => x))
            {
                if ((bits & memberValue) == memberValue)
                {
                    bits -= memberValue;
                }
            }

            return bits != 0;
        }

        private static ulong ToBits(object value)
        {
            return value is ulong or uint or ushort or byte
                ? Convert.ToUInt64(value, CultureInfo.InvariantCulture)
                : unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture));
        }

        private static bool IsCollection(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            return type.SpecialType != SpecialType.System_String &&
                (type is IArrayTypeSymbol || type.AllInterfaces.Any(x => x.SpecialType == SpecialType.System_Collections_IEnumerable));
        }

        /// <summary>
        /// Whether the first attribute that gives a binding source is <c>[ModelBinder]</c> or <c>[BindProperty]</c> with a
        /// binder type, which gives MVC's custom one: <c>[ApiController]</c> then infers no source for the parameter, and the
        /// binder reads the route, query and form values, whatever the HTTP method.
        /// </summary>
        private static bool HasModelBinder(IEnumerable<AttributeData> attributes)
        {
            return attributes.FirstOrDefault(GivesBindingSource)?.AttributeClass is { } attributeClass &&
                (ResponseTypeResolver.IsOrImplements(attributeClass, BindingAttributeNames.ModelBinder) ||
                    ResponseTypeResolver.IsOrImplements(attributeClass, BindingAttributeNames.BindProperty));
        }

        private static ParameterSourceModel? GetDeclaredParameterSource(IEnumerable<AttributeData> attributes)
        {
            foreach (var attr in attributes)
            {
                var attrName = attr.AttributeClass?.Name;
                switch (attrName)
                {
                    case BindingAttributeNames.FromRoute:
                        return ParameterSourceModel.Route;
                    case BindingAttributeNames.FromQuery:
                        return ParameterSourceModel.Query;
                    case BindingAttributeNames.FromBody:
                        return ParameterSourceModel.Body;
                    case BindingAttributeNames.FromHeader:
                        return ParameterSourceModel.Header;
                    case BindingAttributeNames.FromForm:
                        return ParameterSourceModel.Form;
                    case BindingAttributeNames.FromServices:
                        return ParameterSourceModel.Services;
                }
            }

            return null;
        }

        /// <summary>
        /// The body for a complex type <c>[ApiController]</c> reads from it, on the methods a tool sends a body with. MVC
        /// infers no source for a type one of whose properties names a binding source of its own, and none at all without
        /// <c>[ApiController]</c>; such a parameter, like a simple one, is bound from the route, query and form values,
        /// which the emitter tells apart.
        /// </summary>
        private static ParameterSourceModel InferParameterSource(
            ITypeSymbol type,
            string httpMethod,
            bool isApiController,
            ImmutableArray<PropertyInfoModel> properties)
        {
            var isBodyMethod = httpMethod is HttpMethodNames.Post or HttpMethodNames.Put or HttpMethodNames.Patch;
            var hasBindingSourceProperties = properties.Any(x => x.NamesBindingSource);

            return isApiController && isBodyMethod && IsComplexType(type) && !hasBindingSourceProperties
                ? ParameterSourceModel.Body
                : ParameterSourceModel.Auto;
        }

        private static bool IsComplexType(ITypeSymbol type)
        {
            if (type.SpecialType != SpecialType.None)
                return false;

            // A strongly-typed id or an int? is a struct too, but MVC binds it from the route or query, never the body.
            if (SimpleTypeClassifier.IsSimpleType(type))
                return false;

            return type.TypeKind == TypeKind.Class || type.TypeKind == TypeKind.Struct;
        }

        private static ReturnTypeInfoModel AnalyzeReturnType(IMethodSymbol method)
        {
            var returnType = method.ReturnType;
            var isAsync = false;
            ITypeSymbol? innerType = returnType;

            // Unwrap Task<T> or ValueTask<T>
            if (returnType is INamedTypeSymbol namedType)
            {
                var typeName = namedType.OriginalDefinition.ToDisplayString();
                if (typeName is KnownTypeNames.TaskOfTResult or KnownTypeNames.ValueTaskOfTResult)
                {
                    isAsync = true;
                    innerType = namedType.TypeArguments[0];
                }
                else if (typeName is KnownTypeNames.Task or KnownTypeNames.ValueTask)
                {
                    isAsync = true;
                    innerType = null;
                }

                // Unwrap ActionResult<T>
                if (innerType is INamedTypeSymbol innerNamed)
                {
                    var innerTypeName = innerNamed.OriginalDefinition.ToDisplayString();
                    if (innerTypeName == KnownTypeNames.ActionResultOfTValue)
                    {
                        innerType = innerNamed.TypeArguments[0];
                    }
                }
            }

            return new ReturnTypeInfoModel
            {
                FullTypeName = returnType.ToDisplayString(),
                IsAsync = isAsync,
                UnwrappedType = innerType?.ToDisplayString() ?? "void"
            };
        }

        /// <summary>
        /// Whether an action template starting with "/" or "~/" is absolute: ASP.NET routing ignores the controller prefix.
        /// </summary>
        private static bool IsAbsoluteTemplate(string? template)
        {
            return template is not null &&
                (template.StartsWith(RouteTokens.PathSeparatorText, StringComparison.Ordinal) ||
                 template.StartsWith(RouteTokens.AppRelativePrefix, StringComparison.Ordinal));
        }

        /// <summary>
        /// The route MVC serves an action at, combined as <c>AttributeRouteModel.CombineTemplates</c> combines the
        /// controller's prefix and the action's template: an absolute template, or a prefix of "", "/" or "~/", stands
        /// alone, and one leading "/" or "~/" and one trailing "/" are cleaned from the result. Trimming each part instead
        /// made <c>[Route("/")]</c> with <c>probe-root</c> <c>//probe-root</c>, and <c>[Route("~/api")]</c>
        /// <c>/~/api/...</c>, which the app answers with 404, and put a route under <c>/mcp</c> out of
        /// <see cref="McpEndpointRoute"/>'s sight.
        /// </summary>
        private static string BuildFullRoute(string? prefix, string? template, string controllerName, string actionName)
        {
            string? combined;
            if (template is null)
                combined = prefix;
            else if (IsEmptyLeftSegment(prefix) || IsAbsoluteTemplate(template))
                combined = template;
            else if (prefix!.EndsWith(RouteTokens.PathSeparatorText, StringComparison.Ordinal))
                combined = prefix + template;
            else
                combined = prefix + RouteTokens.PathSeparator + template;

            return ReplaceRouteTokens($"{RouteTokens.PathSeparator}{CleanTemplate(combined ?? string.Empty)}", controllerName, actionName);
        }

        private static bool IsEmptyLeftSegment(string? prefix)
        {
            return prefix is null ||
                prefix.Length == 0 ||
                prefix.Equals(RouteTokens.PathSeparatorText, StringComparison.Ordinal) ||
                prefix.Equals(RouteTokens.AppRelativePrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// The template without one leading "/" or "~/" and one trailing "/", as <c>AttributeRouteModel</c> cleans it.
        /// </summary>
        private static string CleanTemplate(string template)
        {
            var start = template.StartsWith(RouteTokens.PathSeparatorText, StringComparison.Ordinal)
                ? RouteTokens.PathSeparatorText.Length
                : template.StartsWith(RouteTokens.AppRelativePrefix, StringComparison.Ordinal) ? RouteTokens.AppRelativePrefix.Length : 0;
            var end = template.Length > start && template.EndsWith(RouteTokens.PathSeparatorText, StringComparison.Ordinal)
                ? template.Length - RouteTokens.PathSeparatorText.Length
                : template.Length;

            return template.Substring(start, end - start);
        }

        /// <summary>
        /// ASP.NET Core replaces <c>[controller]</c> and <c>[action]</c> in every attribute route, an absolute one
        /// included, case-insensitively: by the class name without "Controller" and the action's route name.
        /// </summary>
        private static string ReplaceRouteTokens(string route, string controllerName, string actionName)
        {
            var controllerToken = TrimSuffix(controllerName, ConventionNames.ControllerSuffix).ToLowerInvariant();
            var actionToken = actionName.ToLowerInvariant();

            // An evaluator inserts the token as text: as a replacement pattern, an [ActionName] holding "$&" would be
            // read as a substitution.
            var routeWithController = Regex.Replace(route, @"\[controller\]", _ => controllerToken, RegexOptions.IgnoreCase);

            return Regex.Replace(routeWithController, @"\[action\]", _ => actionToken, RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// The name MVC gives an action: an <c>[ActionName]</c>'s, declared on the action or inherited from the base
        /// action it overrides, else the method name without the "Async" suffix MVC drops by default
        /// (<c>SuppressAsyncSuffixInActionNames</c>), which it never applies to an explicit name.
        /// </summary>
        private static string GetRouteActionName(IMethodSymbol method)
        {
            var actionNameAttribute = FindNearestAttribute(method, x => x.OverriddenMethod, x => x.AttributeClass?.Name == ActionNameAttributeName);
            var explicitActionName = actionNameAttribute?.ConstructorArguments.FirstOrDefault().Value as string;

            return string.IsNullOrEmpty(explicitActionName)
                ? TrimSuffix(method.Name, AsyncSuffix)
                : explicitActionName!;
        }

        private static string TrimSuffix(string name, string suffix)
        {
            return name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length
                ? name.Substring(0, name.Length - suffix.Length)
                : name;
        }

        /// <summary>
        /// The action's XML <c>&lt;summary&gt;</c>, else that of the method it overrides, and so on up: an override
        /// without one of its own, or with only <c>&lt;inheritdoc/&gt;</c>, means the description of the action it replaces.
        /// </summary>
        private static string? GetXmlDocSummary(IMethodSymbol method)
        {
            for (var current = method; current != null; current = current.OverriddenMethod)
            {
                var summary = GetDeclaredXmlDocSummary(current);
                if (!string.IsNullOrEmpty(summary))
                    return summary;
            }

            return null;
        }

        private static string? GetDeclaredXmlDocSummary(ISymbol symbol)
        {
            var xml = symbol.GetDocumentationCommentXml();
            if (string.IsNullOrEmpty(xml))
                return null;

            var start = xml!.IndexOf(XmlDocSummaryStartTag);
            var end = xml.IndexOf(XmlDocSummaryEndTag);
            if (start >= 0 && end > start)
            {
                var contentStart = start + XmlDocSummaryStartTag.Length;
                var summary = xml.Substring(contentStart, end - contentStart).Trim();
                // Clean up whitespace
                summary = string.Join(" ", summary.Split(new[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                return summary;
            }
            return null;
        }

        // ASP.NET Core URL-segment versioning uses an "apiVersion"-constrained placeholder
        // (e.g. "api/v{version:apiVersion}/[controller]") whose value is supplied at runtime by
        // the versioning middleware, not by an action parameter. Bake the concrete version from
        // [ApiVersion] into the route so the generated tool targets a fixed version and compiles.
        private static string ResolveApiVersionInRoute(string route, INamedTypeSymbol controller, IMethodSymbol method)
        {
            if (route.IndexOf(":apiVersion", StringComparison.OrdinalIgnoreCase) < 0)
                return route;

            var version = GetApiVersion(method) ?? GetApiVersion(controller) ?? "1.0";

            return System.Text.RegularExpressions.Regex.Replace(
                route, @"\{[^{}]*:apiVersion[^{}]*\}", version,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static string? GetApiVersion(ISymbol symbol)
        {
            var attribute = symbol.GetAttributes()
                .LastOrDefault(a => a.AttributeClass?.Name == ApiVersionAttributeName);

            if (attribute == null || attribute.ConstructorArguments.Length == 0)
                return null;

            var args = attribute.ConstructorArguments;

            if (args.Length >= 2 && args[0].Value is int major && args[1].Value is int minor)
                return $"{major}.{minor}";

            var value = args[0].Value;
            switch (value)
            {
                case string s:
                    return s;
                case double d:
                    return d.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                default:
                    return value?.ToString();
            }
        }

        /// <summary>
        /// The XML <c>&lt;param&gt;</c> docs of the action's parameters, by name. A parameter the action leaves undocumented
        /// takes the docs of the method it overrides, and so on up, matched by position, as an override may rename it.
        /// </summary>
        private static Dictionary<string, string> GetXmlDocParams(IMethodSymbol method)
        {
            var result = new Dictionary<string, string>();

            for (var current = method; current != null; current = current.OverriddenMethod)
            {
                var declaredDocs = GetDeclaredXmlDocParams(current);
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    var name = method.Parameters[i].Name;
                    if (!result.ContainsKey(name) && declaredDocs.TryGetValue(current.Parameters[i].Name, out var text))
                        result[name] = text;
                }
            }

            return result;
        }

        private static Dictionary<string, string> GetDeclaredXmlDocParams(IMethodSymbol method)
        {
            var result = new Dictionary<string, string>();

            var xml = method.GetDocumentationCommentXml();
            if (string.IsNullOrEmpty(xml))
                return result;

            var matches = System.Text.RegularExpressions.Regex.Matches(
                xml!, XmlDocParamPattern,
                System.Text.RegularExpressions.RegexOptions.Singleline);

            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                var name = match.Groups[1].Value;
                var text = match.Groups[2].Value;
                text = string.Join(" ", text.Split(new[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(text))
                    result[name] = text;
            }

            return result;
        }

        /// <summary>
        /// The scope an <c>[McpExpose]</c> on an action or a controller names, <c>McpScope.None</c> included, or null
        /// when it names none. Telling the two apart is what lets an action opt out of its controller's scope.
        /// </summary>
        private static McpScopeModel? GetDeclaredScope(AttributeData? mcpExposeAttribute)
        {
            if (mcpExposeAttribute is null)
            {
                return null;
            }

            foreach (var namedArgument in mcpExposeAttribute.NamedArguments)
            {
                // An enum argument arrives as its underlying value; McpScopeModel mirrors McpScope's values.
                if (namedArgument.Key == ScopePropertyName && namedArgument.Value.Value is int scopeValue)
                {
                    return (McpScopeModel)scopeValue;
                }
            }

            return null;
        }

        /// <summary>
        /// Each hint as the action's <c>[McpExpose]</c> sets it, else as its controller's does, else derived as the more
        /// cautious reading of scope and HTTP method: read-only when the scope is read only and the method is not PUT, PATCH
        /// or DELETE, since a scope is a permission and a loose one must not make a state-changing method look safe (POST
        /// follows the scope, as it serves queries too); destructive when not read-only and a PUT, PATCH or DELETE or a
        /// scope with delete, because the spec reserves a false destructive hint for purely additive updates, which of the
        /// write methods only POST makes; idempotent when read-only or a PUT or DELETE; and never open-world, since a
        /// generated tool calls the host's own API.
        /// </summary>
        private static ToolAnnotationsModel GetToolAnnotations(
            string httpMethod,
            McpScopeModel requiredScope,
            AttributeData? actionMcpExposeAttribute,
            AttributeData? controllerMcpExposeAttribute)
        {
            bool? GetDeclaredHint(string propertyName)
            {
                return GetDeclaredBool(actionMcpExposeAttribute, propertyName) ?? GetDeclaredBool(controllerMcpExposeAttribute, propertyName);
            }

            var isNonAdditiveMethod = httpMethod is HttpMethodNames.Put or HttpMethodNames.Patch or HttpMethodNames.Delete;
            var hasReadOnlyScope = (requiredScope & (McpScopeModel.Write | McpScopeModel.Delete)) == McpScopeModel.None;
            var hasDeleteScope = (requiredScope & McpScopeModel.Delete) != McpScopeModel.None;
            var isIdempotentMethod = httpMethod is HttpMethodNames.Put or HttpMethodNames.Delete;
            var isReadOnly = GetDeclaredHint(ReadOnlyHintPropertyName) ?? (hasReadOnlyScope && !isNonAdditiveMethod);

            return new ToolAnnotationsModel
            {
                IsReadOnly = isReadOnly,
                IsDestructive = GetDeclaredHint(DestructiveHintPropertyName) ?? (!isReadOnly && (isNonAdditiveMethod || hasDeleteScope)),
                IsIdempotent = GetDeclaredHint(IdempotentHintPropertyName) ?? (isReadOnly || isIdempotentMethod),
                IsOpenWorld = GetDeclaredHint(OpenWorldHintPropertyName) ?? false
            };
        }

        /// <summary>
        /// The names an <c>[McpToolset]</c> gives, in its order, each once whatever its letter case, as the runtime compares
        /// them; none for an attribute without a name, which takes an action out of its controller's toolsets.
        /// </summary>
        private static ImmutableArray<string> GetToolsets(AttributeData? mcpToolsetAttribute)
        {
            if (mcpToolsetAttribute is null || mcpToolsetAttribute.ConstructorArguments.IsEmpty)
            {
                return ImmutableArray<string>.Empty;
            }

            // A null array, as in [McpToolset(null)], has no values to read.
            var names = mcpToolsetAttribute.ConstructorArguments[0];
            if (names.Kind != TypedConstantKind.Array || names.IsNull)
            {
                return ImmutableArray<string>.Empty;
            }

            return names.Values
                .Select(x => x.Value as string)
                .OfType<string>()
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        /// <summary>
        /// The value an attribute's named argument sets, or null when the attribute does not set it - which a source
        /// generator can tell apart from an explicit false, unlike reflection.
        /// </summary>
        private static bool? GetDeclaredBool(AttributeData? attribute, string propertyName)
        {
            if (attribute is null)
            {
                return null;
            }

            foreach (var namedArgument in attribute.NamedArguments)
            {
                if (namedArgument.Key == propertyName && namedArgument.Value.Value is bool value)
                {
                    return value;
                }
            }

            return null;
        }

        /// <summary>
        /// The matching attribute a symbol declares, else the one its nearest base controller or overridden action
        /// declares. <c>[McpExpose]</c> and MVC's <c>[ActionName]</c> are inherited, while Roslyn's <c>GetAttributes()</c>
        /// returns only what a symbol declares itself; as with reflection, the nearest attribute replaces the base's as
        /// a whole.
        /// </summary>
        internal static AttributeData? FindNearestAttribute<TSymbol>(TSymbol symbol, Func<TSymbol, TSymbol?> getBase, Func<AttributeData, bool> isMatch)
            where TSymbol : class, ISymbol
        {
            for (var current = symbol; current is not null; current = getBase(current))
            {
                var attribute = current.GetAttributes().FirstOrDefault(isMatch);
                if (attribute is not null)
                {
                    return attribute;
                }
            }

            return null;
        }

        private static bool IsMcpExposeAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass?.ToDisplayString() == McpExposeAttributeFullName;
        }

        private static bool IsMcpIgnoreAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass?.ToDisplayString() == McpIgnoreAttributeFullName;
        }

        private static bool IsMcpToolsetAttribute(AttributeData attribute)
        {
            return attribute.AttributeClass?.ToDisplayString() == McpToolsetAttributeFullName;
        }

        /// <summary>
        /// Whether MVC applies the <c>[ApiController]</c> conventions to the controller: it does when an attribute
        /// implementing <c>IApiBehaviorMetadata</c>, <c>[ApiController]</c> itself or one derived from it, is on the
        /// controller, on a base class, as <c>[ApiController]</c> is inherited, or on the controller's assembly.
        /// </summary>
        private static bool IsApiController(INamedTypeSymbol controller)
        {
            return FindNearestAttribute(controller, x => x.BaseType, IsApiBehaviorAttribute) is not null ||
                controller.ContainingAssembly.GetAttributes().Any(IsApiBehaviorAttribute);
        }

        private static bool IsApiBehaviorAttribute(AttributeData attribute)
        {
            return Implements(attribute, BindingAttributeNames.ApiBehaviorMetadata);
        }

        private static bool Implements(AttributeData attribute, string interfaceFullName)
        {
            return attribute.AttributeClass?.AllInterfaces.Any(x => x.ToDisplayString() == interfaceFullName) == true;
        }

        private static McpScopeModel GetRequiredScope(string httpMethod)
        {
            switch (httpMethod.ToUpperInvariant())
            {
                // Safe methods - read-only, no server state modification
                case HttpMethodNames.Get:
                    return McpScopeModel.Read;
                case HttpMethodNames.Head:
                    return McpScopeModel.Read;
                case HttpMethodNames.Options:
                    return McpScopeModel.Read;

                // State-modifying methods - create or update resources
                case HttpMethodNames.Post:
                    return McpScopeModel.Write;
                case HttpMethodNames.Put:
                    return McpScopeModel.Write;
                case HttpMethodNames.Patch:
                    return McpScopeModel.Write;

                // Destructive method - separate from Write for fine-grained permission control
                case HttpMethodNames.Delete:
                    return McpScopeModel.Delete;

                // Unknown methods default to Read (principle of least privilege)
                default:
                    return McpScopeModel.Read;
            }
        }
    }
}
