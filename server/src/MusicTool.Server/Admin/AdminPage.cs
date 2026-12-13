using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Admin;

/// <summary>
/// Base for every admin page: one-line operation log with who (account + role), from where (IP + browser),
/// which page, what, result and time taken (§7). A failed log write never stops the page (OpLog catches it).
/// </summary>
public abstract class AdminPage(OpLog log) : PageModel
{
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
    protected abstract string Place { get; }

    public bool IsAdmin => User.IsInRole(AdminAuth.AdminRole);
    [TempData] public string? Flash { get; set; }

    protected Task LogAsync(string action, string result, string? target = null, string? change = null, string? error = null) =>
        log.WriteAsync(new OpEntry("staff", AdminAuth.Account(User), AdminAuth.Role(User), Place, action, result)
        {
            Ip = HttpContext.Connection.RemoteIpAddress?.ToString(),
            Client = Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null,
            Target = target, Change = change, Error = error, Ms = (int)_sw.ElapsedMilliseconds
        });

    protected FileContentResult CsvFile(string name, byte[] bytes) => File(bytes, "text/csv; charset=utf-8", name);

    /// <summary>UTC from the DB → India time for the screen.</summary>
    public string Local(DateTime? utc) => utc is { } u
        ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(u, DateTimeKind.Utc), Zone).ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : "—";
    protected TimeZoneInfo Zone => HttpContext.RequestServices.GetRequiredService<TimeZoneInfo>();
    protected DateTime NowUtc => HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
    protected DateOnly TodayIndia => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(NowUtc, Zone));
}
