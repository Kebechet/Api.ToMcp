using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore.Authentication;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// The authorization of the MCP endpoint with OAuth sign-in discovery on. The caller is signed in through the MCP SDK's
/// scheme, which reads the bearer token through the scheme its <c>ForwardAuthenticate</c> names and answers a caller who
/// is not signed in with the challenge that points to the protected resource metadata.
/// </summary>
/// <remarks>
/// Authorization metadata on an endpoint ends ASP.NET Core's fallback policy for it, and a policy object among that
/// metadata ends the default policy that an <c>[Authorize]</c> would bring. So the endpoint carries one policy of its own,
/// and <see cref="McpAppPoliciesRequirement"/> applies the app's default and fallback policies to each request itself.
/// ASP.NET Core merges that policy with the ones the app adds to the endpoint or its route group, and the identity of any
/// scheme then meets all of them: a bearer token a policy tied to an API-key scheme, and an API key the sign-in. So the
/// requirement checks what the app added apart from it as well.
/// </remarks>
internal static class McpEndpointAuthorization
{
    /// <summary>
    /// The <c>[Authorize]</c> that has ASP.NET Core refuse to serve the endpoint in an app without <c>UseAuthorization</c>,
    /// which a policy object does not. One instance, to tell it from an <c>[Authorize]</c> the app adds.
    /// </summary>
    public static readonly IAuthorizeData Authorize = new AuthorizeAttribute();

    /// <summary>
    /// Requires a signed-in caller who meets the app's default and fallback policies and the ones it added to the endpoint.
    /// For a <c>Finally</c> convention, which puts the endpoint's policy after those: ASP.NET Core then has the MCP SDK's
    /// scheme answer a refused caller last, so its status stands unless another scheme has written a response.
    /// </summary>
    public static void RequireSignIn(EndpointBuilder endpoint, IHttpContextAccessor httpContextAccessor)
    {
        endpoint.Metadata.Add(Authorize);
        endpoint.Metadata.Add(new AuthorizationPolicyBuilder(McpAuthenticationDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new McpAppPoliciesRequirement(httpContextAccessor))
            .Build());
    }

    public static bool IsSignInRequired(Endpoint? endpoint)
    {
        return endpoint is not null && endpoint.Metadata.Any(x => ReferenceEquals(x, Authorize));
    }

    /// <summary>
    /// For an endpoint that also allows anonymous callers: <c>AuthorizationMiddleware</c> still signs the caller in through
    /// the policy's scheme before it lets an anonymous one through, so the tools see the token's user.
    /// </summary>
    public static AuthorizationPolicy CreateAnonymousPolicy()
    {
        return new AuthorizationPolicyBuilder(McpAuthenticationDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .Build();
    }
}

/// <summary>
/// Requires what the app's own authorization requires: its default policy, its fallback policy when it has one, and the
/// policies it added to the endpoint, which count as one, as ASP.NET Core combines them on any endpoint; all as the app's
/// <see cref="IAuthorizationPolicyProvider"/> gives them for the request. Each of the three is checked against the caller as
/// the schemes it names sign them in, so a policy tied to a scheme accepts nothing else, or as the MCP SDK's scheme signs
/// them in when it names none. A requirement that handles itself, through ASP.NET Core's
/// <c>PassThroughAuthorizationHandler</c>.
/// </summary>
internal sealed class McpAppPoliciesRequirement : IAuthorizationRequirement, IAuthorizationHandler
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public McpAppPoliciesRequirement(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        // The resource is the endpoint instead of the request when the app sets ASP.NET Core's
        // SuppressUseHttpContextAsAuthorizationResource switch.
        var httpContext = context.Resource as HttpContext ?? _httpContextAccessor.HttpContext;
        var endpoint = httpContext?.GetEndpoint();
        if (httpContext is null || endpoint is null)
        {
            return;
        }

        var services = httpContext.RequestServices;
        var policyProvider = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorizationService = services.GetRequiredService<IAuthorizationService>();

        var policies = new List<AuthorizationPolicy> { await policyProvider.GetDefaultPolicyAsync() };
        var fallbackPolicy = await policyProvider.GetFallbackPolicyAsync();
        if (fallbackPolicy is not null)
        {
            policies.Add(fallbackPolicy);
        }

        var mcpUser = context.User;
        var addedPolicy = await CombineAddedAuthorizationAsync(endpoint, policyProvider);
        if (addedPolicy is not null && addedPolicy.AuthenticationSchemes.Count > 0)
        {
            // ASP.NET Core has signed the caller in through these schemes too, and checks the policy against all of their
            // identities together.
            policies.Add(addedPolicy);
            mcpUser = await SignInAsync([McpAuthenticationDefaults.AuthenticationScheme], httpContext);
            if (!mcpUser.Identities.Any(x => x.IsAuthenticated))
            {
                context.Fail();
                return;
            }
        }

        foreach (var policy in policies)
        {
            var isMet = await IsMetAsync(policy, mcpUser, context.Resource, httpContext, authorizationService);
            if (isMet)
            {
                continue;
            }

            // An app's handler may meet every requirement for some callers, such as administrators, and has met those of
            // the policy if it does so for the caller the policy is about. For another caller it must not meet this one.
            if (policy.AuthenticationSchemes.Count > 0 || !ReferenceEquals(mcpUser, context.User))
            {
                context.Fail();
            }

            return;
        }

        context.Succeed(this);
    }

    /// <summary>
    /// The policy <c>AuthorizationMiddleware</c> would make of the endpoint's authorization metadata without the endpoint's
    /// own policy; <see langword="null"/> when there is no other.
    /// </summary>
    private async Task<AuthorizationPolicy?> CombineAddedAuthorizationAsync(Endpoint endpoint, IAuthorizationPolicyProvider policyProvider)
    {
        var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Where(x => !ReferenceEquals(x, McpEndpointAuthorization.Authorize)).ToList();
        var policies = endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>().Where(x => !x.Requirements.Contains(this)).ToList();
        var requirements = endpoint.Metadata.GetOrderedMetadata<IAuthorizationRequirementData>().SelectMany(x => x.GetRequirements()).ToArray();
        if (authorizeData.Count == 0 && policies.Count == 0 && requirements.Length == 0)
        {
            return null;
        }

        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData, policies);
        if (requirements.Length == 0)
        {
            return policy;
        }

        var requirementsPolicy = new AuthorizationPolicyBuilder().AddRequirements(requirements).Build();
        return policy is null ? requirementsPolicy : AuthorizationPolicy.Combine(policy, requirementsPolicy);
    }

    /// <summary>
    /// Checks the policy against the caller as its schemes sign them in, or <paramref name="mcpUser"/> when it names none.
    /// That caller is also the request's user meanwhile, for the handlers that read it from there.
    /// </summary>
    private static async Task<bool> IsMetAsync(
        AuthorizationPolicy policy,
        ClaimsPrincipal mcpUser,
        object? resource,
        HttpContext httpContext,
        IAuthorizationService authorizationService)
    {
        var user = policy.AuthenticationSchemes.Count > 0 ? await SignInAsync(policy.AuthenticationSchemes, httpContext) : mcpUser;

        // The feature rather than HttpContext.User: to set that also discards the result of the request's own sign-in.
        var requestUser = httpContext.Features.Get<IHttpAuthenticationFeature>();
        httpContext.Features.Set<IHttpAuthenticationFeature>(new HttpAuthenticationFeature { User = user });
        try
        {
            var result = await authorizationService.AuthorizeAsync(user, resource, policy);

            return result.Succeeded;
        }
        finally
        {
            httpContext.Features.Set(requestUser);
        }
    }

    /// <summary>
    /// The caller as the schemes sign them in, their identities together, those of the last scheme first, as
    /// <c>PolicyEvaluator</c> puts them.
    /// </summary>
    private static async Task<ClaimsPrincipal> SignInAsync(IEnumerable<string> schemes, HttpContext httpContext)
    {
        ClaimsPrincipal? user = null;
        foreach (var scheme in schemes)
        {
            var result = await httpContext.AuthenticateAsync(scheme);
            if (!result.Succeeded)
            {
                continue;
            }

            user = user is null ? result.Principal : new ClaimsPrincipal(result.Principal.Identities.Concat(user.Identities));
        }

        return user ?? new ClaimsPrincipal();
    }
}
