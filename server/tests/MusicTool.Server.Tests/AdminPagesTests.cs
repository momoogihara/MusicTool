using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MusicTool.Server.Admin;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>Step 5 admin pages (SPEC_server.md §6, §12) with the Dev login. Each test makes its own places/devices.</summary>
[Collection("db")]
public sealed class AdminPagesTests : IDisposable
{
    private readonly App _admin = Make("Admin"), _sales = Make("Sales");
    public void Dispose() { _admin.Dispose(); _sales.Dispose(); }

    private static App Make(string role) => new(new()
    {
        ["MusicTool:Auth:Mode"] = "Dev", ["MusicTool:Auth:DevRole"] = role, ["MusicTool:Auth:DevUser"] = role.ToLowerInvariant() + "@casio.test"
    }, env: "Development");

    private static string Unique(string what) => $"{what} {Guid.NewGuid().ToString("N")[..6]}";

    /// <summary>Opens a page, then posts a form on it with the page's antiforgery token (like a browser).</summary>
    private static async Task<HttpResponseMessage> PostForm(HttpClient c, string page, string action, Dictionary<string, string> fields)
    {
        var html = await c.GetStringAsync(page);
        fields["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        return await c.PostAsync(action, new FormUrlEncodedContent(fields));
    }

    private static HttpClient NoRedirect(App app) => app.CreateClient(new() { AllowAutoRedirect = false });

    /* ---------- roles (§12: Sales cannot open Places edit / Devices / Logs) ---------- */
    [Theory]
    [InlineData("/admin/sites")]
    [InlineData("/admin/sites/edit?code=SCH-DL-001")]
    [InlineData("/admin/sites/import")]
    [InlineData("/admin/devices")]
    [InlineData("/admin/logs")]
    [InlineData("/admin/summary")]
    [InlineData("/admin/logs?handler=csv")]
    public async Task Sales_cannot_open_admin_only_pages(string path)
    {
        var r = await NoRedirect(_sales).GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/denied", r.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/activate")]
    [InlineData("/admin/sites/edit")]
    public async Task Sales_can_open_home_set_up_and_add_a_place(string path) =>
        Assert.Equal(HttpStatusCode.OK, (await _sales.CreateClient().GetAsync(path)).StatusCode);

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/sites")]
    [InlineData("/admin/sites/edit?code=SCH-DL-001")]
    [InlineData("/admin/sites/import")]
    [InlineData("/admin/devices")]
    [InlineData("/admin/logs")]
    [InlineData("/admin/summary")]
    public async Task Admin_can_open_every_page(string path) =>
        Assert.Equal(HttpStatusCode.OK, (await _admin.CreateClient().GetAsync(path)).StatusCode);

    [Fact]
    public async Task The_menu_shows_only_what_the_role_can_use()
    {
        var sales = await _sales.CreateClient().GetStringAsync("/admin");
        Assert.DoesNotContain("href=\"/admin/devices\"", sales);
        Assert.Contains("➕ Add a place", sales);
        var admin = await _admin.CreateClient().GetStringAsync("/admin");
        Assert.Contains("href=\"/admin/devices\"", admin);
        Assert.Contains("Places to check", admin);
    }

    /* ---------- places ---------- */
    [Fact]
    public async Task Sales_adds_a_place_with_a_made_code_and_goes_back_to_set_up()
    {
        var name = Unique("Green Valley School");
        var r = await PostForm(NoRedirect(_sales), "/admin/sites/edit?from=activate", "/admin/sites/edit?from=activate",
            new() { ["Input.Type"] = "school", ["Input.Name"] = name, ["Input.State"] = "Karnataka", ["Input.City"] = "Mysuru" });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var code = Regex.Match(r.Headers.Location!.OriginalString, "^/admin/activate\\?site=(SCH-KA-\\d{3})$").Groups[1].Value;
        Assert.NotEmpty(code);
        Assert.Equal("needs_review/1/sales@casio.test", await TestDb.One<string>("SELECT CONCAT(status, '/', CAST(active AS int), '/', updated_by) FROM dbo.sites WHERE site_code = @code", new { code }));
        Assert.Equal("10.0.3.25", await TestDb.One<string>("SELECT TOP 1 ip FROM dbo.op_log WHERE [action] = 'site_create' AND [target] = @code", new { code }));
    }

    [Fact]
    public async Task Sales_cannot_change_a_place_even_by_posting()
    {
        var r = await PostForm(NoRedirect(_sales), "/admin/sites/edit", "/admin/sites/edit?code=SCH-DL-001",
            new() { ["Code"] = "SCH-DL-001", ["Input.Type"] = "school", ["Input.Name"] = "Hacked", ["Input.State"] = "Delhi" });
        Assert.Equal("/admin/denied", r.Headers.Location!.OriginalString);
        Assert.Equal("Sample Public School, R.K. Puram", await TestDb.One<string>("SELECT site_name FROM dbo.sites WHERE site_code = 'SCH-DL-001'"));
    }

    [Fact]
    public async Task Admin_edits_and_turns_off_a_place_and_the_log_has_before_and_after()
    {
        var c = NoRedirect(_admin);
        var name = Unique("Music Shop");
        var add = await PostForm(c, "/admin/sites/edit", "/admin/sites/edit", new() { ["Input.Type"] = "dealer", ["Input.Name"] = name, ["Input.State"] = "Goa" });
        Assert.Equal("/admin/sites", add.Headers.Location!.OriginalString);
        var code = await TestDb.One<string>("SELECT site_code FROM dbo.sites WHERE site_name = @name", new { name });
        Assert.Matches("^DLR-GA-\\d{3}$", code);

        var edit = await PostForm(c, "/admin/sites/edit?code=" + code, "/admin/sites/edit?code=" + code,
            new() { ["Code"] = code, ["Input.Type"] = "dealer", ["Input.Name"] = name + " Panaji", ["Input.State"] = "Goa", ["Input.Area"] = "West", ["Input.Active"] = "false" });
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.Equal("0", await TestDb.One<string>("SELECT CAST(active AS varchar) FROM dbo.sites WHERE site_code = @code", new { code }));
        var change = await TestDb.One<string>("SELECT TOP 1 change_detail FROM dbo.op_log WHERE [action] = 'site_update' AND [target] = @code ORDER BY id DESC", new { code });
        Assert.Contains($"name: {name} → {name} Panaji", change);
        Assert.Contains("active: 1 → 0", change);
        Assert.Contains("area:  → West", change);
    }

    [Fact]
    public async Task Wrong_input_says_what_to_do()
    {
        var html = await (await PostForm(_admin.CreateClient(), "/admin/sites/edit", "/admin/sites/edit",
            new() { ["Input.Type"] = "school", ["Input.Name"] = "ab", ["Input.State"] = "Karnataka" })).Content.ReadAsStringAsync();
        Assert.Contains("Type the name of the place (at least 3 letters).", html);
        html = await (await PostForm(_admin.CreateClient(), "/admin/sites/edit", "/admin/sites/edit",
            new() { ["Input.Type"] = "school", ["Input.Name"] = "Good name", ["Input.State"] = "Atlantis" })).Content.ReadAsStringAsync();
        Assert.Contains("Choose the state.", html);
    }

    [Fact]
    public async Task Approve_makes_a_device_request_a_real_place()
    {
        var code = "NEW-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await TestDb.One<int>("INSERT dbo.sites (site_code, site_type, site_name, active, status) VALUES (@code, 'school', N'From a device', 0, 'needs_review'); SELECT 1", new { code });
        var r = await PostForm(NoRedirect(_admin), "/admin/sites", "/admin/sites?handler=approve", new() { ["code"] = code });
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("confirmed/1", await TestDb.One<string>("SELECT CONCAT(status, '/', CAST(active AS int)) FROM dbo.sites WHERE site_code = @code", new { code }));
    }

    [Fact]
    public async Task Places_CSV_cannot_run_formulas_in_Excel()
    {
        var code = "NEW-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await TestDb.One<int>("INSERT dbo.sites (site_code, site_type, site_name, active, status) VALUES (@code, 'school', N'=HYPERLINK(\"x\")', 0, 'needs_review'); SELECT 1", new { code });
        var csv = await _admin.CreateClient().GetStringAsync("/admin/sites?handler=csv&status=needs_review");
        Assert.StartsWith("site_code,site_type,site_name", csv.TrimStart('﻿'));
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);
        Assert.Contains(code, csv);
    }

    [Fact]
    public async Task Import_shows_changes_first_refuses_bad_files_and_then_saves()
    {
        var c = _admin.CreateClient();
        var newCode = "SCH-AS-" + Random.Shared.Next(100, 999);
        var bad = $"site_code,site_type,site_name,city,state,area,active,status\r\n{newCode},school,New Assam School,Guwahati,Assam,,1,confirmed\r\nX!,shop,ab,,Mars,,2,\r\n";
        var page = await Upload(c, bad);
        Assert.Contains("Nothing can be saved while the file has problems.", page);
        Assert.Contains("site_code must be 3–20 letters", page);
        Assert.DoesNotContain("handler=apply", page);

        var name = Unique("Sample High School, Indiranagar");
        var good = $"site_code,site_type,site_name,city,state,area,active,status\r\n{newCode},school,New Assam School,Guwahati,Assam,,1,confirmed\r\nSCH-KA-001,school,\"{name}\",Bengaluru,Karnataka,South,1,confirmed\r\n";
        page = await Upload(c, good);
        Assert.Contains("➕ New place", page);
        Assert.Contains("name: ", page);
        Assert.Equal(0, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.sites WHERE site_code = @newCode", new { newCode }));   // nothing saved yet

        var text = Regex.Match(page, "<textarea name=\"text\" class=\"hidden\">([\\s\\S]*?)</textarea>").Groups[1].Value;
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var r = await c.PostAsync("/admin/sites/import?handler=apply", new FormUrlEncodedContent(new Dictionary<string, string> { ["text"] = text, ["__RequestVerificationToken"] = token }));
        Assert.Contains("Saved: 1 new, 1 changed places.", await r.Content.ReadAsStringAsync());
        Assert.Equal("New Assam School", await TestDb.One<string>("SELECT site_name FROM dbo.sites WHERE site_code = @newCode", new { newCode }));
        Assert.Equal(name, await TestDb.One<string>("SELECT site_name FROM dbo.sites WHERE site_code = 'SCH-KA-001'"));
        // put the sample place back for the other tests
        await TestDb.One<int>("UPDATE dbo.sites SET site_name = N'Sample High School, Indiranagar' WHERE site_code = 'SCH-KA-001'; SELECT 1");
    }

    private static async Task<string> Upload(HttpClient c, string csv)
    {
        var html = await c.GetStringAsync("/admin/sites/import");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "places.csv" } };
        return System.Net.WebUtility.HtmlDecode(await (await c.PostAsync("/admin/sites/import?handler=preview", form)).Content.ReadAsStringAsync());
    }

    /* ---------- devices (§12: turned off → wrong key → Turn on again) ---------- */
    [Fact]
    public async Task A_turned_off_device_gets_wrong_key_and_Turn_on_again_undoes_it()
    {
        var dev = App.NewDeviceId(); var token = await _admin.AddDeviceAsync(dev);
        var c = NoRedirect(_admin);

        var ask = System.Net.WebUtility.HtmlDecode(await c.GetStringAsync("/admin/devices?off=" + dev));
        Assert.Contains($"Turn off {dev} at Sample Public School, R.K. Puram? This device will stop sending data. You can turn it on again later.", ask);

        Assert.Equal(HttpStatusCode.Redirect, (await PostForm(c, "/admin/devices?off=" + dev, "/admin/devices?handler=off", new() { ["id"] = dev })).StatusCode);
        Assert.Equal("wrong key", (await _admin.PostAsync(new { action = "sites", device_id = dev, key = token })).GetProperty("error").GetString());

        Assert.Equal(HttpStatusCode.Redirect, (await PostForm(c, "/admin/devices?status=revoked", "/admin/devices?handler=on", new() { ["id"] = dev })).StatusCode);
        Assert.True((await _admin.PostAsync(new { action = "sites", device_id = dev, key = token })).GetProperty("ok").GetBoolean());

        var log = await TestDb.One<string>("SELECT STRING_AGG(CONCAT([action], ': ', change_detail), ' | ') FROM dbo.op_log WHERE [target] = @dev AND actor_type = 'staff'", new { dev });
        Assert.Contains("device_revoke: status: active → revoked", log);
        Assert.Contains("device_restore: status: revoked → active", log);
    }

    /* ---------- logs and totals ---------- */
    [Fact]
    public async Task Logs_can_be_searched_and_downloaded_and_the_download_is_logged()
    {
        var dev = App.NewDeviceId(); var token = await _admin.AddDeviceAsync(dev);
        await _admin.PostAsync(new { action = "pin", device_id = dev, key = token, pin = "0000" });
        var c = _admin.CreateClient();
        var page = await c.GetStringAsync($"/admin/logs?who={dev}&res=failed");
        Assert.Contains("wrong pin (1)", page);
        Assert.DoesNotContain("0000", Regex.Replace(page, "\\d{4}-\\d{2}-\\d{2}|\\b\\d{2}:\\d{2}:\\d{2}\\b", ""));   // the PIN itself is never shown

        var csv = await c.GetStringAsync($"/admin/logs?handler=csv&who={dev}");
        Assert.StartsWith("id,ts_utc,ts_local,actor_type,actor_id", csv.TrimStart('﻿'));
        Assert.Contains(dev, csv);
        Assert.Equal(1, await TestDb.One<int>("SELECT COUNT(*) FROM dbo.op_log WHERE [action] = 'export_csv' AND [target] = 'logs' AND change_detail LIKE '%' + @dev + '%'", new { dev }));
    }

    [Fact]
    public async Task Totals_CSV_has_the_place_details()
    {
        var dev = App.NewDeviceId(); var token = await _admin.AddDeviceAsync(dev, site: "DLR-WB-001");
        var row = new Dictionary<string, object?>
        {
            ["date"] = _admin.TodayIndia(), ["device_id"] = dev, ["site_code"] = "DLR-WB-001", ["game"] = "piano", ["level"] = "advanced", ["song"] = "fur-elise",
            ["time_band"] = "16-18", ["plays"] = 7, ["clears"] = 3, ["avg_score"] = 1200, ["max_score"] = 2100, ["avg_accuracy"] = 0.75, ["app_version"] = "2027.01.1"
        };
        Assert.True((await _admin.PostAsync(new { action = "summary", device_id = dev, key = token, rows = new[] { row } })).GetProperty("ok").GetBoolean());
        var csv = await _admin.CreateClient().GetStringAsync("/admin/summary?handler=csv&type=dealer");
        Assert.StartsWith("date,device_id,site_code,site_type,site_name", csv.TrimStart('﻿'));
        var line = csv.Split("\r\n").Single(l => l.Contains(dev));
        Assert.Contains($"\"{_admin.TodayIndia()}\",\"{dev}\",\"DLR-WB-001\",\"dealer\",\"Sample Music Centre, Park Street\",\"Kolkata\",\"West Bengal\"", line);
        Assert.Contains(",7,3,1200,2100,0.75,", line);
    }

    [Fact]
    public async Task Power_BI_can_read_the_view() =>
        Assert.True(await TestDb.One<int>("SELECT COUNT(*) FROM dbo.v_summary") >= 0);
}

public class CsvTests
{
    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+91 98", "\"'+91 98\"")]
    [InlineData("-x", "\"'-x\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("Say \"hi\"", "\"Say \"\"hi\"\"\"")]
    [InlineData("a,b", "\"a,b\"")]
    public void Text_cells_are_quoted_and_formulas_are_made_harmless(string v, string want) => Assert.Equal(want, Csv.Cell(v));

    [Fact]
    public void Numbers_stay_numbers() => Assert.Equal("0.75", Csv.Cell(0.75m));

    [Fact]
    public void Parse_reads_quotes_commas_and_new_lines()
    {
        var rows = Csv.Parse("﻿a,b,c\r\n\"x, y\",\"say \"\"hi\"\"\",\"line1\nline2\"\r\n\r\n1,,3");
        Assert.Equal(3, rows.Count);
        Assert.Equal(["a", "b", "c"], rows[0]);
        Assert.Equal(["x, y", "say \"hi\"", "line1\nline2"], rows[1]);
        Assert.Equal(["1", "", "3"], rows[2]);
    }
}
