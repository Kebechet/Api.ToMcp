using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// Runs the authorization filters of an action, as MVC does before it runs anything else of the action's.
/// </summary>
internal static class MvcAuthorizationFilters
{
    /// <summary>
    /// Whether every authorization filter of the action lets the request in.
    /// </summary>
    public static async Task<bool> LetInAsync(HttpContext context, ActionDescriptor action)
    {
        var actionContext = new ActionContext(context, context.GetRouteData(), action);
        var filters = CreateFilters(actionContext);
        var filterContext = new AuthorizationFilterContext(actionContext, filters);
        foreach (var filter in filters)
        {
            // MVC calls the asynchronous method alone of a filter that has both.
            var asyncFilter = filter as IAsyncAuthorizationFilter;
            if (asyncFilter is not null)
            {
                await asyncFilter.OnAuthorizationAsync(filterContext);
            }
            else
            {
                (filter as IAuthorizationFilter)?.OnAuthorization(filterContext);
            }

            if (filterContext.Result is not null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The filters MVC creates for a request to the action, in the order it runs them, through the providers it asks.
    /// </summary>
    private static List<IFilterMetadata> CreateFilters(ActionContext actionContext)
    {
        var items = actionContext.ActionDescriptor.FilterDescriptors
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Scope)
            .Select(x => new FilterItem(x))
            .ToList();
        var providerContext = new FilterProviderContext(actionContext, items);
        var providers = actionContext.HttpContext.RequestServices.GetServices<IFilterProvider>().OrderBy(x => x.Order).ToList();
        foreach (var provider in providers)
        {
            provider.OnProvidersExecuting(providerContext);
        }

        foreach (var provider in Enumerable.Reverse(providers))
        {
            provider.OnProvidersExecuted(providerContext);
        }

        return providerContext.Results.Select(x => x.Filter).OfType<IFilterMetadata>().ToList();
    }
}
