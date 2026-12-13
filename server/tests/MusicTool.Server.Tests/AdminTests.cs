using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>/admin/activate with the Dev login (Development only). Entra ID itself is checked on the real server (needs IT).</summary>
[Collection("db")]
public sealed class AdminTests
{
    private static App Admin(string role) => new(new() { ["MusicTool:Auth:Mode"] = "Dev", ["MusicTool:Auth:DevRole"] = role, ["MusicTool:Auth:DevUser"] = role.ToLowerInvariant() + ".user@casio.test" }, env: "Development");

    private static async Task<(HttpClient C, string Html)> OpenAsync(App app)
    {
        var c = app.CreateClient();
        return (c, await c.GetStringAsync("/admin/activate"));
    }

    private static async Task<string> MakeQrAsync(HttpClient c, string html, string site)
    {
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var r = await c.PostAsync("/admin/activate", new FormUrlEncodedContent(new Dictionary<string, string> { ["SiteCode"] = site, ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("Admin")]
    public async Task Sales_and_Admin_can_make_a_QR_that_sets_up_a_device(string role)
    {
        using var app = Admin(role);
        var (c, html) = await OpenAsync(app);
        Assert.Contains("SCH-DL-001", html);
        Assert.DoesNotContain("EVT-TN-001", html);   // turned-off places get no QR

        var page = await MakeQrAsync(c, html, "SCH-DL-001");
        Assert.Contains("data:image/png;base64,", page);
        Assert.Contains("One device only.", page);
        Assert.Contains("https://wa.me/?text=", page);
        var code = Regex.Match(page, "https://musictool\\.test/index\\.html#activate=([A-Za-z0-9_\\-.]+)").Groups[1].Value;
        Assert.NotEmpty(code);

        var dev = App.NewDeviceId();
        var r = await app.PostAsync(new { action = "activate", code, device_id = dev });
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Equal(role.ToLowerInvariant() + ".user@casio.test", await TestDb.One<string>("SELECT activated_by FROM dbo.devices WHERE device_id = @dev", new { dev }));

        // staff log: who (account + role), from where (IP + browser), what, for which place — never the code
        var row = await TestDb.One<(string role, string ip, string target, string change)>(
            "SELECT TOP 1 actor_role, ip, [target], change_detail FROM dbo.op_log WHERE [action] = 'activate_qr' AND actor_id = @a ORDER BY id DESC",
            new { a = role.ToLowerInvariant() + ".user@casio.test" });
        Assert.Equal((role, "10.0.3.25", "SCH-DL-001"), (row.role, row.ip, row.target));
        Assert.DoesNotContain(code.Split('.')[1], row.change);
    }

    [Fact]
    public async Task A_turned_off_place_gets_no_QR()
    {
        using var app = Admin("Sales");
        var (c, html) = await OpenAsync(app);
        var page = await MakeQrAsync(c, html, "EVT-TN-001");
        Assert.Contains("Choose the place from the list.", page);
        Assert.DoesNotContain("#activate=", page);
    }

    [Fact]
    public async Task Without_a_role_the_page_says_no_access()
    {
        using var app = Admin("");
        var r = await app.CreateClient().GetAsync("/admin/activate");
        Assert.EndsWith("/admin/denied", r.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains("You don't have access to this page. Ask the MusicTool admin.", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_pages_have_security_headers_and_are_not_cached()
    {
        using var app = Admin("Sales");
        var r = await app.CreateClient().GetAsync("/admin/activate");
        Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(r.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task A_form_without_the_antiforgery_token_is_refused()
    {
        using var app = Admin("Sales");
        var r = await app.CreateClient().PostAsync("/admin/activate", new FormUrlEncodedContent(new Dictionary<string, string> { ["SiteCode"] = "SCH-DL-001" }));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task The_server_tells_the_games_to_use_api()
    {
        using var app = new App();
        var js = await app.CreateClient().GetStringAsync("/config.js");
        Assert.Contains("url: '',", js);                                // the file in the repo stays empty
        Assert.EndsWith("window.APP_CONFIG.api.url = '/api';\n", js);   // the server adds this
    }
}
