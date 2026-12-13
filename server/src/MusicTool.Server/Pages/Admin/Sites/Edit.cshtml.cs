using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin.Sites;

/// <summary>
/// Add (Sales or Admin) / edit (Admin only) a place. The code is made from type + state (SCH-KA-002), never typed:
/// a phone user cannot make a wrong code. Sales adds → "To check" (needs_review) but ON, so the device can be set up now.
/// </summary>
[Authorize(Policy = AdminAuth.SalesPolicy)]
public sealed class EditModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    protected override string Place => "Admin/Places/Edit";
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }
    [BindProperty(SupportsGet = true)] public string? From { get; set; }
    [BindProperty] public Form Input { get; set; } = new();
    public string? Error { get; private set; }
    public bool IsNew => string.IsNullOrEmpty(Code);

    public sealed class Form
    {
        public string? Type { get; set; }
        public string? Name { get; set; }
        public string? State { get; set; }
        public string? City { get; set; }
        public string? Area { get; set; }
        public bool Active { get; set; } = true;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (IsNew) return Page();
        if (!IsAdmin) return Forbid();   // Sales may add, not change
        var s = await q.SiteAsync(Code!);
        if (s is null) return NotFound();
        Input = new Form { Type = s.site_type, Name = s.site_name, State = s.state, City = s.city, Area = s.area, Active = s.active };
        await LogAsync("view", "success", Code);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!IsNew && !IsAdmin) return Forbid();
        var who = AdminAuth.Account(User);
        var name = Clean(Input.Name, 120);
        var city = Clean(Input.City, 80);
        Error = !India.TypePrefix.ContainsKey(Input.Type ?? "") ? "Choose the type of place."
              : name.Length < 3 ? "Type the name of the place (at least 3 letters)."
              : !India.IsState(Input.State) ? "Choose the state."
              : !string.IsNullOrEmpty(Input.Area) && !India.Areas.Contains(Input.Area) ? "Choose the area from the list."
              : null;
        if (Error is not null) { await LogAsync(IsNew ? "site_create" : "site_update", "failed", Code, error: Error); return Page(); }

        if (IsNew)
        {
            var status = IsAdmin ? "confirmed" : "needs_review";
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var code = await q.NextSiteCodeAsync(India.TypePrefix[Input.Type!], India.StateCode(Input.State)!);
                var site = new SiteFull(code, Input.Type!, name, Nul(city), Input.State, Nul(Input.Area), true, status, default, who, 0);
                if (!await q.InsertSiteAsync(site, who)) continue;   // two people added the same kind of place at once → next number
                await LogAsync("site_create", "success", code, $"new place: {Input.Type} / {name} / {city} / {Input.State} ({status})");
                if (From == "activate" || !IsAdmin)
                {
                    Flash = IsAdmin ? "✅ Place added. You can set up the device now."
                                    : "✅ Place added. CASIO will check the details later. You can set up the device now.";
                    return Redirect("/admin/activate?site=" + Uri.EscapeDataString(code));
                }
                Flash = $"✅ {name} added ({code}).";
                return RedirectToPage("/Admin/Sites");
            }
            Error = "Could not save. Please try again.";
            await LogAsync("site_create", "failed", error: "no free code after 5 tries");
            return Page();
        }

        var old = await q.SiteAsync(Code!);
        if (old is null) return NotFound();
        var now = old with { site_type = Input.Type!, site_name = name, city = Nul(city), state = Input.State, area = Nul(Input.Area), active = Input.Active };
        var change = Diff(old, now);
        if (change.Length == 0) { Flash = "Nothing was changed."; return RedirectToPage("/Admin/Sites"); }
        await q.UpdateSiteAsync(now, who);
        await LogAsync("site_update", "success", Code, change);   // before → after
        Flash = $"✅ {name} saved.";
        return RedirectToPage("/Admin/Sites");
    }

    /// <summary>"name: A → B; active: 1 → 0" for op_log.</summary>
    internal static string Diff(SiteFull a, SiteFull b)
    {
        var parts = new List<string>();
        void D(string n, object? x, object? y) { if (!Equals(x ?? "", y ?? "")) parts.Add($"{n}: {x} → {y}"); }
        D("type", a.site_type, b.site_type); D("name", a.site_name, b.site_name); D("city", a.city, b.city);
        D("state", a.state, b.state); D("area", a.area, b.area); D("active", a.active ? 1 : 0, b.active ? 1 : 0); D("status", a.status, b.status);
        return string.Join("; ", parts);
    }

    private static string Clean(string? s, int max)
    {
        var t = string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length > max ? t[..max] : t;
    }
    private static string? Nul(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
