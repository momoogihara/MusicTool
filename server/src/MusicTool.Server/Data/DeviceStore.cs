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

    /// <summary>
    /// Last time the device used the API (and the game version, when it is known).
    /// When <paramref name="extendToUtc"/> is given, the token's end date moves forward to it (never back).
    /// Why: a device in daily use should not need a new QR every 400 days; only devices left unused expire
    /// (SPEC_server.md §5-3, 2026-12-16).
    /// </summary>
    public async Task TouchAsync(string deviceId, string? appVersion, DateTime? extendToUtc = null)
    {
        await using var c = await db.OpenAsync();
        await c.ExecuteAsync(
            """
            UPDATE dbo.devices SET last_seen_utc = SYSUTCDATETIME(), app_version = ISNULL(@appVersion, app_version),
                   expires_utc = CASE WHEN @extendToUtc > expires_utc THEN @extendToUtc ELSE expires_utc END
            WHERE device_id = @deviceId
            """, new { deviceId, appVersion, extendToUtc });
    }

    /// <summary>
    /// Activation with a QR (SPEC_server.md §5-3). False = this QR (nonce) was already used, by any device.
    /// "Used once" is kept by the database, not by the app: the check and the save are one serializable
    /// transaction, and devices.activation_nonce is UNIQUE — so two devices reading the same QR at the same
    /// moment cannot both pass (the loser gets a unique-key error or a deadlock → also "already used").
    /// The same device again with a NEW QR → its row is replaced (new token, place, nonce); the old token stops working.
    /// </summary>
    public async Task<bool> ActivateAsync(string deviceId, string siteCode, byte[] tokenHash, string by, string nonce, DateTime expiresUtc)
    {
        try
        {
            await using var c = await db.OpenAsync();
            return await c.ExecuteScalarAsync<int>(
                """
                SET XACT_ABORT ON;
                SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
                BEGIN TRAN;
                IF EXISTS (SELECT 1 FROM dbo.devices WITH (UPDLOCK, HOLDLOCK) WHERE activation_nonce = @nonce)
                BEGIN ROLLBACK; SELECT 0; RETURN; END;
                MERGE dbo.devices WITH (HOLDLOCK) AS t
                USING (SELECT @deviceId AS device_id) AS x ON t.device_id = x.device_id
                WHEN MATCHED THEN UPDATE SET site_code = @siteCode, token_hash = @tokenHash, status = 'active',
                     activated_utc = SYSUTCDATETIME(), activated_by = @by, activation_nonce = @nonce, expires_utc = @expiresUtc,
                     last_seen_utc = SYSUTCDATETIME(), revoked_utc = NULL, revoked_by = NULL
                WHEN NOT MATCHED THEN INSERT (device_id, site_code, token_hash, activated_utc, activated_by, activation_nonce, expires_utc, last_seen_utc)
                     VALUES (@deviceId, @siteCode, @tokenHash, SYSUTCDATETIME(), @by, @nonce, @expiresUtc, SYSUTCDATETIME());
                COMMIT;
                SELECT 1;
                """, new { deviceId, siteCode, tokenHash, by, nonce, expiresUtc }) == 1;
        }
        catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 2627 or 2601 or 1205) { return false; }
    }

    /// <summary>
    /// Adds or replaces a device with a new token hash, without a QR. Step 3: used only by the Development command "dev-device".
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
