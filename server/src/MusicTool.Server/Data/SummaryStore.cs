using Dapper;
using MusicTool.Server.Api;

namespace MusicTool.Server.Data;

public sealed class SummaryStore(Db db)
{
    /// <summary>
    /// Saves all rows in ONE transaction: same key → overwritten (never doubled), new key → added.
    /// HOLDLOCK: two sends of the same day at the same moment cannot both "add" the same key.
    /// </summary>
    public async Task<(int Added, int Updated)> SaveAsync(IReadOnlyList<SummaryRow> rows, DateTime receivedUtc)
    {
        await using var c = await db.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        int added = 0, updated = 0;
        foreach (var r in rows)
        {
            var what = await c.ExecuteScalarAsync<string>(
                """
                MERGE dbo.daily_summary WITH (HOLDLOCK) AS t
                USING (SELECT @Date AS d, @DeviceId AS dev, @SiteCode AS s, @Game AS g, @Level AS l, @Song AS song, @TimeBand AS b) AS x
                ON t.[date] = x.d AND t.device_id = x.dev AND t.site_code = x.s AND t.game = x.g AND t.[level] = x.l
                   AND t.song = x.song AND t.time_band = x.b
                WHEN MATCHED THEN UPDATE SET plays = @Plays, clears = @Clears, avg_score = @AvgScore, max_score = @MaxScore,
                     avg_accuracy = @AvgAccuracy, app_version = @AppVersion, sent_utc = @Sent, received_utc = @Received
                WHEN NOT MATCHED THEN INSERT ([date], device_id, site_code, game, [level], song, time_band, plays, clears,
                     avg_score, max_score, avg_accuracy, app_version, sent_utc, received_utc)
                     VALUES (x.d, x.dev, x.s, x.g, x.l, x.song, x.b, @Plays, @Clears, @AvgScore, @MaxScore, @AvgAccuracy,
                             @AppVersion, @Sent, @Received)
                OUTPUT $action;
                """,
                new
                {
                    Date = r.Date.ToDateTime(TimeOnly.MinValue), r.DeviceId, r.SiteCode, r.Game, r.Level, r.Song, r.TimeBand,
                    r.Plays, r.Clears, r.AvgScore, r.MaxScore, r.AvgAccuracy, r.AppVersion,
                    Sent = r.SentUtc ?? receivedUtc, Received = receivedUtc
                }, tx);
            if (what == "INSERT") added++; else updated++;
        }
        await tx.CommitAsync();
        return (added, updated);
    }
}
