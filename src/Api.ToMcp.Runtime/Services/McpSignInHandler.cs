using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore.Authentication;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// The MCP SDK's handler, which at the MCP endpoint also asks a caller to sign in whom only another scheme signed in. ASP.NET
/// Core forbids such a caller instead, as when a policy the app added to the endpoint is tied to an API key and the request
/// carries only that, and a client that gets a <c>403</c> never signs in. It leaves a response alone that another scheme of
/// such a policy has already written.
/// </summary>
internal sealed class McpSignInHandler : McpAuthenticationHandler
{
    public McpSignInHandler(IOptionsMonitor<McpAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        return Response.HasStarted ? Task.CompletedTask : base.HandleChallengeAsync(properties);
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Response.HasStarted)
        {
            return;
        }

        var signIn = await Context.AuthenticateAsync(Scheme.Name);
        if (!signIn.Succeeded && McpEndpointAuthorization.IsSignInRequired(Context.GetEndpoint()))
        {
            await HandleChallengeAsync(properties);
            return;
        }

        await base.HandleForbiddenAsync(properties);
    }
}
