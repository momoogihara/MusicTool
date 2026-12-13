using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin;

/// <summary>Totals (Admin): v_summary for a date range as CSV — for people who do not use Power BI (§6-2).</summary>
[Authorize(Policy = AdminAuth.AdminPolicy)]
public sealed class SummaryModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    public const int MaxDays = 400;
    protected override string Place => "Admin/Totals";
    [BindProperty(SupportsGet = true, Name = "from")] public DateOnly? FromIn { get; set; }
    [BindProperty(SupportsGet = true, Name = "to")] public DateOnly? ToIn { get; set; }
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    public DateOnly From { get; private set; }
    public DateOnly To { get; private set; }
    public int Plays { get; private set; }
    public int Places { get; private set; }
    public int Devices { get; private set; }
    public int Rows { get; private set; }

    private static readonly string[] Cols = ["date", "device_id", "site_code", "site_type", "site_name", "city", "state", "area", "game", "level", "song",
        "time_band", "plays", "clears", "avg_score", "max_score", "avg_accuracy", "app_version", "sent_utc", "received_utc"];

    public async Task OnGetAsync()
    {
        Range();
        var rows = await q.SummaryAsync(From, To, Type);
        Rows = rows.Count;
        Plays = rows.Sum(r => (int)r.plays);
        Places = rows.Select(r => (string)r.site_code).Distinct().Count();
        Devices = rows.Select(r => (string)r.device_id).Distinct().Count();
        await LogAsync("view", "success", change: $"{From:yyyy-MM-dd}..{To:yyyy-MM-dd} {Type}".TrimEnd());
    }

    public async Task<IActionResult> OnGetCsvAsync()
    {
        Range();
        var rows = await q.SummaryAsync(From, To, Type);
        await LogAsync("export_csv", "success", "totals", $"{rows.Count} rows; {From:yyyy-MM-dd}..{To:yyyy-MM-dd} {Type}".TrimEnd());
        return CsvFile($"musictool_totals_{From:yyyyMMdd}-{To:yyyyMMdd}.csv", Csv.File(Cols,
            rows.Select(r => (IDictionary<string, object?>)r).Select(d => Cols.Select(c => d[c] is DateTime dt && c == "date" ? DateOnly.FromDateTime(dt) : d[c]))));
    }

    private void Range()
    {
        To = ToIn ?? TodayIndia;
        From = FromIn ?? To.AddDays(-29);
        if (From > To) (From, To) = (To, From);
        if (To.DayNumber - From.DayNumber > MaxDays) From = To.AddDays(-MaxDays);
    }
}
