using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin;

/// <summary>Logs (Admin): search by date, action, result, who; 200 per page; CSV of every matching row (§3-4, §6-2).</summary>
[Authorize(Policy = AdminAuth.AdminPolicy)]
public sealed class LogsModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    public const int PageSize = 200, MaxCsvRows = 100_000, MaxDays = 400;
    protected override string Place => "Admin/Logs";
    [BindProperty(SupportsGet = true, Name = "from")] public DateOnly? FromIn { get; set; }
    [BindProperty(SupportsGet = true, Name = "to")] public DateOnly? ToIn { get; set; }
    [BindProperty(SupportsGet = true)] public string? Act { get; set; }
    [BindProperty(SupportsGet = true)] public string? Res { get; set; }
    [BindProperty(SupportsGet = true)] public string? Who { get; set; }
    [BindProperty(SupportsGet = true)] public int Pg { get; set; } = 1;
    public DateOnly From { get; private set; }
    public DateOnly To { get; private set; }
    public IReadOnlyList<LogRow> List { get; private set; } = [];
    public IReadOnlyList<string> Actions { get; private set; } = [];
    public bool More { get; private set; }

    public async Task OnGetAsync()
    {
        var f = Filter();
        Pg = Math.Max(1, Pg);
        var rows = await q.LogsAsync(f, (Pg - 1) * PageSize, PageSize + 1);
        More = rows.Count > PageSize;
        List = rows.Take(PageSize).ToList();
        Actions = await q.LogActionsAsync();
        await LogAsync("view", "success", change: Describe(f));
    }

    public async Task<IActionResult> OnGetCsvAsync()
    {
        var f = Filter();
        var rows = await q.LogsAsync(f, 0, MaxCsvRows);
        await LogAsync("export_csv", "success", "logs", $"{rows.Count} rows; {Describe(f)}");
        return CsvFile($"musictool_log_{From:yyyyMMdd}-{To:yyyyMMdd}.csv", Csv.File(
            ["id", "ts_utc", "ts_local", "actor_type", "actor_id", "actor_role", "ip", "client", "place", "action", "target", "change_detail", "result", "error", "ms"],
            rows.Select(l => new object?[] { l.id, l.ts_utc, l.ts_local, l.actor_type, l.actor_id, l.actor_role, l.ip, l.client, l.place, l.action, l.target, l.change_detail, l.result, l.error, l.ms })));
    }

    public string Link(int? page = null, string? handler = null)
    {
        var qs = new Dictionary<string, string?> { ["from"] = From.ToString("yyyy-MM-dd"), ["to"] = To.ToString("yyyy-MM-dd"), ["act"] = Act, ["res"] = Res, ["who"] = Who };
        if (page is { } p) qs["pg"] = p.ToString();
        if (handler is not null) qs["handler"] = handler;
        return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/admin/logs", qs.Where(x => !string.IsNullOrEmpty(x.Value)));
    }

    private AdminQueries.LogFilter Filter()
    {
        To = ToIn ?? TodayIndia;
        From = FromIn ?? To.AddDays(-6);
        if (From > To) (From, To) = (To, From);
        if (To.DayNumber - From.DayNumber > MaxDays) From = To.AddDays(-MaxDays);
        return new AdminQueries.LogFilter(From, To, Act, Res, Who);
    }

    private static string Describe(AdminQueries.LogFilter f) => $"{f.From:yyyy-MM-dd}..{f.To:yyyy-MM-dd} {f.Action} {f.Result} {f.Who}".TrimEnd();
}
