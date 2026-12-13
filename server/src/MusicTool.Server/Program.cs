// MusicTool company server — SPEC_server.md
// Step 3: /api (ping, summary, sites, site_request, pin) + game pages as static files.
// Activation (QR), admin pages and Entra ID login are added in steps 4–5.
using System.Threading.RateLimiting;
using Microsoft.Extensions.FileProviders;
using MusicTool.Server;
using MusicTool.Server.Api;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

var builder = WebApplication.CreateBuilder(args);
var opts = builder.Configuration.GetSection(MusicToolOptions.Section).Get<MusicToolOptions>() ?? new();

// ---- settings that must be right, or the server does not start (§9, §12) ----
var conn = builder.Configuration.GetConnectionString("MusicTool");
if (string.IsNullOrWhiteSpace(conn))
    throw new InvalidOperationException("ConnectionStrings__MusicTool is not set (environment variable).");
if (opts.Auth.Mode == "Dev" && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("MusicTool:Auth:Mode = Dev is for development only. Use EntraId or Windows.");
var zone = opts.Zone();

builder.Services.AddSingleton(opts);
builder.Services.AddSingleton(zone);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new Db(conn));
builder.Services.AddSingleton<SiteStore>();
builder.Services.AddSingleton<DeviceStore>();
builder.Services.AddSingleton<SummaryStore>();
builder.Services.AddSingleton<OpLog>();
builder.Services.AddSingleton(sp => new PinGuard(opts.Security.StaffPin, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<LegacyApi>();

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
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
}
else app.Logger.LogWarning("StaticRoot {Root} not found: game pages are not served", root);

app.UseRateLimiter();
app.MapGet("/healthz", () => Results.Text("ok"));
LegacyApi.Map(app);
app.Run();

// lets the test project start the app (WebApplicationFactory)
public partial class Program { }
