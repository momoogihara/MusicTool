/* =====================================================================
   MusicTool — sample places for TESTING (same rows as the sample "sites" sheet).
   "Sample …" names are made up. Replace them with real places before going live.
   Safe to run again (MERGE): existing codes are updated, new codes are added, nothing is deleted.
     sqlcmd -S <server> -d MusicTool -E -i 002_sample_sites.sql
   ===================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

MERGE dbo.sites AS t
USING (VALUES
    ('SCH-DL-001', 'school', N'Sample Public School, R.K. Puram',     N'New Delhi', N'Delhi',       N'North',      1, 'confirmed'),
    ('SCH-MH-001', 'school', N'Sample International School, Andheri', N'Mumbai',    N'Maharashtra', N'West',       1, 'confirmed'),
    ('SCH-KA-001', 'school', N'Sample High School, Indiranagar',      N'Bengaluru', N'Karnataka',   N'South',      1, 'confirmed'),
    ('DLR-DL-001', 'dealer', N'Sample Music Store, Lajpat Nagar',     N'New Delhi', N'Delhi',       N'North',      1, 'confirmed'),
    ('DLR-MH-001', 'dealer', N'Sample Keyboard House, Pune Camp',     N'Pune',      N'Maharashtra', N'West',       1, 'confirmed'),
    ('DLR-WB-001', 'dealer', N'Sample Music Centre, Park Street',     N'Kolkata',   N'West Bengal', N'East',       1, 'confirmed'),
    ('EVT-NL-001', 'event',  N'Hornbill Festival 2026, Kisama',       N'Kohima',    N'Nagaland',    N'North East', 1, 'confirmed'),
    ('EVT-DL-001', 'event',  N'Sample Music Fair, Pragati Maidan',    N'New Delhi', N'Delhi',       N'North',      1, 'confirmed'),
    ('EVT-TN-001', 'event',  N'Sample School Music Day, Chennai',     N'Chennai',   N'Tamil Nadu',  N'South',      0, 'confirmed')   -- active = 0: must NOT appear in drop-downs
) AS s (site_code, site_type, site_name, city, state, area, active, status)
ON t.site_code = s.site_code
WHEN MATCHED THEN UPDATE SET site_type = s.site_type, site_name = s.site_name, city = s.city, state = s.state, area = s.area,
                             active = s.active, status = s.status, updated_utc = SYSUTCDATETIME(), updated_by = N'002_sample_sites.sql'
WHEN NOT MATCHED THEN INSERT (site_code, site_type, site_name, city, state, area, active, status, updated_by)
                      VALUES (s.site_code, s.site_type, s.site_name, s.city, s.state, s.area, s.active, s.status, N'002_sample_sites.sql');

SELECT site_type, COUNT(*) AS places, SUM(CAST(active AS int)) AS active_places FROM dbo.sites GROUP BY site_type ORDER BY site_type;
