# MusicTool company server

The CASIO India music games (Animal Peekaboo, Piano Challenge) send **daily totals** to this server.
CASIO staff set up devices with a QR code and see places, devices, logs and totals on the admin pages.
Power BI reads the totals from the database view `v_summary`.

No personal data is stored: no names, no Instagram IDs, no IP addresses of devices.

```mermaid
flowchart LR
  D[Game device<br>browser] -- "POST /api (device token)" --> S
  U[CASIO staff<br>phone / PC] -- "/admin (Entra ID login)" --> S
  S[MusicTool server<br>ASP.NET Core .NET 10 on IIS] --> DB[(SQL Server<br>MusicTool)]
  P[Power BI] -- "read only: v_summary" --> DB
```

| Part | What it is |
|---|---|
| `/` | The game pages (static files from `StaticRoot`) |
| `/api` | The games talk to this (same actions as the old Google Apps Script, version 6) |
| `/admin` | Admin pages: Home, Set up a device, Places, Devices, Logs, Totals |
| `/healthz` | Returns `ok` (for monitoring) |
| Database | 4 tables (`sites`, `devices`, `daily_summary`, `op_log`) + view `v_summary` |

Contents: [1. What IT needs to prepare](#1-what-it-needs-to-prepare) ·
[2. Database](#2-database) · [3. Entra ID app registration](#3-entra-id-app-registration) ·
[4. Settings and secrets](#4-settings-and-secrets) · [5. Install on IIS](#5-install-on-iis) ·
[6. Check after install](#6-check-after-install) · [7. Power BI](#7-power-bi) ·
[8. Daily clean-up](#8-daily-clean-up-retention) · [9. Daily operation](#9-daily-operation) ·
[10. Known limits](#10-known-limits) · [11. Troubleshooting](#11-troubleshooting) ·
[12. For developers](#12-for-developers) · [13. Checklist for IT](#13-checklist-for-it-copy-and-send)

---

## 1. What IT needs to prepare

| Item | Expected | If different |
|---|---|---|
| Server | Windows Server + IIS, **ASP.NET Core 10 Hosting Bundle** installed | Tell the developer (another .NET version needs a rebuild) |
| Database | SQL Server 2019 or later, Windows login | Only the connection string changes |
| Name + HTTPS | A host name (e.g. `musictool.casio-india.example`) with a valid certificate | The admin login works **only over HTTPS** |
| Reachable from outside | Schools, dealers and sales phones (mobile data) must reach the server, also through the WAF | If not reachable, the set-up and sending must be redesigned |
| Login | Entra ID app registration with 2 app roles (section 3) | AD-only login (`Auth:Mode = Windows`) is **not built yet** |
| Backup | The normal daily database backup | — |

---

## 2. Database

1. Make an empty database named `MusicTool`.
2. Run the schema script (safe to run again; it only creates what is missing):

   ```powershell
   sqlcmd -S <sql-server> -d MusicTool -E -i server\db\001_schema.sql
   ```

3. **Production: do not run** `002_sample_sites.sql` (sample places for testing only).
   Add the real places later in the admin page **Places → ⬆ Import CSV**.
4. Give the web server's account read and write access (the app pool identity, or a domain service account if SQL Server is on another machine):

   ```sql
   USE MusicTool;
   CREATE USER [DOMAIN\svc-musictool] FOR LOGIN [DOMAIN\svc-musictool];   -- or [IIS APPPOOL\MusicTool] on the same machine
   ALTER ROLE db_datareader ADD MEMBER [DOMAIN\svc-musictool];
   ALTER ROLE db_datawriter ADD MEMBER [DOMAIN\svc-musictool];
   ```

   The app does not need to create or change tables.
5. Power BI gets **read access to the view only** (section 7).

---

## 3. Entra ID app registration

Only the admin pages use this login. The games and `/api` never do (devices use their own token).

1. **App registrations → New registration**
   - Name: `MusicTool admin`
   - Supported account types: this organization only
   - Redirect URI: platform **Web**, `https://<host>/signin-oidc`
2. **Authentication**
   - Tick **ID tokens** (under "Implicit grant and hybrid flows"). The app signs in with an ID token only.
   - **No client secret or certificate is needed** (the app reads no other API).
3. **App roles → Create app role** (2 roles, "Allowed member types: Users/Groups"):

   | Display name | Value (must be exactly this) | Can do |
   |---|---|---|
   | MusicTool Admin | `MusicTool.Admin` | Everything |
   | MusicTool Sales | `MusicTool.Sales` | Set up a device (make QR), add a new place |

4. **Enterprise applications → MusicTool admin → Users and groups**: give each person (or group) **one** of the roles.
   People without a role see "You don't have access to this page".
5. Send the developer / put in the settings: **Directory (tenant) ID** and **Application (client) ID**.
   They are not secret.

---

## 4. Settings and secrets

`appsettings.json` holds only settings that are not secret. **Secrets are environment variables only** — never in a file in this repository (it is public).

### Environment variables

| Variable | Value | Secret |
|---|---|---|
| `ConnectionStrings__MusicTool` | e.g. `Server=SQL01;Database=MusicTool;Integrated Security=true;Encrypt=true` | Yes |
| `MusicTool__Security__QrSigningKey` | Random key, Base64, at least 32 bytes (see below) | **Yes** |
| `MusicTool__Security__StaffPin` | The staff PIN for "⚙ Staff settings" on the devices | Yes |
| `AzureAd__TenantId` | Directory (tenant) ID | No |
| `AzureAd__ClientId` | Application (client) ID | No |
| `MusicTool__PublicBaseUrl` | `https://<host>` (used in the QR link) | No |
| `MusicTool__StaticRoot` | Folder with the game files, e.g. `C:\inetpub\musictool\game` | No |
| `ASPNETCORE_ENVIRONMENT` | Leave **unset** (= Production) | No |

### Make the QR signing key

Works in Windows PowerShell 5.1 and PowerShell 7:

```powershell
$b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

Copy the output into `MusicTool__Security__QrSigningKey`. Do not send it by email or chat; do not write it in a ticket.

> **Changing the key** stops every QR that was made but **not used yet**. Devices that are already set up keep working.

### Other settings (`appsettings.json`, can stay as they are)

| Setting | Default | Meaning |
|---|---|---|
| `MusicTool:TimeZone` | `India Standard Time` | Dates and times on the admin pages and in `daily_summary` |
| `MusicTool:DeviceTokenDays` | `400` | A set-up device works this many days, then needs a new QR |
| `MusicTool:ActivationCodeHours` | `24` | A QR works for this many hours, once |
| `MusicTool:Auth:Mode` | `EntraId` | `Dev` is for a developer PC only (the server refuses to start with it in Production) |
| `MusicTool:Retention:OpLogDays` | `365` | Logs older than this are deleted every day (0 = keep) |
| `MusicTool:Retention:SummaryDays` | `0` | Totals are kept (0 = keep). They hold no personal data |
| `MusicTool:RateLimit:ApiPerMinute` | `120` | Requests per minute per IP to `/api` |
| `MusicTool:RateLimit:ActivatePerMinute` | `10` | Set-up tries per minute per IP |

---

## 5. Install on IIS

1. Build (on a build PC or in the Azure DevOps pipeline):

   ```powershell
   dotnet publish server\src\MusicTool.Server -c Release -o out\server
   ```

2. Copy `out\server` to e.g. `C:\inetpub\musictool\server`.
3. Copy the **game files** (the root of the `company` branch: `*.html`, `*.js`, `*.css`, `*.pdf`, images, sounds) to `StaticRoot`, e.g. `C:\inetpub\musictool\game`.
   Do **not** copy `server\`, `gas\`, `tools\`, `*.md` or any Word file (the server also refuses to serve them).
4. IIS → new **Application Pool** `MusicTool`
   - .NET CLR version: **No Managed Code**
   - **Start Mode: AlwaysRunning** and **Idle Time-out: 0** — otherwise the daily clean-up (section 8) may not run.
   - Identity: the account from section 2.
5. IIS → new **Site**: physical path `C:\inetpub\musictool\server`, app pool `MusicTool`, HTTPS binding with the certificate.
   On the site, turn on **Preload Enabled** (needs the IIS feature "Application Initialization").
6. Put the environment variables (section 4) **on the app pool**, not in a file in the site folder. Example:

   ```powershell
   & "$env:windir\system32\inetsrv\appcmd.exe" set config -section:system.applicationHost/applicationPools `
     /+"[name='MusicTool'].environmentVariables.[name='MusicTool__Security__StaffPin',value='<PIN>']" /commit:apphost
   ```

   Repeat for each variable (or use the pipeline's secret variables). Then recycle the app pool.

> If the server stops at start, the reason is in **Event Viewer → Windows Logs → Application** (section 11).

---

## 6. Check after install

| # | Check | Expected |
|---|---|---|
| 1 | Open `https://<host>/healthz` | `ok` |
| 2 | Open `https://<host>/api?action=ping` | JSON with `"ok":true` and `"version":6` |
| 3 | Open `https://<host>/admin` | Microsoft login → Home page. A person with no role sees "You don't have access to this page" |
| 4 | **Set up a device** → choose a place → **Make QR** → open the link on a test device | "✅ This device is set up for …" |
| 5 | Open the same QR on another device | "This QR can't be used…" (one device only) |
| 6 | On the device: ⚙ Staff settings → 📶 Test connection | `version 6` |
| 7 | Play once → 📤 Send today's summary | "Today's summary was sent"; the numbers appear on Home |
| 8 | **Devices** → Turn off the test device → send again | the device is refused; **Turn on again** → it works again |
| 9 | **Logs** | every step above is there; device rows have **no IP**, staff rows have an IP |
| 10 | Power BI → `v_summary` | rows are visible (section 7) |

---

## 7. Power BI

Use a separate **read-only** login that can read the view and nothing else:

```sql
USE MusicTool;
CREATE USER [DOMAIN\PowerBI-MusicTool] FOR LOGIN [DOMAIN\PowerBI-MusicTool];
GRANT SELECT ON dbo.v_summary TO [DOMAIN\PowerBI-MusicTool];
```

Power BI Desktop → **Get data → SQL Server** → server, database `MusicTool` → choose **`v_summary`**.
For scheduled refresh in the Power BI service, an on-premises data gateway is needed (IT).

`v_summary` columns: `date` (India date), `device_id`, `site_code`, `site_type`, `site_name`, `city`, `state`, `area`,
`game`, `level`, `song`, `time_band` (always `00-24` = whole day since 2026-12; older rows may have 2-hour bands), `plays`, `clears`, `avg_score`, `max_score`,
`avg_accuracy`, `app_version`, `sent_utc`, `received_utc`.

People without Power BI: admin page **Totals → ⬇ Download CSV** (same columns).

---

## 8. Daily clean-up (retention)

| Data | Kept for | Setting |
|---|---|---|
| `op_log` (operation log) | 365 days | `MusicTool:Retention:OpLogDays` |
| `daily_summary` (totals) | Always (no personal data) | `MusicTool:Retention:SummaryDays` (0 = keep) |

- Runs **2 minutes after the server starts, then every 24 hours**. Running again after a restart is harmless.
- Deletes in small batches (5,000 rows), so the games never wait.
- Each run writes one line to the log: **Logs → What: `retention`** shows how many rows were deleted.
- If a run fails, the server keeps working and the next run tries again (the reason is in the log and in Event Viewer).
- Needs the app pool to keep running (section 5, step 4).

---

## 9. Daily operation

| Task | Who | Where |
|---|---|---|
| Set up a new device | Sales / Admin | **Set up a device** → Make QR → show it to the device camera (or Share on WhatsApp) |
| Place not in the list | Sales / Admin | **Set up a device → ➕ Add a new place** (the code is made automatically) |
| Check places added by Sales or by devices | Admin | **Places → Check: To check → ✅ Approve** |
| Device lost or stolen | Admin | **Devices → ⛔ Turn off** (undo: **↩ Turn on again**) |
| Move a device to another place | Sales / Admin | Make a new QR for the new place and open it on the device |
| Who did what | Admin | **Logs** (filter, ⬇ CSV) |
| Change the staff PIN | IT | Change `MusicTool__Security__StaffPin`, recycle the app pool |

All admin actions are logged with the account, IP and browser.

---

## 10. Known limits

These were accepted on purpose to keep the database at 4 tables (SPEC_server.md §5-4).

| Limit | Effect | What to do |
|---|---|---|
| A QR cannot be cancelled before it is used | A QR made by mistake works for up to 24 hours | Usually nothing. To stop **all** unused QRs at once: change the signing key |
| There is no list of QRs that were made but not used | — | Every QR made is in **Logs** (`activate_qr`, first 8 characters only) |
| If one device is set up again with a second QR within 24 hours, the first QR may become usable again by another device for the rest of its 24 hours | Very rare. That device would only be set up for the first QR's place | Check **Devices** after a re-set-up; turn off any device you do not know |

Not built yet: Windows / AD login (`Auth:Mode = Windows`), waiting for IT's answer.

---

## 11. Troubleshooting

### The server does not start

The message is in **Event Viewer → Windows Logs → Application** (source: IIS AspNetCore Module / .NET Runtime).

| Message | Fix |
|---|---|
| `ConnectionStrings__MusicTool is not set (environment variable).` | Add the variable to the app pool |
| `MusicTool__Security__QrSigningKey must be at least 32 random bytes.` / `must be Base64 text` | Make a key with the command in section 4 |
| `AzureAd:TenantId and AzureAd:ClientId are needed for Auth:Mode = EntraId` | Add `AzureAd__TenantId` and `AzureAd__ClientId` |
| `MusicTool:Auth:Mode = Dev is for development only.` | Remove `Auth:Mode = Dev`; leave `ASPNETCORE_ENVIRONMENT` unset |
| `MusicTool:Auth:Mode = Windows is not built yet` | Use `EntraId` |

### Problems while running

| What people see | Likely cause | Fix |
|---|---|---|
| Login error `AADSTS50011` (redirect URI) | The redirect URI does not match | App registration → Authentication → `https://<host>/signin-oidc` |
| Login error about `id_token` / response type | ID tokens are not ticked | Section 3, step 2 |
| "You don't have access to this page" | The person has no app role | Section 3, step 4 |
| Login loops, or does not work at all | The site is opened over http, or the WAF ends HTTPS before the server | Use HTTPS to the server (the login cookie needs it) |
| Device: "This QR can’t be used…" | The QR is older than 24 hours, already used, or the key was changed | Make a new QR |
| Device: "This device needs to be set up again" | The device was turned off, its 400 days are over, or it was set up again elsewhere | **Devices**: Turn on again — or make a new QR |
| Devices cannot send at busy times (the server answers 429 "too many requests") | Over 120 requests per minute from one IP — e.g. all devices seem to come from the WAF's IP | Make the WAF pass the visitor's IP, or raise `MusicTool:RateLimit:ApiPerMinute` (section 13, question 3) |
| Logs keep growing | The daily clean-up does not run | App pool: AlwaysRunning, Idle Time-out 0; check **Logs → `retention`** |

---

## 12. For developers

### Folder

```text
server/
├── MusicTool.Server.sln
├── db/                         001_schema.sql, 002_sample_sites.sql (sample places, testing only)
├── src/MusicTool.Server/
│   ├── Program.cs              start-up checks, auth, rate limit, static files
│   ├── Options.cs              settings
│   ├── Api/                    /api actions, total checks (same rules as Code.gs)
│   ├── Admin/                  shared admin helpers (states list, CSV)
│   ├── Data/                   database (Dapper), op_log
│   ├── Security/               tokens, QR code signing, PIN, login
│   ├── Services/               RetentionService (daily clean-up)
│   └── Pages/Admin/            admin pages (Razor Pages)
└── tests/MusicTool.Server.Tests/   xUnit tests (need SQL Server)
```

### Run on your PC

Needs: .NET SDK 10, SQL Server Express (`.\SQLEXPRESS`, Windows login).

```powershell
sqlcmd -S 'lpc:.\SQLEXPRESS' -E -Q "CREATE DATABASE MusicTool"
sqlcmd -S 'lpc:.\SQLEXPRESS' -d MusicTool -E -i server\db\001_schema.sql
sqlcmd -S 'lpc:.\SQLEXPRESS' -d MusicTool -E -i server\db\002_sample_sites.sql
```

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__MusicTool = 'Server=.\SQLEXPRESS;Database=MusicTool;Integrated Security=true;TrustServerCertificate=true'
$env:MusicTool__Security__StaffPin = '<a test PIN>'
$b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); $env:MusicTool__Security__QrSigningKey = [Convert]::ToBase64String($b)
$env:MusicTool__Auth__DevRole = 'Admin'   # Dev login: Admin or Sales
dotnet run --project server\src\MusicTool.Server --no-launch-profile --urls http://localhost:5080
```

Open `http://localhost:5080/admin` (Dev login, no Microsoft account) and `http://localhost:5080/` (games).

### Tests

```powershell
dotnet test server\MusicTool.Server.sln
```

The tests make (and replace) a database `MusicTool_Test` on `.\SQLEXPRESS`.
Another SQL Server: set `MUSICTOOL_TEST_SQL`, e.g. `$env:MUSICTOOL_TEST_SQL = 'SQL01\SQLEXPRESS'`.

### Rules

- Never put a URL with a key, the PIN, the signing key, a token or a connection string in this repository.
- Never write a token, a whole QR code, the key or the PIN to `op_log`, a CSV or a page.
- Device log rows never get an IP (the database refuses it).
- Every admin action writes one `op_log` row (`AdminPage.LogAsync`).

---

## 13. Checklist for IT (copy and send)

```text
MusicTool company server — what we need from IT

1. Server
   - Windows Server with IIS and the ASP.NET Core 10 Hosting Bundle?
   - Which server, and who can install the site?

2. Database
   - SQL Server version? Windows login for the web server account?
   - Please create the database "MusicTool" and run server\db\001_schema.sql.
   - Read/write access (db_datareader + db_datawriter) for the web server account.
   - Read-only access to the view dbo.v_summary for Power BI.

3. Network
   - Host name and HTTPS certificate for the site.
   - Can schools, dealers and sales phones (mobile data) reach the site through the WAF?
   - Does the WAF end HTTPS before the server, and does it pass the visitor's IP
     (X-Forwarded-For)? (Needed for correct logs and the per-IP request limit.)

4. Login (Entra ID)
   - App registration "MusicTool admin", Web redirect URI https://<host>/signin-oidc,
     "ID tokens" ticked, no client secret needed.
   - App roles: MusicTool.Admin and MusicTool.Sales.
   - Please send: Directory (tenant) ID and Application (client) ID.
   - Or: if only AD login is possible, please tell us (another login type is needed).

5. Secrets (please keep them on the server only, as app pool environment variables)
   - ConnectionStrings__MusicTool
   - MusicTool__Security__QrSigningKey (we send the command to make it)
   - MusicTool__Security__StaffPin

6. Deployment
   - Azure DevOps pipeline, or manual copy?
   - App pool: No Managed Code, Start Mode AlwaysRunning, Idle Time-out 0, Preload Enabled.

7. Backup
   - Is the normal daily database backup enough?
```
