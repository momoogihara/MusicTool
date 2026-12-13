using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;
using QRCoder;

namespace MusicTool.Server.Pages.Admin;

/// <summary>
/// "Set up a device" (SPEC_server.md §5-1, §6-2): Sales or Admin choose a place → a signed, 24-hour, one-device QR.
/// The code is NOT saved anywhere (S12); op_log keeps who made a QR for which place, with 8 characters of its nonce.
/// </summary>
[Authorize(Policy = AdminAuth.SalesPolicy)]
public sealed class ActivateModel(SiteStore sites, ActivationCode codes, OpLog log, MusicToolOptions opts, TimeProvider clock, TimeZoneInfo zone) : AdminPage(log)
{
    protected override string Place => "Admin/Activate";
    public IReadOnlyList<SiteInfo> Sites { get; private set; } = [];
    [BindProperty] public string? SiteCode { get; set; }
    [BindProperty(SupportsGet = true, Name = "site")] public string? Preselect { get; set; }   // after "Add a new place"
    public string? Error { get; private set; }
    public Result? Made { get; private set; }
    public int Hours => opts.ActivationCodeHours;

    public sealed record Result(SiteInfo Site, string Url, string QrPng, string Until, string WhatsApp);

    public async Task OnGetAsync()
    {
        Sites = await sites.ActiveAsync();
        SiteCode = Preselect;
        await LogAsync("view", "success", change: Sites.Count + " places listed");
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Sites = await sites.ActiveAsync();
        var site = Sites.FirstOrDefault(x => x.site_code == SiteCode);   // only active places can get a QR
        if (site is null)
        {
            Error = "Choose the place from the list.";
            await LogAsync("activate_qr", "failed", SiteCode, error: "no place or place not active");
            return Page();
        }

        var (code, p) = codes.Create(site.site_code, AdminAuth.Account(User), clock.GetUtcNow(), TimeSpan.FromHours(Hours));
        var baseUrl = string.IsNullOrWhiteSpace(opts.PublicBaseUrl) ? $"{Request.Scheme}://{Request.Host}" : opts.PublicBaseUrl.TrimEnd('/');
        var url = baseUrl + "/index.html#activate=" + code;   // "#…" is never sent to a server or kept in its logs
        var png = Convert.ToBase64String(PngByteQRCodeHelper.GetQRCode(url, QRCodeGenerator.ECCLevel.M, 8));
        var until = TimeZoneInfo.ConvertTime(p.Expires, zone).ToString("d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture) + " (India time)";
        var wa = "https://wa.me/?text=" + Uri.EscapeDataString($"CASIO Game Zone set-up for {site.site_name}. Open this link on the device (works once, until {until}):\n{url}");
        Made = new Result(site, url, png, until, wa);

        await LogAsync("activate_qr", "success", site.site_code, $"QR {p.NonceForLog} made, works until {p.Expires:yyyy-MM-dd HH:mm}Z");   // never the whole code
        // the page shows a live code: do not let a browser or proxy keep a copy
        Response.Headers.CacheControl = "no-store";
        return Page();
    }

}
