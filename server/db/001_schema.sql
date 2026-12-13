/* =====================================================================
   MusicTool — company server database (SPEC_server.md §3)
   SQL Server 2019 or later. Run on the MusicTool database:
     sqlcmd -S <server> -d MusicTool -E -i 001_schema.sql
   Safe to run again: every object is created only when it is missing.

   4 tables only (S12):
     sites          1 row = 1 place (school / dealer / event)
     devices        1 row = 1 activated device
     daily_summary  1 row = 1 day x 1 device x game x level x song x 2-hour band
     op_log         1 row = 1 operation (who / when / where / what / result / ms)
   + 1 view for Power BI (v_summary) — a view stores no data.

   No table for personal data (nicknames, Instagram IDs). No table for QR codes:
   the QR is a signed code, and "used once" is kept by devices.activation_nonce (UNIQUE).
   ===================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

/* ---------- sites: same columns as the "sites" sheet (SPEC_unified_mode.md §5) ---------- */
IF OBJECT_ID(N'dbo.sites', N'U') IS NULL
CREATE TABLE dbo.sites (
    site_code    varchar(20)   NOT NULL CONSTRAINT PK_sites PRIMARY KEY,
    site_type    varchar(10)   NOT NULL CONSTRAINT CK_sites_type   CHECK (site_type IN ('school', 'dealer', 'event')),
    site_name    nvarchar(120) NOT NULL,
    city         nvarchar(80)  NULL,
    state        nvarchar(60)  NULL,
    area         nvarchar(40)  NULL,
    active       bit           NOT NULL CONSTRAINT DF_sites_active DEFAULT (1),
    status       varchar(15)   NOT NULL CONSTRAINT DF_sites_status DEFAULT ('confirmed')
                                        CONSTRAINT CK_sites_status CHECK (status IN ('confirmed', 'needs_review')),
    created_utc  datetime2(0)  NOT NULL CONSTRAINT DF_sites_created DEFAULT (SYSUTCDATETIME()),
    updated_utc  datetime2(0)  NOT NULL CONSTRAINT DF_sites_updated DEFAULT (SYSUTCDATETIME()),
    updated_by   nvarchar(120) NULL,
    -- same characters the API accepts (letters, digits, "-"), so a code typed in the admin page always works in the games
    CONSTRAINT CK_sites_code CHECK (site_code NOT LIKE '%[^A-Za-z0-9-]%' AND LEN(site_code) >= 3),
    CONSTRAINT CK_sites_name CHECK (LEN(LTRIM(site_name)) >= 3)
);
GO
-- drop-down in the admin page: type → active places, sorted by name
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sites_type_active' AND object_id = OBJECT_ID(N'dbo.sites'))
CREATE INDEX IX_sites_type_active ON dbo.sites (site_type, active) INCLUDE (site_name, city, state);
GO

/* ---------- devices: one row per activated device ----------
   The token itself is never stored, only its SHA-256 (a stolen DB cannot be used to send data).
   activation_nonce UNIQUE = the same QR cannot activate two devices, even at the same moment (§5-3). */
IF OBJECT_ID(N'dbo.devices', N'U') IS NULL
CREATE TABLE dbo.devices (
    device_id         varchar(12)   NOT NULL CONSTRAINT PK_devices PRIMARY KEY,
    site_code         varchar(20)   NOT NULL CONSTRAINT FK_devices_sites REFERENCES dbo.sites (site_code),
    token_hash        binary(32)    NOT NULL,
    status            varchar(10)   NOT NULL CONSTRAINT DF_devices_status DEFAULT ('active')
                                             CONSTRAINT CK_devices_status CHECK (status IN ('active', 'revoked')),
    activated_utc     datetime2(0)  NOT NULL,
    activated_by      nvarchar(120) NOT NULL,
    activation_nonce  varchar(32)   NOT NULL,
    expires_utc       datetime2(0)  NOT NULL,
    last_seen_utc     datetime2(0)  NULL,
    app_version       varchar(20)   NULL,
    revoked_utc       datetime2(0)  NULL,
    revoked_by        nvarchar(120) NULL,
    CONSTRAINT UQ_devices_token_hash UNIQUE (token_hash),
    CONSTRAINT UQ_devices_activation_nonce UNIQUE (activation_nonce),
    CONSTRAINT CK_devices_id CHECK (device_id LIKE 'd-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]'),
    CONSTRAINT CK_devices_revoked CHECK (status = 'active' OR revoked_utc IS NOT NULL)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_devices_site' AND object_id = OBJECT_ID(N'dbo.devices'))
CREATE INDEX IX_devices_site ON dbo.devices (site_code, status);
GO

/* ---------- daily_summary: same columns and key as Code.gs v5 (SUM_HEAD / SUM_KEY) ----------
   Same key again → overwritten (MERGE in the API), so a re-send never doubles the numbers.
   device_id has no foreign key on purpose: totals from the Google Sheet era (devices that were never
   activated here) can still be imported (SPEC_server.md §14). site_code must exist in sites. */
IF OBJECT_ID(N'dbo.daily_summary', N'U') IS NULL
CREATE TABLE dbo.daily_summary (
    [date]        date          NOT NULL,
    device_id     varchar(12)   NOT NULL,
    site_code     varchar(20)   NOT NULL CONSTRAINT FK_summary_sites REFERENCES dbo.sites (site_code),
    game          varchar(10)   NOT NULL CONSTRAINT CK_summary_game  CHECK (game IN ('peekaboo', 'piano')),
    [level]       varchar(15)   NOT NULL CONSTRAINT CK_summary_level CHECK ([level] IN ('beginner', 'intermediate', 'advanced')),
    song          varchar(20)   NOT NULL CONSTRAINT DF_summary_song DEFAULT (''),   -- '' (not NULL) so it can be part of the key
    time_band     char(5)       NOT NULL CONSTRAINT CK_summary_band  CHECK (time_band LIKE '[0-2][0-9]-[0-2][0-9]'),
    plays         int           NOT NULL CONSTRAINT CK_summary_plays CHECK (plays BETWEEN 1 AND 10000),
    clears        int           NOT NULL,
    avg_score     int           NOT NULL,
    max_score     int           NOT NULL,
    avg_accuracy  decimal(4, 2) NULL CONSTRAINT CK_summary_acc CHECK (avg_accuracy BETWEEN 0 AND 1),
    app_version   varchar(20)   NOT NULL,
    sent_utc      datetime2(0)  NOT NULL,
    received_utc  datetime2(0)  NOT NULL CONSTRAINT DF_summary_received DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_daily_summary PRIMARY KEY ([date], device_id, site_code, game, [level], song, time_band),
    CONSTRAINT CK_summary_clears CHECK (clears BETWEEN 0 AND plays),
    CONSTRAINT CK_summary_scores CHECK (avg_score BETWEEN 0 AND 20000 AND max_score BETWEEN avg_score AND 20000),
    CONSTRAINT CK_summary_peekaboo_song CHECK (game <> 'peekaboo' OR song = '')
);
GO
-- Power BI / Totals CSV read by date range and place
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_summary_site_date' AND object_id = OBJECT_ID(N'dbo.daily_summary'))
CREATE INDEX IX_summary_site_date ON dbo.daily_summary (site_code, [date]) INCLUDE (game, [level], plays, clears);
GO

/* ---------- op_log: operation log (SPEC_server.md §3-4, §7) ----------
   ip / client: staff only. Devices are used by children → ip is NULL, client = app_version.
   Never written here: tokens, whole activation codes, signing key, PIN, connection string
   (a QR is linked by the first 8 characters of its nonce only). */
IF OBJECT_ID(N'dbo.op_log', N'U') IS NULL
CREATE TABLE dbo.op_log (
    id             bigint IDENTITY(1, 1) NOT NULL CONSTRAINT PK_op_log PRIMARY KEY,
    ts_utc         datetime2(3)  NOT NULL CONSTRAINT DF_op_log_ts DEFAULT (SYSUTCDATETIME()),
    ts_local       datetime2(3)  NOT NULL,   -- India time, written by the app (TimeZone setting)
    actor_type     varchar(10)   NOT NULL CONSTRAINT CK_op_log_actor_type CHECK (actor_type IN ('device', 'staff', 'system')),
    actor_id       nvarchar(120) NOT NULL,
    actor_role     varchar(20)   NOT NULL CONSTRAINT CK_op_log_role CHECK (actor_role IN ('device', 'Admin', 'Sales', 'system')),
    ip             varchar(45)   NULL,
    client         nvarchar(120) NULL,
    place          nvarchar(60)  NOT NULL,
    [action]       varchar(30)   NOT NULL,
    [target]       nvarchar(120) NULL,
    change_detail  nvarchar(400) NULL,
    result         varchar(10)   NOT NULL CONSTRAINT CK_op_log_result CHECK (result IN ('success', 'failed')),
    error          nvarchar(200) NULL,
    ms             int           NULL,
    CONSTRAINT CK_op_log_device_no_ip CHECK (actor_type <> 'device' OR ip IS NULL)   -- children's devices: never an IP
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_op_log_ts' AND object_id = OBJECT_ID(N'dbo.op_log'))
CREATE INDEX IX_op_log_ts ON dbo.op_log (ts_utc);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_op_log_action' AND object_id = OBJECT_ID(N'dbo.op_log'))
CREATE INDEX IX_op_log_action ON dbo.op_log ([action], ts_utc);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_op_log_actor' AND object_id = OBJECT_ID(N'dbo.op_log'))
CREATE INDEX IX_op_log_actor ON dbo.op_log (actor_id, ts_utc);
GO

/* ---------- v_summary: daily_summary + place details, for Power BI (§3-5). Not a table. ---------- */
CREATE OR ALTER VIEW dbo.v_summary AS
SELECT s.[date], s.device_id, s.site_code, t.site_type, t.site_name, t.city, t.state, t.area,
       s.game, s.[level], s.song, s.time_band, s.plays, s.clears, s.avg_score, s.max_score,
       s.avg_accuracy, s.app_version, s.sent_utc, s.received_utc
FROM dbo.daily_summary AS s
JOIN dbo.sites AS t ON t.site_code = s.site_code;
GO
