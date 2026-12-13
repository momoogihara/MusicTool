using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace MusicTool.Server.Security;

/// <summary>
/// Development only (Auth:Mode = Dev, refused outside Development — §9, §12):
/// everybody is the user in MusicTool:Auth:DevUser with the role in DevRole (Sales / Admin / "" = no role).
/// Lets the admin pages be built and tested before IT makes the Entra ID app registration.
/// </summary>
public sealed class DevAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e, MusicToolOptions.AuthOptions dev)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
{
    public const string SchemeName = "Dev";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var claims = new List<Claim> { new("name", dev.DevUser), new("preferred_username", dev.DevUser) };
        if (dev.DevRole is "Admin" or "Sales") claims.Add(new Claim("roles", "MusicTool." + dev.DevRole));
        var id = new ClaimsIdentity(claims, SchemeName, "name", "roles");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(id), SchemeName)));
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.Redirect(AdminAuth.DeniedPath);
        return Task.CompletedTask;
    }
}
