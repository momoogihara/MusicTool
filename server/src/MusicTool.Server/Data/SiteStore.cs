using Dapper;
using Microsoft.Data.SqlClient;

namespace MusicTool.Server.Data;

public sealed record SiteInfo(string site_code, string site_type, string site_name, string city, string state);

public sealed class SiteStore(Db db)
{
    public static readonly string[] Types = ["school", "dealer", "event"];

    /// <summary>Active places for the Staff settings drop-down (same as Code.gs sites_).</summary>
    public async Task<IReadOnlyList<SiteInfo>> ActiveAsync()
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<SiteInfo>(
            """
            SELECT site_code, site_type, site_name, ISNULL(city, N'') AS city, ISNULL(state, N'') AS state
            FROM dbo.sites WHERE active = 1 ORDER BY site_type, site_name
            """)).AsList();
    }

    public sealed record SiteRow(string site_code, string site_type, string site_name, string city, string state, bool active);

    public async Task<SiteRow?> GetAsync(string code)
    {
        await using var c = await db.OpenAsync();
        return await c.QuerySingleOrDefaultAsync<SiteRow>(
            "SELECT site_code, site_type, site_name, ISNULL(city, N'') AS city, ISNULL(state, N'') AS state, active FROM dbo.sites WHERE site_code = @code",
            new { code });
    }

    /// <summary>Which of these codes exist (needs_review and inactive places count: their totals are kept, as in Code.gs).</summary>
    public async Task<HashSet<string>> ExistingAsync(IEnumerable<string> codes)
    {
        var list = codes.Where(x => x.Length is > 0 and <= 20).Distinct().ToList();
        if (list.Count == 0) return [];
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<string>("SELECT site_code FROM dbo.sites WHERE site_code IN @list", new { list }))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>"Not in the list" → a temporary place (NEW-xxxxxx, needs_review, not active). CASIO checks it later.</summary>
    public async Task<SiteInfo> RequestAsync(string type, string name, string by)
    {
        await using var c = await db.OpenAsync();
        for (var attempt = 0; ; attempt++)
        {
            var code = "NEW-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
            try
            {
                await c.ExecuteAsync(
                    """
                    INSERT dbo.sites (site_code, site_type, site_name, active, status, updated_by)
                    VALUES (@code, @type, @name, 0, 'needs_review', @by)
                    """, new { code, type, name, by });
                return new SiteInfo(code, type, name, "", "");
            }
            catch (SqlException e) when (e.Number is 2627 or 2601 && attempt < 5) { /* same random code already used → try another */ }
        }
    }
}
