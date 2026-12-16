using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Api;

/// <summary>
/// /api — same shape and the same error strings as Code.gs v5 (SPEC_server.md §4), so the games need no change
/// except activation (step 4). The token goes in "key", where the games already put the Code.gs KEY.
/// </summary>
public sealed partial class LegacyApi(SiteStore sites, DeviceStore devices, SummaryStore summary, OpLog log, PinGuard pins,
                              ActivationCode codes, MusicToolOptions opts, TimeProvider clock, TimeZoneInfo zone, ILogger<LegacyApi> errors)
{
    public const int Version = 6, MaxBodyBytes = 256 * 1024;
    public static readonly string[] Actions = ["activate", "summary", "sites", "site_request", "pin"];

    // activate has its own, lower limit (10 per minute per IP, §4-1): it is the only action without a token
    private readonly PartitionedRateLimiter<string> _activateLimit = PartitionedRateLimiter.Create<string, string>(ip =>
        RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions { PermitLimit = opts.RateLimit.ActivatePerMinute, Window = TimeSpan.FromMinutes(1) }));

    public static void Map(WebApplication app)
    {
        app.MapGet("/api", (HttpContext h, LegacyApi api) => api.Get(h)).RequireRateLimiting("api");
        app.MapPost("/api", (HttpContext h, LegacyApi api) => api.PostAsync(h)).RequireRateLimiting("api");
    }

    /* ---------- GET: ping only (Code.gs: ranking / nick are not in the company version) ---------- */
    public IResult Get(HttpContext h) =>
        h.Request.Query["action"] == "ping"
            ? Results.Json(new { ok = true, time = clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), version = Version,
                                 build = Version + ".0", games = SummaryValidator.Games, actions = Actions })
            : Fail("unknown action");

    /* ---------- POST ---------- */
    public async Task<IResult> PostAsync(HttpContext h)
    {
        var sw = Stopwatch.StartNew();
        var body = await ReadBodyAsync(h.Request);
        if (body is null) return Fail("too large");
        JsonElement d;
        try
        {
            using var doc = JsonDocument.Parse(body);
            d = doc.RootElement.Clone();
        }
        catch (JsonException) { return Fail("bad json"); }
        if (d.ValueKind != JsonValueKind.Object) return Fail("bad json");

        var action = Str(d, "action");
        var dev = SummaryValidator.Clean(Str(d, "device_id"), 12);
        var place = "POST /api " + SummaryValidator.Clean(action, 20);
        var actor = dev.Length > 0 ? dev : "-";

        if (action == "activate") return await ActivateAsync(h, d, actor, place, sw);   // the only action without a token

        // the token: every failure is "wrong key" for the device (the games already show a message for it);
        // the real reason goes to op_log only
        var (device, why) = await CheckTokenAsync(Str(d, "key"), dev);
        if (device is null)
        {
            await log.WriteAsync(new OpEntry("device", actor, "device", place, Short(action), "failed") { Error = "wrong key: " + why, Ms = Ms(sw) });
            return Fail("wrong key");
        }

        try
        {
            return action switch
            {
                "summary" => await SummaryAsync(d, device, place, sw),
                "sites" => await SitesAsync(device, place, sw),
                "site_request" => await SiteRequestAsync(d, device, place, sw),
                "pin" => await PinAsync(d, device, place, sw),
                _ => await UnknownAsync(device, place, action, sw)
            };
        }
        catch (Exception e)
        {
            errors.LogError(e, "api {Action} failed", action);
            await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, Short(action), "failed") { Error = "server error: " + e.GetType().Name, Ms = Ms(sw) });
            return Fail("server error");
        }
    }

    private async Task<(DeviceRow? Device, string Why)> CheckTokenAsync(string token, string dev)
    {
        if (!Tokens.LooksValid(token)) return (null, token.Length == 0 ? "no token" : "bad token shape");
        var row = await devices.FindByTokenHashAsync(Tokens.Hash(token));
        if (row is null) return (null, "unknown token");
        if (row.status != "active") return (null, "device turned off");
        if (row.expires_utc <= clock.GetUtcNow().UtcDateTime) return (null, "device expired");
        if (row.device_id != dev) return (null, "device_id differs from the token's device");
        // a working, not-yet-expired token is extended on every use (sliding expiry, §5-3)
        await devices.TouchAsync(row.device_id, null, clock.GetUtcNow().UtcDateTime.AddDays(opts.DeviceTokenDays));
        return (row, "");
    }

    /* ---------- activate: QR code → device token (SPEC_server.md §5) ---------- */
    private async Task<IResult> ActivateAsync(HttpContext h, JsonElement d, string actor, string place, Stopwatch sw)
    {
        using var lease = _activateLimit.AttemptAcquire(h.Connection.RemoteIpAddress?.ToString() ?? "-");
        if (!lease.IsAcquired) return Results.Json(new { ok = false, error = "too many requests" }, statusCode: StatusCodes.Status429TooManyRequests);

        async Task<IResult> No(string error, string why)
        {
            await log.WriteAsync(new OpEntry("device", actor, "device", place, "activate", "failed") { Error = why, Ms = Ms(sw) });
            return Fail(error);
        }

        var dev = Str(d, "device_id");
        if (!DeviceIdRx().IsMatch(dev)) return await No("bad device_id", "bad device_id");

        // every problem with the code is "bad code" for the device; the real reason (and 8 characters of the nonce) go to op_log
        var check = codes.Verify(Str(d, "code"), clock.GetUtcNow());
        var tag = check.Payload is { } pl ? $" (QR {pl.NonceForLog}, {pl.SiteCode})" : "";
        if (!check.Ok) return await No("bad code", "bad code: " + check.Failure + tag);
        var p = check.Payload!;

        var site = await sites.GetAsync(p.SiteCode);
        if (site is not { active: true }) return await No("site inactive", "site inactive" + tag);

        var token = Tokens.New();
        var expires = clock.GetUtcNow().UtcDateTime.AddDays(opts.DeviceTokenDays);
        if (!await devices.ActivateAsync(dev, site.site_code, Tokens.Hash(token), p.CreatedBy, p.Nonce, expires))
            return await No("bad code", "bad code: already used" + tag);

        await log.WriteAsync(new OpEntry("device", dev, "device", place, "activate", "success")
            { Target = site.site_code, Change = $"set up at {site.site_code} with QR {p.NonceForLog} made by {p.CreatedBy}", Ms = Ms(sw) });   // never the token or the whole code
        return Results.Json(new
        {
            ok = true, token,
            site = new SiteInfo(site.site_code, site.site_type, site.site_name, site.city, site.state),
            expires = expires.ToString("yyyy-MM-ddTHH:mm:ssZ")
        });
    }

    private async Task<IResult> SummaryAsync(JsonElement d, DeviceRow device, string place, Stopwatch sw)
    {
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
        JsonElement? rows = d.TryGetProperty("rows", out var r) ? r : null;

        // look up only the places these rows name (one query), then check every row like Code.gs
        var named = rows is { ValueKind: JsonValueKind.Array } arr
            ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("site_code", out _))
                 .Select(x => SummaryValidator.JsString(x.GetProperty("site_code")))
            : [];
        var known = await sites.ExistingAsync(named);
        var check = SummaryValidator.Check(rows, Str(d, "device_id"), known.Contains, today, nowUtc);
        if (!check.Ok)
        {
            var first = check.Rejected.Count > 0 ? $"{check.Rejected.Count}{(check.Rejected.Count == SummaryValidator.MaxRejected ? "+" : "")} bad rows, first: {check.Rejected[0].Error}" : check.Error;
            await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "summary", "failed") { Target = device.site_code, Error = first, Ms = Ms(sw) });
            return check.Rejected.Count > 0
                ? Results.Json(new { ok = false, error = check.Error, rejected = check.Rejected })
                : Fail(check.Error!);
        }

        var (added, updated) = await summary.SaveAsync(check.Rows, nowUtc);
        var version = check.Rows[^1].AppVersion;
        await devices.TouchAsync(device.device_id, version);
        // rows for another place are kept (unsent data from before the place was changed), but noted (§4-3)
        var other = check.Rows.Select(x => x.SiteCode).Where(x => x != device.site_code).Distinct().ToList();
        await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "summary", "success")
        {
            Client = version, Target = device.site_code,
            Change = $"{check.Rows.Count} rows ({added} new, {updated} overwritten), {check.Rows.Sum(x => x.Plays)} plays"
                     + (other.Count > 0 ? "; site differs from device: " + string.Join(",", other) : ""),
            Ms = Ms(sw)
        });
        return Results.Json(new { ok = true, saved = check.Rows.Count, added, updated });
    }

    private async Task<IResult> SitesAsync(DeviceRow device, string place, Stopwatch sw)
    {
        var list = await sites.ActiveAsync();
        await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "sites", "success") { Change = list.Count + " sites", Ms = Ms(sw) });
        return Results.Json(new { ok = true, sites = list });
    }

    private async Task<IResult> SiteRequestAsync(JsonElement d, DeviceRow device, string place, Stopwatch sw)
    {
        var type = Str(d, "site_type");
        var name = SummaryValidator.Clean(Str(d, "site_name"), 80);
        if (!SiteStore.Types.Contains(type) || name.Length < 3)
        {
            await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "site_request", "failed") { Error = "bad request", Ms = Ms(sw) });
            return Fail("bad request");
        }
        var site = await sites.RequestAsync(type, name, "device " + device.device_id);
        await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "site_request", "success")
            { Target = site.site_code, Change = $"new place (needs review): {type} / {name}", Ms = Ms(sw) });
        return Results.Json(new { ok = true, site });
    }

    private async Task<IResult> PinAsync(JsonElement d, DeviceRow device, string place, Stopwatch sw)
    {
        var (result, fails) = pins.Check(device.device_id, Str(d, "pin"));
        var (error, note) = result switch
        {
            PinResult.Ok => ((string?)null, (string?)null),
            PinResult.NotSet => ("pin not set", "StaffPin not set or not 4-8 digits"),
            PinResult.Locked => ("too many tries", "locked (too many tries)"),
            _ => ("wrong pin", $"wrong pin ({fails})")   // the PIN itself is never logged
        };
        await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, "pin", error is null ? "success" : "failed")
            { Target = "settings", Error = note, Ms = Ms(sw) });
        return error is null ? Results.Json(new { ok = true }) : Fail(error);
    }

    private async Task<IResult> UnknownAsync(DeviceRow device, string place, string action, Stopwatch sw)
    {
        await log.WriteAsync(new OpEntry("device", device.device_id, "device", place, Short(action), "failed") { Error = "unknown action", Ms = Ms(sw) });
        return Fail("unknown action");
    }

    /* ---------- helpers ---------- */
    public static IResult Fail(string error) => Results.Json(new { ok = false, error });

    /// <summary>The body as text, or null when it is over 256 KB. (Games send text/plain, so it is read as text, then parsed.)</summary>
    private static async Task<string?> ReadBodyAsync(HttpRequest req)
    {
        if (req.ContentLength > MaxBodyBytes) return null;
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = await req.Body.ReadAsync(buf)) > 0)
        {
            if (ms.Length + n > MaxBodyBytes) return null;
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static string Str(JsonElement d, string name) =>
        d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Short(string action) => action.Length == 0 ? "-" : SummaryValidator.Clean(action, 30);
    private static int Ms(Stopwatch sw) => (int)sw.ElapsedMilliseconds;
    [GeneratedRegex("^d-[0-9a-f]{6}$")] private static partial Regex DeviceIdRx();
}
