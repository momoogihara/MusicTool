using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin;

/// <summary>
/// Devices (Admin): Turn off (asked first on its own page, works without JavaScript) / Turn on again (= Undo).
/// A turned-off device gets "wrong key" from /api (§12) and keeps its unsent data until it is turned on again.
/// </summary>
[Authorize(Policy = AdminAuth.AdminPolicy)]
public sealed class DevicesModel(AdminQueries q, SiteStore sites, OpLog log) : AdminPage(log)
{
    protected override string Place => "Admin/Devices";
    [BindProperty(SupportsGet = true)] public string? Site { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? Off { get; set; }
    public IReadOnlyList<DeviceFull> List { get; private set; } = [];
    public IReadOnlyList<SiteInfo> Places { get; private set; } = [];
    public DeviceFull? Ask { get; private set; }
    public DateTime Now => NowUtc;

    public async Task OnGetAsync()
    {
        if (!string.IsNullOrEmpty(Off))
        {
            Ask = (await q.DevicesAsync(null, "active")).FirstOrDefault(d => d.device_id == Off);
            if (Ask is not null) return;
        }
        Places = await sites.ActiveAsync();
        List = await q.DevicesAsync(Site, Status);
        await LogAsync("view", "success", change: $"{List.Count} devices");
    }

    public Task<IActionResult> OnPostOffAsync(string id) => SetAsync(id, false);
    public Task<IActionResult> OnPostOnAsync(string id) => SetAsync(id, true);

    private async Task<IActionResult> SetAsync(string id, bool on)
    {
        var action = on ? "device_restore" : "device_revoke";
        var before = await q.SetDeviceStatusAsync(id, on, AdminAuth.Account(User));
        if (before is null) { await LogAsync(action, "failed", id, error: "no such device"); return NotFound(); }
        await LogAsync(action, "success", id, $"status: {before} → {(on ? "active" : "revoked")}");
        Flash = on ? $"✅ {id} is on again. It can send data now." : $"✅ {id} is turned off. To undo, press ↩ Turn on again.";
        return RedirectToPage();
    }
}
