using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MusicTool.Server.Security;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>action "activate" (SPEC_server.md §5, §12): QR works once, for 24 hours, only if real.</summary>
[Collection("db")]
public sealed class ActivateTests : IDisposable
{
    private readonly App _app = new();
    public void Dispose() => _app.Dispose();

    private string NewCode(string site = "SCH-DL-001", string by = "rahul@casio.test") =>
        _app.Services.GetRequiredService<ActivationCode>().Create(site, by, _app.Clock.GetUtcNow(), TimeSpan.FromHours(24)).Code;

    private Task<JsonElement> Activate(string code, string dev) => _app.PostAsync(new { action = "activate", code, device_id = dev });
    private static string Err(JsonElement r) => r.GetProperty("error").GetString()!;

    [Fact]
    public async Task A_new_QR_sets_up_the_device_and_its_token_works()
    {
        var dev = App.NewDeviceId(); var code = NewCode();
        var r = await Activate(code, dev);
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        var token = r.GetProperty("token").GetString()!;
        Assert.True(Tokens.LooksValid(token));
        Assert.Equal("SCH-DL-001", r.GetProperty("site").GetProperty("site_code").GetString());
        Assert.Equal("school", r.GetProperty("site").GetProperty("site_type").GetString());
        var expires = DateTime.Parse(r.GetProperty("expires").GetString()!).ToUniversalTime();
        Assert.InRange((expires - _app.Clock.GetUtcNow().UtcDateTime).TotalDays, 399.9, 400.1);

        Assert.True((await _app.PostAsync(new { action = "sites", device_id = dev, key = token })).GetProperty("ok").GetBoolean());
        Assert.Equal("rahul@casio.test", await TestDb.One<string>("SELECT activated_by FROM dbo.devices WHERE device_id = @dev", new { dev }));

        // op_log: who/where with 8 characters of the nonce — never the token or the whole code
        var log = await TestDb.One<string>("SELECT change_detail FROM dbo.op_log WHERE actor_id = @dev AND [action] = 'activate' AND result = 'success'", new { dev });
        Assert.Contains("SCH-DL-001", log);
        await NoneInDb(token, code, code.Split('.')[1], token[..20]);
    }

    [Fact]
    public async Task The_same_QR_works_only_once_even_on_the_same_device()
    {
        var code = NewCode();
        var first = App.NewDeviceId();
        Assert.True((await Activate(code, first)).GetProperty("ok").GetBoolean());
        Assert.Equal("bad code", Err(await Activate(code, first)));
        Assert.Equal("bad code", Err(await Activate(code, App.NewDeviceId())));
        Assert.Contains("already used", await TestDb.One<string>("SELECT TOP 1 error FROM dbo.op_log WHERE [action] = 'activate' AND result = 'failed' AND actor_id = @first ORDER BY id DESC", new { first }));
    }

    [Fact]
    public async Task Ten_devices_reading_the_same_QR_at_once_only_one_is_set_up()
    {
        var code = NewCode();
        var devs = Enumerable.Range(0, 10).Select(_ => App.NewDeviceId()).ToList();
        var results = await Task.WhenAll(devs.Select(d => Activate(code, d)));
        Assert.Equal(1, results.Count(r => r.GetProperty("ok").GetBoolean()));
        Assert.All(results.Where(r => !r.GetProperty("ok").GetBoolean()), r => Assert.Equal("bad code", Err(r)));
        Assert.Equal(1, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.devices WHERE device_id IN @devs", new { devs }));
    }

    [Fact]
    public async Task After_24_hours_the_QR_is_bad_code()
    {
        var code = NewCode();
        _app.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal("bad code", Err(await Activate(code, App.NewDeviceId())));
    }

    [Fact]
    public async Task A_device_in_use_keeps_working_but_an_unused_one_expires()
    {
        var used = App.NewDeviceId(); var unused = App.NewDeviceId();
        var tUsed = (await Activate(NewCode(), used)).GetProperty("token").GetString()!;
        var tUnused = (await Activate(NewCode(), unused)).GetProperty("token").GetString()!;
        Task<JsonElement> Sites(string dev, string key) => _app.PostAsync(new { action = "sites", device_id = dev, key });

        _app.Clock.Advance(TimeSpan.FromDays(300));
        Assert.True((await Sites(used, tUsed)).GetProperty("ok").GetBoolean());   // used → end date moves to day 700
        _app.Clock.Advance(TimeSpan.FromDays(150));                                // day 450
        Assert.True((await Sites(used, tUsed)).GetProperty("ok").GetBoolean());
        Assert.Equal("wrong key", Err(await Sites(unused, tUnused)));             // not used since day 0 → expired
        // an expired token is not brought back by trying again
        Assert.Equal("wrong key", Err(await Sites(unused, tUnused)));
    }

    [Fact]
    public async Task A_changed_or_foreign_QR_is_bad_code()
    {
        var code = NewCode();
        var changed = code[..5] + (code[5] == 'A' ? 'B' : 'A') + code[6..];
        Assert.Equal("bad code", Err(await Activate(changed, App.NewDeviceId())));
        // made with another signing key (e.g. after IT changed the key): every unused QR stops working
        var foreign = new ActivationCode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).Create("SCH-DL-001", "x", _app.Clock.GetUtcNow(), TimeSpan.FromHours(24)).Code;
        Assert.Equal("bad code", Err(await Activate(foreign, App.NewDeviceId())));
        Assert.Equal("bad code", Err(await Activate("", App.NewDeviceId())));
    }

    [Fact]
    public async Task A_turned_off_place_cannot_be_set_up()
    {
        Assert.Equal("site inactive", Err(await Activate(NewCode("EVT-TN-001"), App.NewDeviceId())));
        Assert.Equal("site inactive", Err(await Activate(NewCode("XYZ-00-999"), App.NewDeviceId())));   // no such place
    }

    [Theory]
    [InlineData("")]
    [InlineData("d-ABCDEF")]
    [InlineData("device1")]
    public async Task A_bad_device_id_is_refused(string dev) =>
        Assert.Equal("bad device_id", Err(await Activate(NewCode(), dev)));

    [Fact]
    public async Task A_new_QR_on_the_same_device_moves_it_and_the_old_token_stops()
    {
        var dev = App.NewDeviceId();
        var old = (await Activate(NewCode("SCH-DL-001"), dev)).GetProperty("token").GetString()!;
        var r = await Activate(NewCode("DLR-MH-001"), dev);
        var fresh = r.GetProperty("token").GetString()!;
        Assert.Equal("DLR-MH-001", r.GetProperty("site").GetProperty("site_code").GetString());
        Assert.Equal("wrong key", Err(await _app.PostAsync(new { action = "sites", device_id = dev, key = old })));
        Assert.True((await _app.PostAsync(new { action = "sites", device_id = dev, key = fresh })).GetProperty("ok").GetBoolean());
        Assert.Equal("DLR-MH-001", await TestDb.One<string>("SELECT site_code FROM dbo.devices WHERE device_id = @dev", new { dev }));
    }

    [Fact]
    public async Task Ping_lists_activate() =>
        Assert.Contains("activate", await _app.CreateClient().GetStringAsync("/api?action=ping"));

    private static async Task NoneInDb(params string[] secrets)
    {
        foreach (var s in secrets)
            Assert.Equal(0, await TestDb.One<int>(
                """
                SELECT (SELECT COUNT(*) FROM dbo.op_log WHERE CONCAT(actor_id, '|', client, '|', place, '|', [target], '|', change_detail, '|', error) LIKE '%' + @s + '%')
                     + (SELECT COUNT(*) FROM dbo.devices WHERE CONCAT(device_id, '|', activated_by, '|', activation_nonce, '|', app_version) LIKE '%' + @s + '%')
                """, new { s }));
    }
}

[Collection("db")]
public sealed class ActivateSettingsTests
{
    [Fact]
    public async Task Activate_is_limited_to_a_few_tries_per_minute()
    {
        using var app = new App(new() { ["MusicTool:RateLimit:ActivatePerMinute"] = "2" });
        for (var i = 0; i < 2; i++) Assert.Equal("bad code", (await app.PostAsync(new { action = "activate", code = "x.y", device_id = App.NewDeviceId() })).GetProperty("error").GetString());
        Assert.Equal("too many requests", (await app.PostAsync(new { action = "activate", code = "x.y", device_id = App.NewDeviceId() })).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("c2hvcnQ=")]
    public void No_or_short_signing_key_stops_the_start(string? key)
    {
        using var app = new App(new() { ["MusicTool:Security:QrSigningKey"] = key });
        Assert.Contains("QrSigningKey", Assert.ThrowsAny<Exception>(() => app.CreateClient()).ToString());
    }

    [Fact]
    public void EntraId_without_app_registration_stops_the_start()
    {
        using var app = new App(new() { ["MusicTool:Auth:Mode"] = "EntraId", ["AzureAd:ClientId"] = "" });
        Assert.Contains("AzureAd:TenantId and AzureAd:ClientId", Assert.ThrowsAny<Exception>(() => app.CreateClient()).ToString());
    }
}
