using System.Net;
using System.Text;
using System.Text.Json;
using MusicTool.Server.Api;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>/api against SQL Server (SPEC_server.md §4, step 3 of §11, and the §12 checks it covers).</summary>
[Collection("db")]
public sealed class ApiTests : IDisposable
{
    private readonly App _app = new();
    public void Dispose() => _app.Dispose();

    private static string Err(JsonElement r) => r.GetProperty("error").GetString()!;
    private static bool Ok(JsonElement r) => r.GetProperty("ok").GetBoolean();

    private object Row(string dev, object? patch = null)
    {
        var row = new Dictionary<string, object?>
        {
            ["date"] = _app.TodayIndia(), ["device_id"] = dev, ["site_code"] = "SCH-DL-001", ["game"] = "piano", ["level"] = "beginner",
            ["song"] = "mary", ["time_band"] = "10-12", ["plays"] = 3, ["clears"] = 2, ["avg_score"] = 500, ["max_score"] = 900,
            ["avg_accuracy"] = 0.8, ["app_version"] = "2027.01.1", ["sent_at"] = _app.Clock.GetUtcNow().UtcDateTime.ToString("o")
        };
        if (patch is not null)
            foreach (var p in patch.GetType().GetProperties()) row[p.Name] = p.GetValue(patch);
        return row;
    }

    /* ---------- ping ---------- */
    [Fact]
    public async Task Ping_says_version_6_so_Test_connection_shows_it()
    {
        var r = await (await _app.CreateClient().GetAsync("/api?action=ping")).Content.ReadAsStringAsync();
        var j = JsonDocument.Parse(r).RootElement;
        Assert.True(Ok(j));
        Assert.Equal(6, j.GetProperty("version").GetInt32());
        Assert.Equal("6.0", j.GetProperty("build").GetString());
        Assert.Contains("piano", r);
        Assert.Contains("summary", r);
    }

    [Fact]
    public async Task Get_without_ping_is_unknown_action()
    {
        var j = JsonDocument.Parse(await _app.CreateClient().GetStringAsync("/api?action=ranking")).RootElement;
        Assert.Equal("unknown action", Err(j));
    }

    /* ---------- token ---------- */
    [Fact]
    public async Task Every_bad_token_is_wrong_key_and_the_log_has_the_real_reason()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        var other = App.NewDeviceId(); await _app.AddDeviceAsync(other);
        var expired = App.NewDeviceId(); var expiredToken = await _app.AddDeviceAsync(expired, days: 1);
        _app.Clock.Advance(TimeSpan.FromDays(2));

        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = dev })));                        // no token
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = dev, key = "abc" })));           // bad shape
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = dev, key = MusicTool.Server.Security.Tokens.New() })));   // unknown
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = other, key = token })));         // another device's token
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = expired, key = expiredToken }))); // expired
        Assert.True(Ok(await _app.PostAsync(new { action = "sites", device_id = dev, key = token })));                          // the right one still works

        var reasons = await TestDb.One<string>("SELECT STRING_AGG(error, ' | ') FROM dbo.op_log WHERE actor_id IN (@dev, @other, @expired) AND result = 'failed'", new { dev, other, expired });
        Assert.Contains("no token", reasons);
        Assert.Contains("bad token shape", reasons);
        Assert.Contains("unknown token", reasons);
        Assert.Contains("device_id differs", reasons);
        Assert.Contains("device expired", reasons);
        await NoSecretInDb(token, expiredToken);
    }

    [Fact]
    public async Task A_turned_off_device_gets_wrong_key()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        await TestDb.One<int>("UPDATE dbo.devices SET status = 'revoked', revoked_utc = SYSUTCDATETIME(), revoked_by = 'test' WHERE device_id = @dev; SELECT @@ROWCOUNT", new { dev });
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = dev, key = token })));
        Assert.Contains("device turned off", await TestDb.One<string>("SELECT TOP 1 error FROM dbo.op_log WHERE actor_id = @dev ORDER BY id DESC", new { dev }));
    }

    [Fact]
    public async Task Broken_or_huge_bodies_are_refused()
    {
        var c = _app.CreateClient();
        var bad = await (await c.PostAsync("/api", new StringContent("{not json", Encoding.UTF8, "text/plain"))).Content.ReadAsStringAsync();
        Assert.Contains("bad json", bad);
        var huge = await (await c.PostAsync("/api", new StringContent("{\"x\":\"" + new string('a', LegacyApi.MaxBodyBytes) + "\"}", Encoding.UTF8, "text/plain"))).Content.ReadAsStringAsync();
        Assert.Contains("too large", huge);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("winners")]
    [InlineData("insta")]
    public async Task Old_actions_are_not_there(string action)
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        Assert.Equal("unknown action", Err(await _app.PostAsync(new { action, device_id = dev, key = token })));
    }

    /* ---------- sites / site_request ---------- */
    [Fact]
    public async Task Sites_lists_active_places_only()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        var r = await _app.PostAsync(new { action = "sites", device_id = dev, key = token });
        var codes = r.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("site_code").GetString()).ToList();
        Assert.Contains("SCH-DL-001", codes);
        Assert.DoesNotContain("EVT-TN-001", codes);   // active = 0 in the sample data
        var first = r.GetProperty("sites")[0];
        foreach (var f in new[] { "site_code", "site_type", "site_name", "city", "state" }) Assert.True(first.TryGetProperty(f, out _), f);
    }

    [Fact]
    public async Task Not_in_the_list_makes_a_place_to_be_checked()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        var r = await _app.PostAsync(new { action = "site_request", device_id = dev, key = token, site_type = "school", site_name = "=Green Valley School  " });   // "=" dropped, spaces trimmed (Code.gs clean_)
        Assert.True(Ok(r));
        var code = r.GetProperty("site").GetProperty("site_code").GetString()!;
        Assert.Matches("^NEW-[0-9A-F]{6}$", code);
        Assert.Equal("Green Valley School", r.GetProperty("site").GetProperty("site_name").GetString());
        Assert.Equal("needs_review/0", await TestDb.One<string>("SELECT status + '/' + CAST(active AS varchar) FROM dbo.sites WHERE site_code = @code", new { code }));

        Assert.Equal("bad request", Err(await _app.PostAsync(new { action = "site_request", device_id = dev, key = token, site_type = "shop", site_name = "Some shop" })));
        Assert.Equal("bad request", Err(await _app.PostAsync(new { action = "site_request", device_id = dev, key = token, site_type = "school", site_name = "ab" })));
    }

    /* ---------- summary ---------- */
    [Fact]
    public async Task Sending_the_same_totals_twice_overwrites_and_never_doubles()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        object[] rows = [Row(dev), Row(dev, new { game = "peekaboo", song = "", avg_accuracy = "" })];

        var first = await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows });
        Assert.True(Ok(first), first.ToString());
        Assert.Equal((2, 2, 0), (first.GetProperty("saved").GetInt32(), first.GetProperty("added").GetInt32(), first.GetProperty("updated").GetInt32()));

        rows[0] = Row(dev, new { plays = 5, clears = 4 });   // more plays later the same day
        var again = await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows });
        Assert.Equal((0, 2), (again.GetProperty("added").GetInt32(), again.GetProperty("updated").GetInt32()));

        Assert.Equal(2, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.daily_summary WHERE device_id = @dev", new { dev }));
        Assert.Equal(5, await TestDb.One<int>("SELECT plays FROM dbo.daily_summary WHERE device_id = @dev AND game = 'piano'", new { dev }));
        Assert.Null(await TestDb.One<decimal?>("SELECT avg_accuracy FROM dbo.daily_summary WHERE device_id = @dev AND game = 'peekaboo'", new { dev }));
        Assert.Equal("2027.01.1", await TestDb.One<string>("SELECT app_version FROM dbo.devices WHERE device_id = @dev AND last_seen_utc IS NOT NULL", new { dev }));
    }

    [Fact]
    public async Task One_bad_row_saves_nothing_so_the_device_keeps_its_data()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        var r = await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows = new[] { Row(dev), Row(dev, new { level = "expert" }), Row(dev, new { plays = 0 }) } });
        Assert.False(Ok(r));
        Assert.Equal("bad rows: unknown level", Err(r));
        Assert.Equal([1, 2], r.GetProperty("rejected").EnumerateArray().Select(x => x.GetProperty("i").GetInt32()));
        Assert.Equal(0, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.daily_summary WHERE device_id = @dev", new { dev }));
        Assert.Equal("2 bad rows, first: unknown level", await TestDb.One<string>("SELECT TOP 1 error FROM dbo.op_log WHERE actor_id = @dev AND [action] = 'summary' ORDER BY id DESC", new { dev }));
    }

    [Fact]
    public async Task Rows_for_unknown_places_and_other_devices_are_refused()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        Assert.Equal("bad rows: unknown site_code", Err(await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows = new[] { Row(dev, new { site_code = "XXX-00-000" }) } })));
        Assert.Equal("bad rows: bad device_id", Err(await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows = new[] { Row("d-000000") } })));
        Assert.Equal("no rows", Err(await _app.PostAsync(new { action = "summary", device_id = dev, key = token })));
    }

    [Fact]
    public async Task Rows_from_the_old_place_are_kept_and_noted_in_the_log()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev, site: "SCH-DL-001");
        var r = await _app.PostAsync(new { action = "summary", device_id = dev, key = token, rows = new[] { Row(dev, new { site_code = "DLR-MH-001" }) } });
        Assert.True(Ok(r), r.ToString());
        Assert.Contains("site differs from device: DLR-MH-001", await TestDb.One<string>("SELECT TOP 1 change_detail FROM dbo.op_log WHERE actor_id = @dev AND [action] = 'summary' ORDER BY id DESC", new { dev }));
    }

    /* ---------- pin ---------- */
    [Fact]
    public async Task Pin_locks_after_5_wrong_tries_for_10_minutes_and_is_never_logged()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        Task<JsonElement> Try(string pin) => _app.PostAsync(new { action = "pin", device_id = dev, key = token, pin });

        Assert.True(Ok(await Try("8642")));
        for (var i = 0; i < 5; i++) Assert.Equal("wrong pin", Err(await Try("1111")));
        Assert.Equal("too many tries", Err(await Try("8642")));   // even the right PIN, while locked
        _app.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(Ok(await Try("8642")));

        var other = App.NewDeviceId(); var otherToken = await _app.AddDeviceAsync(other);   // the lock is per device
        Assert.True(Ok(await _app.PostAsync(new { action = "pin", device_id = other, key = otherToken, pin = "8642" })));
        await NoSecretInDb(token, otherToken, "8642", "1111");
    }

    /* ---------- §12 checks that step 3 covers ---------- */
    [Fact]
    public async Task Device_log_rows_have_no_IP()
    {
        var dev = App.NewDeviceId(); var token = await _app.AddDeviceAsync(dev);
        await _app.PostAsync(new { action = "sites", device_id = dev, key = token });
        Assert.Equal(0, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.op_log WHERE actor_type = 'device' AND ip IS NOT NULL"));
    }

    [Theory]
    [InlineData("/index.html", HttpStatusCode.OK)]
    [InlineData("/casio-data.js", HttpStatusCode.OK)]
    [InlineData("/", HttpStatusCode.OK)]
    [InlineData("/gas/Code.gs", HttpStatusCode.NotFound)]
    [InlineData("/server/db/001_schema.sql", HttpStatusCode.NotFound)]
    [InlineData("/tools/x.html", HttpStatusCode.NotFound)]
    [InlineData("/SPEC_unified_mode.md", HttpStatusCode.NotFound)]
    [InlineData("/Game_Zone_manual.docx", HttpStatusCode.NotFound)]
    public async Task Game_pages_are_served_but_code_and_notes_are_not(string path, HttpStatusCode want) =>
        Assert.Equal(want, (await _app.CreateClient().GetAsync(path)).StatusCode);

    /// <summary>Tokens and PINs must not be anywhere in the database (§12).</summary>
    private static async Task NoSecretInDb(params string[] secrets)
    {
        foreach (var s in secrets)
            Assert.Equal(0, await TestDb.One<int>(
                """
                SELECT (SELECT COUNT(*) FROM dbo.op_log WHERE CONCAT(actor_id, '|', client, '|', place, '|', [target], '|', change_detail, '|', error) LIKE '%' + @s + '%')
                     + (SELECT COUNT(*) FROM dbo.devices WHERE CONCAT(device_id, '|', activated_by, '|', activation_nonce, '|', app_version) LIKE '%' + @s + '%')
                """, new { s }));
    }
}

/// <summary>Settings that need their own app instance.</summary>
[Collection("db")]
public sealed class ApiSettingsTests
{
    [Fact]
    public async Task No_staff_pin_on_the_server_says_pin_not_set()
    {
        using var app = new App(new() { ["MusicTool:Security:StaffPin"] = null });
        var dev = App.NewDeviceId(); var token = await app.AddDeviceAsync(dev);
        Assert.Equal("pin not set", (await app.PostAsync(new { action = "pin", device_id = dev, key = token, pin = "1234" })).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Too_many_calls_from_one_address_get_429()
    {
        using var app = new App(new() { ["MusicTool:RateLimit:ApiPerMinute"] = "3" });
        var c = app.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api?action=ping")).StatusCode);
        var r = await c.GetAsync("/api?action=ping");
        Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
        Assert.Contains("too many requests", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Dev_login_on_a_real_server_stops_the_start()
    {
        using var app = new App(new() { ["MusicTool:Auth:Mode"] = "Dev" }, env: "Production");
        var e = Assert.ThrowsAny<Exception>(() => app.CreateClient());
        Assert.Contains("development only", e.ToString());
    }

    [Fact]
    public void No_connection_string_stops_the_start()
    {
        using var app = new App(new() { ["ConnectionStrings:MusicTool"] = "" });
        var e = Assert.ThrowsAny<Exception>(() => app.CreateClient());
        Assert.Contains("ConnectionStrings__MusicTool", e.ToString());
    }
}
