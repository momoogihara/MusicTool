using Microsoft.Extensions.DependencyInjection;
using MusicTool.Server.Services;
using Xunit;

namespace MusicTool.Server.Tests;

/// <summary>Daily clean-up (SPEC_server.md §8). Each test marks its own rows, so other tests' rows do not matter.</summary>
[Collection("db")]
public sealed class RetentionTests
{
    private static App Make(int opLogDays = 365, int summaryDays = 0) => new(new()
    {
        ["MusicTool:Retention:OpLogDays"] = opLogDays.ToString(), ["MusicTool:Retention:SummaryDays"] = summaryDays.ToString()
    });

    private static string Marker() => "ret-" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>n op_log rows with this marker, "days" days before the app's clock.</summary>
    private static Task AddLogs(App app, string marker, int days, int n = 1) => TestDb.One<int>(
        """
        INSERT dbo.op_log (ts_utc, ts_local, actor_type, actor_id, actor_role, place, [action], result)
        SELECT TOP (@n) @ts, @ts, 'system', @marker, 'system', 'test', 'test', 'success'
        FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        SELECT 1
        """, new { n, marker, ts = app.Clock.GetUtcNow().UtcDateTime.AddDays(-days) });

    private static Task<int> Logs(string marker) => TestDb.One<int>("SELECT COUNT(*) FROM dbo.op_log WHERE actor_id = @marker", new { marker });

    private static Task AddSummary(string device, DateOnly date) => TestDb.One<int>(
        """
        INSERT dbo.daily_summary ([date], device_id, site_code, game, [level], song, time_band, plays, clears, avg_score, max_score, app_version, sent_utc)
        VALUES (@date, @device, 'SCH-DL-001', 'peekaboo', 'beginner', '', '10-12', 3, 1, 100, 200, 'test', SYSUTCDATETIME());
        SELECT 1
        """, new { device, date = date.ToDateTime(TimeOnly.MinValue) });

    private static Task<int> Summaries(string device) => TestDb.One<int>("SELECT COUNT(*) FROM dbo.daily_summary WHERE device_id = @device", new { device });

    private static Task<string> LastRun() => TestDb.One<string>(
        "SELECT TOP 1 CONCAT(actor_type, '|', actor_role, '|', result, '|', change_detail, '|', ISNULL(ip, '-')) FROM dbo.op_log WHERE [action] = 'retention' ORDER BY id DESC");

    [Fact]
    public async Task Logs_older_than_365_days_go_and_newer_ones_stay_and_the_run_is_logged()
    {
        using var app = Make();
        string old = Marker(), recent = Marker();
        await AddLogs(app, old, days: 366, n: 3);
        await AddLogs(app, recent, days: 364, n: 2);

        var (logs, _) = await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();

        Assert.Equal(0, await Logs(old));
        Assert.Equal(2, await Logs(recent));
        Assert.True(logs >= 3);
        var run = await LastRun();
        Assert.StartsWith("system|system|success|op_log: ", run);
        Assert.Contains("deleted (older than 365 days); daily_summary: kept (SummaryDays = 0)", run);
        Assert.EndsWith("|-", run);   // a system row has no IP
    }

    [Fact]
    public async Task Totals_are_never_deleted_with_the_default_setting()
    {
        using var app = Make();
        var device = App.NewDeviceId();
        await AddSummary(device, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-5));
        await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();
        Assert.Equal(1, await Summaries(device));
    }

    [Fact]
    public async Task Totals_are_deleted_only_when_SummaryDays_is_set()
    {
        using var app = Make(summaryDays: 30);
        var device = App.NewDeviceId();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await AddSummary(device, today.AddDays(-40));
        await AddSummary(device, today.AddDays(-5));
        var (_, sums) = await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();
        Assert.Equal(1, await Summaries(device));
        Assert.True(sums >= 1);
        Assert.Contains("daily_summary: ", await LastRun());
    }

    [Fact]
    public async Task OpLogDays_0_keeps_every_log()
    {
        using var app = Make(opLogDays: 0);
        var old = Marker();
        await AddLogs(app, old, days: 2000);
        await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();
        Assert.Equal(1, await Logs(old));
        Assert.Contains("op_log: kept (OpLogDays = 0)", await LastRun());
        await TestDb.One<int>("DELETE dbo.op_log WHERE actor_id = @old; SELECT 1", new { old });   // tidy up for the other tests
    }

    [Fact]
    public async Task More_rows_than_one_batch_are_all_deleted()
    {
        using var app = Make();
        var old = Marker();
        await AddLogs(app, old, days: 500, n: RetentionService.Batch + 7);
        await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();
        Assert.Equal(0, await Logs(old));
    }

    [Fact]
    public async Task A_failed_run_does_not_stop_the_server()
    {
        using var app = new App(new() { ["ConnectionStrings:MusicTool"] = TestDb.Conn("MusicTool_NoSuchDb") + ";Connect Timeout=3" });
        var result = await app.Services.GetRequiredService<RetentionService>().RunOnceAsync();   // must not throw
        Assert.Equal((0, 0), result);
    }
}
