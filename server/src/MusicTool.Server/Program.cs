// MusicTool company server — SPEC_server.md
// /api for the games (device tokens), /admin pages (Entra ID login), game pages as static files,
// and a daily clean-up of old logs (RetentionService).
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.Extensions.FileProviders;
using MusicTool.Server;
using MusicTool.Server.Api;
using MusicTool.Server.Data;
using MusicTool.Server.Security;
using MusicTool.Server.Services;

var builder = WebApplication.CreateBuilder(args);
var opts = builder.Configuration.GetSection(MusicToolOptions.Section).Get<MusicToolOptions>() ?? new();

// ---- settings that must be right, or the server does not start (§9, §12) ----
var conn = builder.Configuration.GetConnectionString("MusicTool");
if (string.IsNullOrWhiteSpace(conn))
    throw new InvalidOperationException("ConnectionStrings__MusicTool is not set (environment variable).");
var zone = opts.Zone();
var codes = ActivationCode.FromSetting(opts.Security.QrSigningKey);   // missing / short key → stops here (§9)
AdminAuth.Add(builder, opts);                                         // Dev outside Development → stops here (§12)
builder.Services.AddRazorPages(o => o.Conventions.AuthorizeFolder("/Admin", AdminAuth.SalesPolicy).AllowAnonymousToPage("/Admin/Denied"));

builder.Services.AddSingleton(opts);
builder.Services.AddSingleton(zone);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new Db(conn));
builder.Services.AddSingleton(codes);
builder.Services.AddSingleton<SiteStore>();
builder.Services.AddSingleton<DeviceStore>();
builder.Services.AddSingleton<SummaryStore>();
builder.Services.AddSingleton<AdminQueries>();
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(o => o.LowercaseUrls = true);   // /admin/sites, not /Admin/Sites
builder.Services.AddSingleton<OpLog>();
builder.Services.AddSingleton(sp => new PinGuard(opts.Security.StaffPin, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<LegacyApi>();
builder.Services.AddSingleton<RetentionService>();   // once a day: op_log older than 365 days (§8)
builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());

// rate limit per IP (standard RateLimiter, no extra library): /api 120 per minute
builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy("api", h => RateLimitPartition.GetFixedWindowLimiter(h.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = opts.RateLimit.ApiPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await ctx.HttpContext.Response.WriteAsJsonAsync(new { ok = false, error = "too many requests" }, ct);
    };
});

var app = builder.Build();

// ---- development only: make a test device and print its token once (step 3 check, before QR exists) ----
//   dotnet run -- dev-device d-1a2b3c SCH-DL-001
if (args is ["dev-device", var devId, var siteCode, ..])
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("dev-device works in Development only.");
    var token = Tokens.New();
    var nonce = "dev-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    await app.Services.GetRequiredService<DeviceStore>().UpsertAsync(devId, siteCode, Tokens.Hash(token), "dev-device command", nonce,
        DateTime.UtcNow.AddDays(opts.DeviceTokenDays));
    await app.Services.GetRequiredService<OpLog>().WriteAsync(new OpEntry("system", Environment.UserName, "system", "dev-device", "dev_device", "success")
        { Target = devId, Change = "test device at " + siteCode });   // the token is NOT logged
    Console.WriteLine($"Test device {devId} at {siteCode}. Token (shown once, not saved anywhere):");
    Console.WriteLine(token);
    return;
}

// ---- admin pages: security headers here only (the games use Google Fonts, so they get none — §9) ----
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/admin"))
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        ctx.Items["csp-nonce"] = nonce;
        var h = ctx.Response.Headers;
        h.ContentSecurityPolicy = $"default-src 'self'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; img-src 'self' data:; " +
                                  "form-action 'self'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'";
        h.XContentTypeOptions = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h.CacheControl = "no-store";
    }
    await next();
});

// ---- game pages (same server as /api → relative URL, no CORS) ----
var root = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, opts.StaticRoot));
if (Directory.Exists(root))
{
    var files = new PhysicalFileProvider(root);
    // only page files are served; never gas/, tools/, server/, notes (*.md) or Word files (manuals hold real settings)
    string[] blockedDirs = ["/gas", "/tools", "/server", "/.git", "/.claude", "/.github"];
    string[] allowed = [".html", ".js", ".css", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".ico", ".mp3", ".wav", ".ogg", ".mid", ".json", ".woff", ".woff2", ".pdf"];
    app.Use(async (ctx, next) =>
    {
        var p = ctx.Request.Path.Value ?? "/";
        if (p.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || p == "/healthz") { await next(); return; }
        var ext = Path.GetExtension(p);
        if (blockedDirs.Any(b => p.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase) || p.Equals(b, StringComparison.OrdinalIgnoreCase))
            || (ext.Length > 0 && !allowed.Contains(ext, StringComparer.OrdinalIgnoreCase)))
        { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        await next();
    });
    // config.js: the repo keeps api.url empty (it is public, and Cloudflare/Google use it too);
    // this server adds '/api' when it serves the file, so the games here talk to this server (§10)
    app.MapGet("/config.js", () =>
    {
        var path = Path.Combine(root, "config.js");
        return File.Exists(path)
            ? Results.Text(File.ReadAllText(path) + "\n// added by the company server: same server → relative path, device token in key\nwindow.APP_CONFIG.api.url = '/api';\n", "text/javascript; charset=utf-8")
            : Results.NotFound();
    });
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
}
else app.Logger.LogWarning("StaticRoot {Root} not found: game pages are not served", root);

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/healthz", () => Results.Text("ok"));
LegacyApi.Map(app);
app.MapRazorPages();
app.Run();

// lets the test project start the app (WebApplicationFactory)
public partial class Program { }
