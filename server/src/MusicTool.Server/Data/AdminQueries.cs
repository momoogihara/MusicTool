using Dapper;

namespace MusicTool.Server.Data;

public sealed record SiteFull(string site_code, string site_type, string site_name, string? city, string? state, string? area,
                              bool active, string status, DateTime updated_utc, string? updated_by, int devices);
public sealed record DeviceFull(string device_id, string site_code, string site_name, string status, DateTime activated_utc, string activated_by,
                                DateTime expires_utc, DateTime? last_seen_utc, string? app_version, DateTime? revoked_utc, string? revoked_by);
public sealed record LogRow(long id, DateTime ts_utc, DateTime ts_local, string actor_type, string actor_id, string actor_role, string? ip, string? client,
                            string place, string action, string? target, string? change_detail, string result, string? error, int? ms);
public sealed record HomeNumbers(int PlaysToday, int ActiveDevices, int SeenToday, int PlacesToCheck);

/// <summary>Read/write queries for the admin pages (§6). Every value is a parameter (no SQL is built from user text).</summary>
public sealed class AdminQueries(Db db)
{
    /* ---------- Home ---------- */
    public async Task<HomeNumbers> HomeAsync(DateOnly today, DateTime dayStartUtc)
    {
        await using var c = await db.OpenAsync();
        return await c.QuerySingleAsync<HomeNumbers>(
            """
            SELECT (SELECT ISNULL(SUM(plays), 0) FROM dbo.daily_summary WHERE [date] = @d) AS PlaysToday,
                   (SELECT COUNT(*) FROM dbo.devices WHERE status = 'active') AS ActiveDevices,
                   (SELECT COUNT(*) FROM dbo.devices WHERE status = 'active' AND last_seen_utc >= @dayStartUtc) AS SeenToday,
                   (SELECT COUNT(*) FROM dbo.sites WHERE status = 'needs_review') AS PlacesToCheck
            """, new { d = today.ToDateTime(TimeOnly.MinValue), dayStartUtc });
    }

    /* ---------- Places ---------- */
    public async Task<IReadOnlyList<SiteFull>> SitesAsync(string? type, string? state, string? status, string? active)
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<SiteFull>(
            """
            SELECT s.site_code, s.site_type, s.site_name, s.city, s.state, s.area, s.active, s.status, s.updated_utc, s.updated_by,
                   (SELECT COUNT(*) FROM dbo.devices d WHERE d.site_code = s.site_code AND d.status = 'active') AS devices
            FROM dbo.sites s
            WHERE (@type IS NULL OR s.site_type = @type) AND (@state IS NULL OR s.state = @state)
              AND (@status IS NULL OR s.status = @status) AND (@active IS NULL OR s.active = @active)
            ORDER BY CASE s.status WHEN 'needs_review' THEN 0 ELSE 1 END, s.site_type, s.site_name
            """, new { type = Nz(type), state = Nz(state), status = Nz(status), active = Nz(active) is { } a ? a == "1" : (bool?)null })).AsList();
    }

    public async Task<SiteFull?> SiteAsync(string code) =>
        (await SitesByCodeAsync([code])).GetValueOrDefault(code);

    public async Task<Dictionary<string, SiteFull>> SitesByCodeAsync(IEnumerable<string> codes)
    {
        var list = codes.Distinct().ToList();
        if (list.Count == 0) return [];
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<SiteFull>(
            """
            SELECT site_code, site_type, site_name, city, state, area, active, status, updated_utc, updated_by, 0 AS devices
            FROM dbo.sites WHERE site_code IN @list
            """, new { list })).ToDictionary(x => x.site_code);
    }

    /// <summary>Next free code for type + state, e.g. SCH-KA-002 (the user chooses, never types, the code).</summary>
    public async Task<string> NextSiteCodeAsync(string prefix, string state2)
    {
        await using var c = await db.OpenAsync();
        var head = $"{prefix}-{state2}-";
        var last = await c.ExecuteScalarAsync<int?>(
            "SELECT MAX(TRY_CAST(SUBSTRING(site_code, LEN(@head) + 1, 10) AS int)) FROM dbo.sites WHERE site_code LIKE @like",
            new { head, like = head + "%" });
        return head + ((last ?? 0) + 1).ToString("000");
    }

    public async Task<bool> InsertSiteAsync(SiteFull s, string by)
    {
        await using var c = await db.OpenAsync();
        try
        {
            await c.ExecuteAsync(
                """
                INSERT dbo.sites (site_code, site_type, site_name, city, state, area, active, status, updated_by)
                VALUES (@site_code, @site_type, @site_name, @city, @state, @area, @active, @status, @by)
                """, new { s.site_code, s.site_type, s.site_name, s.city, s.state, s.area, s.active, s.status, by });
            return true;
        }
        catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 2627 or 2601) { return false; }   // code already used
    }

    public async Task UpdateSiteAsync(SiteFull s, string by)
    {
        await using var c = await db.OpenAsync();
        await c.ExecuteAsync(
            """
            UPDATE dbo.sites SET site_type = @site_type, site_name = @site_name, city = @city, state = @state, area = @area,
                   active = @active, status = @status, updated_utc = SYSUTCDATETIME(), updated_by = @by
            WHERE site_code = @site_code
            """, new { s.site_code, s.site_type, s.site_name, s.city, s.state, s.area, s.active, s.status, by });
    }

    /* ---------- Devices ---------- */
    public async Task<IReadOnlyList<DeviceFull>> DevicesAsync(string? site, string? status)
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<DeviceFull>(
            """
            SELECT d.device_id, d.site_code, s.site_name, d.status, d.activated_utc, d.activated_by, d.expires_utc, d.last_seen_utc,
                   d.app_version, d.revoked_utc, d.revoked_by
            FROM dbo.devices d JOIN dbo.sites s ON s.site_code = d.site_code
            WHERE (@site IS NULL OR d.site_code = @site) AND (@status IS NULL OR d.status = @status)
            ORDER BY s.site_name, d.device_id
            """, new { site = Nz(site), status = Nz(status) })).AsList();
    }

    /// <summary>Turn off / on again. Returns the status before (null = no such device).</summary>
    public async Task<string?> SetDeviceStatusAsync(string deviceId, bool on, string by)
    {
        await using var c = await db.OpenAsync();
        return await c.ExecuteScalarAsync<string?>(
            """
            DECLARE @before varchar(10) = (SELECT status FROM dbo.devices WHERE device_id = @deviceId);
            IF @before IS NOT NULL
              UPDATE dbo.devices SET status = CASE WHEN @on = 1 THEN 'active' ELSE 'revoked' END,
                     revoked_utc = CASE WHEN @on = 1 THEN NULL ELSE SYSUTCDATETIME() END,
                     revoked_by  = CASE WHEN @on = 1 THEN NULL ELSE @by END
              WHERE device_id = @deviceId;
            SELECT @before;
            """, new { deviceId, on, by });
    }

    /* ---------- Logs ---------- */
    public sealed record LogFilter(DateOnly From, DateOnly To, string? Action, string? Result, string? Who);

    public async Task<IReadOnlyList<LogRow>> LogsAsync(LogFilter f, int skip, int take)
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<LogRow>(
            """
            SELECT id, ts_utc, ts_local, actor_type, actor_id, actor_role, ip, client, place, [action], [target], change_detail, result, error, ms
            FROM dbo.op_log
            WHERE ts_local >= @from AND ts_local < @to
              AND (@action IS NULL OR [action] = @action) AND (@result IS NULL OR result = @result)
              AND (@who IS NULL OR actor_id LIKE '%' + @who + '%' ESCAPE '\')
            ORDER BY id DESC OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
            """,
            new
            {
                from = f.From.ToDateTime(TimeOnly.MinValue), to = f.To.AddDays(1).ToDateTime(TimeOnly.MinValue),
                action = Nz(f.Action), result = Nz(f.Result),
                who = Nz(f.Who)?.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\["),
                skip, take
            })).AsList();
    }

    public async Task<IReadOnlyList<string>> LogActionsAsync()
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<string>("SELECT DISTINCT [action] FROM dbo.op_log ORDER BY [action]")).AsList();
    }

    /* ---------- Totals ---------- */
    public async Task<IReadOnlyList<dynamic>> SummaryAsync(DateOnly from, DateOnly to, string? type)
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync(
            """
            SELECT [date], device_id, site_code, site_type, site_name, city, state, area, game, [level], song, time_band,
                   plays, clears, avg_score, max_score, avg_accuracy, app_version, sent_utc, received_utc
            FROM dbo.v_summary
            WHERE [date] BETWEEN @from AND @to AND (@type IS NULL OR site_type = @type)
            ORDER BY [date], site_code, device_id, game, [level], song, time_band
            """, new { from = from.ToDateTime(TimeOnly.MinValue), to = to.ToDateTime(TimeOnly.MinValue), type = Nz(type) })).AsList();
    }

    private static string? Nz(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
