using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin;

[Authorize(Policy = AdminAuth.AdminPolicy)]
public sealed class SitesModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    protected override string Place => "Admin/Places";
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string? State { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? Active { get; set; }
    public IReadOnlyList<SiteFull> List { get; private set; } = [];

    public async Task OnGetAsync()
    {
        List = await q.SitesAsync(Type, State, Status, Active);
        await LogAsync("view", "success", change: $"{List.Count} places");
    }

    public async Task<IActionResult> OnGetCsvAsync()
    {
        var list = await q.SitesAsync(Type, State, Status, Active);
        await LogAsync("export_csv", "success", "places", $"{list.Count} rows");
        // the same columns as the import (extra columns are ignored there): export → change in Excel → import
        return CsvFile($"places_{TodayIndia:yyyyMMdd}.csv", Csv.File(
            ["site_code", "site_type", "site_name", "city", "state", "area", "active", "status", "devices", "updated_utc", "updated_by"],
            list.Select(s => new object?[] { s.site_code, s.site_type, s.site_name, s.city, s.state, s.area, s.active, s.status, s.devices, s.updated_utc, s.updated_by })));
    }

    public async Task<IActionResult> OnPostApproveAsync(string code)
    {
        var s = await q.SiteAsync(code);
        if (s is null) { await LogAsync("site_approve", "failed", code, error: "no such place"); return NotFound(); }
        await q.UpdateSiteAsync(s with { status = "confirmed", active = true }, AdminAuth.Account(User));
        await LogAsync("site_approve", "success", code, $"status: {s.status} → confirmed; active: {(s.active ? 1 : 0)} → 1");
        Flash = $"✅ {s.site_name} is approved and shown in the lists.";
        return RedirectToPage(new { Type, State, Status, Active });
    }
}
