using Microsoft.AspNetCore.Authorization;
using MusicTool.Server.Admin;
using MusicTool.Server.Data;
using MusicTool.Server.Security;

namespace MusicTool.Server.Pages.Admin;

[Authorize(Policy = AdminAuth.SalesPolicy)]
public sealed class HomeModel(AdminQueries q, OpLog log) : AdminPage(log)
{
    protected override string Place => "Admin/Home";
    public HomeNumbers N { get; private set; } = new(0, 0, 0, 0);
    public DateOnly Today { get; private set; }

    public async Task OnGetAsync()
    {
        Today = TodayIndia;
        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(Today.ToDateTime(TimeOnly.MinValue), Zone);
        N = await q.HomeAsync(Today, dayStartUtc);
        await LogAsync("view", "success");
    }
}
