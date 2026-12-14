using Dapper;
using MusicTool.Server.Data;

namespace MusicTool.Server.Services;

/// <summary>
/// Deletes old data once a day (SPEC_server.md §8):
///   op_log        older than Retention:OpLogDays (365)   — 0 or less = keep
///   daily_summary older than Retention:SummaryDays (0)   — 0 = keep (no personal data)
/// Every run writes one "system" row to op_log with the numbers, also when it fails.
/// Deleting is safe to run again, so a run after each server restart does no harm.
/// </summary>
public sealed class RetentionService(Db db, OpLog log, MusicToolOptions opts, TimeProvider clock, TimeZoneInfo zone,
    ILogger<RetentionService> errors) : BackgroundService
{
    /// <summary>Small batches, so the games and admin pages never wait long for a lock.</summary>
    internal const int Batch = 5000;
    private static readonly TimeSpan FirstRun = TimeSpan.FromMinutes(2), Every = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(FirstRun, stop);   // let the server start first
            using var timer = new PeriodicTimer(Every);
            do await RunOnceAsync(stop);
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }   // server is stopping
    }

    /// <summary>One cleaning run. Public for the tests and for a manual run.</summary>
    public async Task<(int OpLog, int Summary)> RunOnceAsync(CancellationToken stop = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = opts.Retention;
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        int logs = 0, sums = 0;
        try
        {
            await using var c = await db.OpenAsync();
            if (r.OpLogDays > 0)
                logs = await DeleteAsync(c, "DELETE TOP (@Batch) FROM dbo.op_log WHERE ts_utc < @before", new { Batch, before = nowUtc.AddDays(-r.OpLogDays) }, stop);
            if (r.SummaryDays > 0)
            {
                // daily_summary.date is an India date → compare with today's India date
                var todayIndia = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
                sums = await DeleteAsync(c, "DELETE TOP (@Batch) FROM dbo.daily_summary WHERE [date] < @before",
                    new { Batch, before = todayIndia.AddDays(-r.SummaryDays).ToDateTime(TimeOnly.MinValue) }, stop);
            }
            await log.WriteAsync(Entry("success") with { Change = Describe(logs, sums), Ms = (int)sw.ElapsedMilliseconds });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // never stops the server; tomorrow's run tries again
            errors.LogError(ex, "Retention run failed");
            await log.WriteAsync(Entry("failed") with { Change = Describe(logs, sums), Error = ex.GetType().Name + ": " + ex.Message, Ms = (int)sw.ElapsedMilliseconds });
        }
        return (logs, sums);
    }

    private static async Task<int> DeleteAsync(System.Data.Common.DbConnection c, string sql, object p, CancellationToken stop)
    {
        int total = 0, n;
        do
        {
            n = await c.ExecuteAsync(new CommandDefinition(sql, p, cancellationToken: stop));
            total += n;
        } while (n == Batch);
        return total;
    }

    private string Describe(int logs, int sums)
    {
        var r = opts.Retention;
        return (r.OpLogDays > 0 ? $"op_log: {logs} deleted (older than {r.OpLogDays} days)" : "op_log: kept (OpLogDays = 0)")
             + "; " + (r.SummaryDays > 0 ? $"daily_summary: {sums} deleted (older than {r.SummaryDays} days)" : "daily_summary: kept (SummaryDays = 0)");
    }

    private static OpEntry Entry(string result) => new("system", "retention", "system", "RetentionService", "retention", result);
}
