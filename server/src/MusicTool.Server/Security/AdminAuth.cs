using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Identity.Web;

namespace MusicTool.Server.Security;

/// <summary>
/// Login for the CASIO admin pages (SPEC_server.md S8, §6-1). Games and /api never use this (devices use tokens).
/// Roles are Entra ID app roles: MusicTool.Admin / MusicTool.Sales (claim "roles").
/// </summary>
public static class AdminAuth
{
    public const string AdminRole = "MusicTool.Admin", SalesRole = "MusicTool.Sales";
    public const string AdminPolicy = "Admin", SalesPolicy = "Sales";   // Sales policy = Sales OR Admin
    public const string DeniedPath = "/admin/denied";

    public static void Add(WebApplicationBuilder b, MusicToolOptions opts)
    {
        var auth = opts.Auth;
        switch (auth.Mode)
        {
            case "EntraId":
                var ad = b.Configuration.GetSection("AzureAd");
                if (string.IsNullOrWhiteSpace(ad["TenantId"]) || string.IsNullOrWhiteSpace(ad["ClientId"]))
                    throw new InvalidOperationException("AzureAd:TenantId and AzureAd:ClientId are needed for Auth:Mode = EntraId (IT makes the app registration).");
                b.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme).AddMicrosoftIdentityWebApp(ad);
                b.Services.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o =>
                {
                    o.AccessDeniedPath = DeniedPath;
                    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    o.Cookie.SameSite = SameSiteMode.Lax;
                    o.ExpireTimeSpan = TimeSpan.FromHours(8);   // a working day; then log in again
                });
                break;
            case "Dev":
                if (!b.Environment.IsDevelopment())
                    throw new InvalidOperationException("MusicTool:Auth:Mode = Dev is for development only. Use EntraId or Windows.");
                b.Services.AddAuthentication(DevAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, DevAuthHandler>(DevAuthHandler.SchemeName, null);
                b.Services.AddSingleton(auth);
                break;
            case "Windows":
                // needs IT's answer first (§13): which AD groups are Admin / Sales
                throw new InvalidOperationException("MusicTool:Auth:Mode = Windows is not built yet (waiting for IT, SPEC_server.md §13). Use EntraId.");
            default:
                throw new InvalidOperationException($"MusicTool:Auth:Mode must be EntraId, Windows or Dev (now: '{auth.Mode}').");
        }
        b.Services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole(AdminRole))
            .AddPolicy(SalesPolicy, p => p.RequireAuthenticatedUser().RequireRole(SalesRole, AdminRole));
    }

    /// <summary>Account shown in op_log / devices.activated_by (an email-like name, never a password or token).</summary>
    public static string Account(ClaimsPrincipal u) =>
        u.FindFirst("preferred_username")?.Value ?? u.FindFirst(ClaimTypes.Upn)?.Value ?? u.Identity?.Name ?? "unknown";

    /// <summary>op_log actor_role: Admin / Sales.</summary>
    public static string Role(ClaimsPrincipal u) => u.IsInRole(AdminRole) ? "Admin" : "Sales";
}
