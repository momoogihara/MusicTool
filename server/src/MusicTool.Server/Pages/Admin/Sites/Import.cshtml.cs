using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin.Sites;

/// <summary>
/// Places CSV import in 2 steps (UI rule: see before overwrite): 1) check → what is new / changed / wrong;
/// 2) save — only when the file has no problems. The file is checked again on save (nothing is trusted from step 1).
/// </summary>
[Authorize(Policy = AdminAuth.AdminPolicy)]
[RequestFormLimits(MultipartBodyLengthLimit = MaxBytes + 64 * 1024, ValueLengthLimit = MaxBytes + 64 * 1024)]
public sealed partial class ImportModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    public const int MaxBytes = 1024 * 1024, MaxRows = 2000;
    protected override string Place => "Admin/Places/Import";
    public string? Error { get; private set; }
    public List<Row>? Rows { get; private set; }
    public string Text { get; private set; } = "";
    public int Count(string kind) => Rows?.Count(r => r.Kind == kind) ?? 0;

    public sealed record Row(int Line, string Code, string Name, string Kind, string Note, SiteFull? Site);

    public void OnGet() { }

    public async Task<IActionResult> OnPostPreviewAsync(IFormFile? file)
    {
        if (file is null || file.Length == 0) { Error = "Choose a CSV file."; return Page(); }
        if (file.Length > MaxBytes) { Error = "The file is too big (max 1 MB)."; return Page(); }
        using var r = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        Text = await r.ReadToEndAsync();
        (Rows, Error) = await CheckAsync(Text);
        await LogAsync("import_check", Error is null ? "success" : "failed", "places",
            Rows is null ? null : $"{Count("new")} new, {Count("change")} changed, {Count("error")} problems", Error);
        return Page();
    }

    public async Task<IActionResult> OnPostApplyAsync(string? text)
    {
        Text = text ?? "";
        (Rows, Error) = await CheckAsync(Text);
        if (Error is not null || Count("error") > 0) { Rows = null; Error ??= "The file has problems. Check it again."; return Page(); }
        var who = AdminAuth.Account(User);
        int added = 0, changed = 0;
        foreach (var row in Rows!)
        {
            if (row.Kind == "new" && await q.InsertSiteAsync(row.Site!, who))
            { added++; await LogAsync("site_create", "success", row.Code, "import: new place"); }
            else if (row.Kind == "change")
            { await q.UpdateSiteAsync(row.Site!, who); changed++; await LogAsync("site_update", "success", row.Code, "import: " + row.Note); }   // before → after
        }
        await LogAsync("import_csv", "success", "places", $"{added} new, {changed} changed");
        Flash = $"✅ Saved: {added} new, {changed} changed places.";
        return RedirectToPage("/Admin/Sites");
    }

    private async Task<(List<Row>?, string?)> CheckAsync(string text)
    {
        var all = Csv.Parse(text);
        if (all.Count < 2) return (null, "The file has no rows.");
        if (all.Count - 1 > MaxRows) return (null, $"Too many rows (max {MaxRows}).");
        var head = all[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(string n) => head.IndexOf(n);
        if (Col("site_code") < 0 || Col("site_type") < 0 || Col("site_name") < 0)
            return (null, "The first line must have the column names site_code, site_type and site_name (download ⬇ CSV to see the format).");

        var existing = await q.SitesByCodeAsync(all.Skip(1).Select(r => Get(r, Col("site_code"))).Where(c => c.Length > 0));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<Row>();
        for (var i = 1; i < all.Count; i++)
        {
            var r = all[i];
            string V(string n) => Get(r, Col(n));
            var code = V("site_code"); var type = V("site_type").ToLowerInvariant(); var name = V("site_name");
            var city = V("city"); var state = V("state"); var area = V("area");
            var activeTxt = V("active").ToLowerInvariant(); var status = V("status").ToLowerInvariant();
            existing.TryGetValue(code, out var old);

            var bad = !CodeRx().IsMatch(code) ? "site_code must be 3–20 letters, numbers or -"
                : !seen.Add(code) ? "the same site_code is twice in the file"
                : !India.TypePrefix.ContainsKey(type) ? "site_type must be school, dealer or event"
                : name.Length is < 3 or > 120 ? "site_name must be 3–120 characters"
                : city.Length > 80 ? "city is too long (max 80)"
                : state.Length > 0 && !India.IsState(state) ? $"state “{state}” is not one of the 36 states / UTs"
                : area.Length > 0 && !India.Areas.Contains(area) ? "area must be North, South, East, West, Central or North East"
                : activeTxt.Length > 0 && activeTxt is not ("1" or "0" or "true" or "false") ? "active must be 1 or 0"
                : status.Length > 0 && status is not ("confirmed" or "needs_review") ? "status must be confirmed or needs_review"
                : null;
            if (bad is not null) { rows.Add(new Row(i + 1, code, name, "error", bad, null)); continue; }

            var active = activeTxt.Length == 0 ? old?.active ?? true : activeTxt is "1" or "true";
            var site = new SiteFull(code, type, name, Nul(city), Nul(state), Nul(area), active,
                status.Length > 0 ? status : old?.status ?? "confirmed", default, null, 0);
            if (old is null) rows.Add(new Row(i + 1, code, name, "new", "", site));
            else
            {
                var diff = EditModel.Diff(old, site);
                rows.Add(new Row(i + 1, code, name, diff.Length == 0 ? "same" : "change", diff, site));
            }
        }
        return (rows, null);
    }

    // a cell exported by us may start with ' (CSV-injection guard) → removed again here
    private static string Get(string[] r, int i)
    {
        var v = i >= 0 && i < r.Length ? r[i].Trim() : "";
        return v.Length > 1 && v[0] == '\'' && "=+-@".Contains(v[1]) ? v[1..] : v;
    }
    private static string? Nul(string s) => s.Length == 0 ? null : s;
    [GeneratedRegex("^[A-Za-z0-9-]{3,20}$")] private static partial Regex CodeRx();
}
