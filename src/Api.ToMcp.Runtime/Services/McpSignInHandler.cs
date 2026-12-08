using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore.Authentication;

namespace Api.ToMcp.Runtime.Services;

/// <summary>
/// The MCP SDK's handler, which also asks a caller to sign in whom only another scheme signed in. ASP.NET Core forbids such a
/// caller instead, as when a policy the app added to the MCP endpoint is tied to an API key and the request carries only
/// that, and a client that gets a <c>403</c> never signs in.
/// </summary>
internal sealed class McpSignInHandler : McpAuthenticationHandler
{
    public McpSignInHandler(IOptionsMonitor<McpAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        var signIn = await Context.AuthenticateAsync(Scheme.Name);
        if (signIn.Succeeded)
        {
            await base.HandleForbiddenAsync(properties);
            return;
        }

        await HandleChallengeAsync(properties);
    }
}
