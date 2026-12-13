using Dapper;

namespace MusicTool.Server.Data;

public sealed record DeviceRow(string device_id, string site_code, string status, DateTime expires_utc);

public sealed class DeviceStore(Db db)
{
    public async Task<DeviceRow?> FindByTokenHashAsync(byte[] hash)
    {
        await using var c = await db.OpenAsync();
        return await c.QuerySingleOrDefaultAsync<DeviceRow>(
            "SELECT device_id, site_code, status, expires_utc FROM dbo.devices WHERE token_hash = @hash", new { hash });
    }

    /// <summary>Last time the device used the API (and the game version, when it is known).</summary>
    public async Task TouchAsync(string deviceId, string? appVersion)
    {
        await using var c = await db.OpenAsync();
        await c.ExecuteAsync(
            """
            UPDATE dbo.devices SET last_seen_utc = SYSUTCDATETIME(), app_version = ISNULL(@appVersion, app_version)
            WHERE device_id = @deviceId
            """, new { deviceId, appVersion });
    }

    /// <summary>
    /// Adds or replaces a device with a new token hash. Step 3: used only by the Development command "dev-device".
    /// Step 4 (activate) uses the same row shape.
    /// </summary>
    public async Task UpsertAsync(string deviceId, string siteCode, byte[] tokenHash, string by, string nonce, DateTime expiresUtc)
    {
        await using var c = await db.OpenAsync();
        await c.ExecuteAsync(
            """
            MERGE dbo.devices WITH (HOLDLOCK) AS t
            USING (SELECT @deviceId AS device_id) AS x ON t.device_id = x.device_id
            WHEN MATCHED THEN UPDATE SET site_code = @siteCode, token_hash = @tokenHash, status = 'active',
                 activated_utc = SYSUTCDATETIME(), activated_by = @by, activation_nonce = @nonce, expires_utc = @expiresUtc,
                 revoked_utc = NULL, revoked_by = NULL
            WHEN NOT MATCHED THEN INSERT (device_id, site_code, token_hash, activated_utc, activated_by, activation_nonce, expires_utc)
                 VALUES (@deviceId, @siteCode, @tokenHash, SYSUTCDATETIME(), @by, @nonce, @expiresUtc);
            """, new { deviceId, siteCode, tokenHash, by, nonce, expiresUtc });
    }
}
