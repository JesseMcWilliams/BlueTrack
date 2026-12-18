# BlueTrack Installer

A PowerShell script (`Install-BlueTrack.ps1`) that performs a full deployment of BlueTrack from scratch: verifies/installs prerequisites, builds the API and SPA from source, creates and migrates the database, provisions the IIS site, and smoke-tests the result.

This exists because, before it, there was no automated deployment path at all — see `Claude_Docs/Design_Deployment-Methodology.md` and `User_Docs/Admin_DeploymentRunbook.md` for the manual procedure this automates (and extends: the IIS site/`web.config` this script creates didn't exist anywhere in the repo before it).

## What it does

The install runs as named steps, grouped into the five phases below. `-ListSteps` prints them with each one's saved status; see "Steps, resume and re-run" for running a subset.

1. **Prerequisites** — checks for the .NET 10 SDK, Node.js (22.12 or later, D-394), the IIS role, the IIS Windows Authentication and Application Initialization role services, the ASP.NET Core Hosting Bundle (its newest ASP.NET Core runtime must be at least 10.0.16, D-242, D-394), and the IIS URL Rewrite Module; offers to install any that are missing (see "Prerequisite installers"). Each is its own step (`Prereq.<Name>`).
   Before building, `Db.SourceCheck` (D-278) stops an upgrade, changing nothing, while the site's Self-Hosted source is still the EVD, which this version no longer has; switch to Direct first (`User_Docs/Admin_DeploymentRunbook.md`, "Moving Self-Hosted from the EVD to Direct").
2. **Build** — `dotnet publish` (API) and `npm run build` (SPA) from source; the built SPA is copied to `-WebInstallPath` (default `C:\inetpub\BlueTrack\<Environment>\web`), so a later local build in the repo never changes the live site (D-187). When the API is already deployed and running, `Build.Api` first drops an `app_offline.htm` into its folder, so the ASP.NET Core Module stops just that app and releases its files, then removes it after publishing (D-175). Before this, a redeploy failed with `MSB3021 ... being used by another process` and needed an `iisreset`. The API publishes to `C:\inetpub\BlueTrack\<Environment>\api` by default (override with `-ApiInstallPath`) — deliberately not a temp folder, since IIS's Application Pool identity needs durable read access to whatever directory it's pointed at, and `%TEMP%` is both ephemeral and scoped to the account that ran this script.
3. **Database** — confirms SQL Server is reachable; if the target database already exists with a schema (an upgrade, not a fresh install), takes a pre-deployment backup first (see "Rollback" below); runs `App/Migrator` against `Database` (and optionally `Database/Test`); writes `appsettings.Site.json` next to the published API (`Db.AppSettings`, below); sets the Site URL the emails link to (`Db.SiteUrl`, below); and optionally installs the nightly Import+Load SQL Agent job.
4. **IIS** — creates the Application Pool (and, on every run, sets it to start with IIS and never stop for being idle, D-332), the site (physical root = `-WebInstallPath`; an existing site still pointing at the repo's `App/Web/dist` is moved there), the nested `/BlueTrack` Application (physical root = the published API), the HTTPS binding/certificate, preload on the `/BlueTrack` Application (so the API, and with it the nightly pull, AD discovery and data feeds, runs with no one signed in; needs Application Initialization, D-332), and the site-root `web.config` (the SPA client-side-routing fallback rule). The nested Application is named `BlueTrack`, not `api` — the controllers' own routes already start with a literal `api/` segment, and naming the Application `/api` too would double it up externally (D-163); the real API root ends up at `/BlueTrack/api/...`. Also enables IIS's own Windows Authentication (alongside Anonymous) on that Application — BlueTrack.Api defers Windows Integrated Auth to IIS's native handshake when IIS-hosted rather than running its own Negotiate handler, which cannot coexist with IIS/ANCM at all (D-162). Windows Authentication is also enabled at the **site root**, alongside Anonymous (D-172), and stored in `applicationHost.config` since the root `web.config` is regenerated. D-172 took this for the fix for a browser sign-in loop on the rewritten `/api/...` path; D-175 found the actual fix was a full IIS restart, and the setting is kept as harmless. Then, with your consent (`-ResetIis`), the `Iis.Reset` step runs `iisreset` so every IIS change takes effect. It briefly stops **every** site on the server. Finally `Iis.SiteRestart` (always) stops and starts just the BlueTrack site, so IIS re-applies its sign-in settings: on the dev host that, not `iisreset`, is what cleared the `/api/...` login loop (D-188). Then `Iis.KeepAlive` (always) registers the keep-alive scheduled task and checks its first run (D-378; see "Keeping the API loaded" below).
   Then, with your consent (`-GrantAppPoolSqlAccess`), the `Db.AppPoolAccess` step gives the App Pool's Windows account SQL Server access: `CREATE LOGIN` if it's missing, then `Database/Manual/02_BlueTrack_GrantAppServiceAccountAccess.sql` (read/write/execute, not `db_owner`) and `Database/Manual/08_BlueTrack_GrantAppAgentJobStart.sql` (msdb's `SQLAgentOperatorRole`, so Pull now can start the Import and Load job, D-302). See "App pool SQL access" below.
   With `-InstallSqlServerAudit`, the `Db.SqlServerAudit` step records changes to the audit log in the Windows Security log (D-295; "SQL Server Audit of the audit log" below).
   After the migration, `Db.SessionActivity` signs the procedure that lets Admin > Data Sources show what a running load is waiting on (D-337; "Seeing what a running load waits on" below).
5. **Smoke test** — calls the Deployment Info health-check endpoint and reports the result. A failure is explained by HTTP status; see "Smoke test failures" below.

## Rollback

`Claude_Docs/Design_Deployment-Methodology.md`'s rollback mechanism (Option B): formalize backup/restore rather than per-script "down" migrations.

- **`Backup-BlueTrack.ps1`** — backs up BlueTrack (and, optionally with `-IncludeMsdb`, `msdb`) to a timestamped `.bak`, verifies it with `RESTORE VERIFYONLY`, and writes a manifest (database name, timestamp, git commit) recording what it preceded. `Install-BlueTrack.ps1` calls this automatically before migrating an existing (non-fresh) database — pass `-SkipPreDeployBackup` to opt out. It also limits the backup folder to specific accounts (D-203): inheritance off, broad groups (Everyone, Users, Authenticated Users, Guests, Domain Users/Guests) removed from the folder and the backups already in it, and Modify for the SQL Server service account and, from the installer, the App Pool's account.
- **`Restore-BlueTrack.ps1`** — restores BlueTrack (and, optionally with `-RestoreMsdbFilePath`, `msdb`) from a specific backup file. Destructive (`RESTORE DATABASE ... WITH REPLACE`) — requires typing `YES` to confirm, or `-Confirm:$false` for unattended use. Only ever handles the database side: also redeploy the application build matching the backup's manifest `GitCommit`, if one was recorded.
- **`msdb` is opt-in, not automatic**, in both directions: SQL Agent job definitions (the nightly Import+Load job) live in `msdb`, which is shared by every database on the SQL Server instance. Restoring it later is instance-wide, not scoped to just BlueTrack — only do it if a job definition was actually lost.
- **What this does not solve**: there are still no per-script "down" migrations for the numbered `Database/*.sql` files — full-database restore remains the only rollback path, which is what Option B always meant.

Every phase is idempotent where it makes sense: re-running the script detects what's already there and skips it, rather than failing or duplicating (pass `-Force` to recreate the IIS pieces instead). Every step also supports `-WhatIf` to preview what would happen without doing it. Before D-168, `-WhatIf` did not reach the `BlueTrack.*.psm1` functions when the script was run from a prompt, so a "preview" really built, migrated and created IIS objects; see `Claude_Docs/Reference_Lessons-Learned.md`.

## What it deliberately does NOT do

- **Does not install SQL Server.** Verifying SQL Server connectivity is in scope; standing up the Database Engine itself is an edition/licensing decision this script won't make unattended. Install SQL Server first, then run this.
- **Does not configure a real identity provider** (SAML/OIDC) — Windows Integrated authentication works out of the box; a real IdP needs real tenant metadata entered afterward via the Identity Providers admin page.
- **Does not cut over the Secrets Store backend** — Windows DPAPI is active by default after install; switching to CyberArk CP/CCP/Conjur, Azure Key Vault, or AWS Secrets Manager happens afterward via the Secrets Store Configuration admin page.
- **Does not load real CyberArk export data** — a fresh install has empty staging tables; see `User_Docs/Admin_DeploymentRunbook.md`'s "First Data Load" section to run `usp_Import_All`/`usp_RunFullLoad` once real export files are in place.
- **Does not add per-script "down" migrations.** The rollback mechanism (see above) is full-database backup/restore, not an "undo this specific script" path — that's a deliberate scope boundary, not an oversight.
- **Is not a general upgrade tool for an existing production install** — it's built for a fresh (or fresh-ish) environment. Re-running it is safe, but it isn't a patching/upgrade pipeline.

## Usage

Run from an elevated PowerShell session, from the `Deploy` folder (the script lives there, not at the repo root):

```powershell
.\Install-BlueTrack.ps1 `
    -Environment Test `
    -SqlServerInstance "SQLSERVER01" `
    -DatabaseName BlueTrackTest `
    -SiteName BlueTrackTest `
    -Hostname bluetrack-test.company.com `
    -GenerateSelfSignedCert
```

Or unattended, via a config file. Start from `answers.sample.json`: copy it to `answers.<env>.json` (git-ignored) and edit it. Leave a setting out to be prompted for it; `SqlCredential` is always prompted and never saved. Where there is no console to prompt in (a scheduled task, redirected input), a missing answer stops the install with the parameter to add (D-331), rather than being taken as blank or "No".

```powershell
.\Install-BlueTrack.ps1 -ConfigFile .\answers.prod.json
```

Preview without changing anything:

```powershell
.\Install-BlueTrack.ps1 -ConfigFile .\answers.prod.json -WhatIf
```

### Parameters

| Parameter | Purpose | Default |
|---|---|---|
| `-ConfigFile` | JSON file supplying any of the parameters below, for unattended runs. Explicit command-line parameters win over the file. | none |
| `-Environment` | `Development` / `Test` / `Staging` / `Production` | prompted |
| `-SqlServerInstance` | SQL Server instance to connect to | prompted |
| `-DatabaseName` | Target database name | `BlueTrack` |
| `-UseWindowsAuth` | Connect via Windows Integrated Security | `$true` |
| `-SqlCredential` | SQL login (only used when `-UseWindowsAuth $false`) | prompted via `Get-Credential` |
| `-SeedTestData` | Also run `Database/Test` (DevFakeAuth/synthetic accounts) — never for Production | prompted |
| `-InstallNightlyJob` | Install the nightly Import+Load SQL Agent job | prompted |
| `-GrantAppPoolSqlAccess` | Give the App Pool's account a SQL login and the grants in `Database/Manual/02_BlueTrack_GrantAppServiceAccountAccess.sql` (`Db.AppPoolAccess` step). Only asked with Windows Integrated Security | prompted |
| `-PowerBiReaderAccount` | A Windows account or group (`DOMAIN\Name`) to give read access to the Power BI views and tables: `Db.PowerBiAccess` creates its SQL login if missing and runs `Database/Manual/09_BlueTrack_PowerBiReaderRole.sql` (role `BlueTrack_PowerBI_Reader`, D-321) | prompted (blank skips) |
| `-InstallSqlServerAudit` | Record every change to the audit log in the Windows Security log (`Db.SqlServerAudit`, D-295; see below) | prompted (default yes) |
| `-AppPoolSqlLogin` | Account to grant, overriding the one worked out from the App Pool (e.g. on a server that isn't domain-joined) | worked out |
| `-TrustServerCertificate` | Skip validating SQL Server's TLS certificate (`TrustServerCertificate=True`, and `sqlcmd -C`). Leave it unset: the default trusts it only when SQL Server is on this machine; for a remote server the certificate must then be trusted here (D-197) | worked out |
| `-AllowedFileRoots` | The only folders data feeds may read and the Deployment page's backups may be written to (`FileAccess:AllowedRoots`). Unset: any local folder, no network shares. List a share here to use it, e.g. `-AllowedFileRoots 'D:\Feeds','\\fileserver\bluetrack'` (D-197) | none |
| `-ResetIis` | Run `iisreset` after the IIS steps (`Iis.Reset`), before the smoke test. Briefly stops **every** site on the server | prompted |
| `-ImportSources` | Which CyberArk sources the nightly job imports: `Both`, `PrivilegeCloud` or `SelfHosted` (D-176). Seeds the CyberArk source settings on first install only; after that, Admin > Data Sources owns them (D-211) | prompted, if `-InstallNightlyJob` |
| `-ExportFolderPath` | Privilege Cloud export folder; only needed when `-ImportSources` includes Privilege Cloud. First install only, like `-ImportSources` — see below. Self-Hosted's PVWA settings are entered on Admin > Data Sources | prompted, if needed |
| `-SiteName` | IIS site name | `BlueTrack` |
| `-Hostname` | Site host header / binding hostname. Also gives the Site URL (`Db.SiteUrl`): `https://<Hostname>`, plus `:<HttpsPort>` unless it's 443 | prompted |
| `-HttpPort` / `-HttpsPort` | IIS bindings | `80` / `443` |
| `-CertificateThumbprint` | Existing certificate to bind (`Cert:\LocalMachine\My`). On an existing site, `-Step Iis.Site -CertificateThumbprint <new>` switches the HTTPS binding to it (to replace a certificate). It needs a Subject Alternative Name for the hostname; Chrome and Edge reject a certificate without one. | prompted; generates a self-signed cert if left blank |
| `-GenerateSelfSignedCert` | Generate a self-signed certificate instead of using an existing one — **Dev/Test only** | off |
| `-Force` | Recreate IIS Application Pool/Site/Application even if they already exist | off |
| `-SkipPrerequisiteInstall` | Report missing prerequisites but don't offer to install them | off |
| `-SkipSmokeTest` | Skip the post-install health-check call | off |
| `-BackupFolder` | Where the automatic pre-deployment backup is written, when the target database already has an existing schema | prompted only if needed |
| `-SkipPreDeployBackup` | Skip the automatic pre-deployment backup entirely | off |
| `-WhatIf` | Preview every action without performing it (standard PowerShell `SupportsShouldProcess`) | off |
| `-ListSteps` | List the steps and their saved status, then exit | off |
| `-Step` | Run only these steps (wildcards allowed, e.g. `Prereq.*`), whatever their saved status | all |
| `-StartAt` | Run this step and every step after it | none |
| `-Resume` | Run every step not yet `Completed`/`NotApplicable`, with the saved answers | off |
| `-PrerequisiteSource` | `Auto` / `Offline` / `Winget` / `Download` — see "Prerequisite installers" | `Auto` |
| `-InstallerSourcePath` | Folder of pre-downloaded installers, for servers without internet access | none |

### Steps, resume and re-run

Answers and step outcomes are saved under `Deploy/State/` (git-ignored), one pair of files per `-SiteName`:

- `answers.<SiteName>.json` — every answer given so far, written before the first step runs and again whenever a step adds one (the backup folder, a generated certificate's thumbprint). It has the same shape as `answers.sample.json`, so it also works as a `-ConfigFile`. It never holds a credential.
- `progress.<SiteName>.json` — each step's last status: `Completed`, `Failed` (with the error), `Declined` (a prerequisite you chose not to install) or `NotApplicable` (its setting was off, e.g. `InstallNightlyJob`).

```powershell
.\Install-BlueTrack.ps1 -ListSteps                       # where did it get to?
.\Install-BlueTrack.ps1 -Resume                          # carry on from the failed step
.\Install-BlueTrack.ps1 -Step Prereq.HostingBundle       # install one missing prerequisite, no y/N prompt
.\Install-BlueTrack.ps1 -StartAt Iis.AppPool             # redo the IIS phase onward
```

`-Resume`, `-Step` and `-StartAt` load the saved answers, so they don't prompt again. If `Deploy/State/` holds only one site, it's picked automatically; otherwise pass `-SiteName`. Precedence: command line, then `-ConfigFile`, then saved answers. A plain run (none of the three) starts a fresh progress record. The script only prompts for what the selected steps need: `-Step Prereq.*` asks for nothing.

### Prerequisite installers

Every installer's Authenticode signature must be valid **and** from the vendor's organisation (D-198): Microsoft Corporation for the .NET SDK, Hosting Bundle and URL Rewrite, OpenJS Foundation for Node.js (`$script:InstallerCatalog` in `BlueTrack.Prereqs.psm1`). A file signed by anyone else is refused.

`-PrerequisiteSource Auto` (the default) uses the first that applies:

1. **Offline** — when `-InstallerSourcePath` is given. For servers without internet access: download the installers on another machine and copy them into one folder.
2. **winget** — when it's on `PATH` (the .NET SDK and Node.js only).
3. **Download** — from the vendor's own release metadata: Microsoft's `release-metadata/10.0/releases.json` for the .NET SDK and Hosting Bundle, `nodejs.org/dist/index.json` for Node.js LTS, and Microsoft's fixed URL Rewrite 2.1 link. The file is checked against the SHA-512/SHA-256 hash the vendor publishes (URL Rewrite has none).

Every installer, however it was obtained, must carry a valid Authenticode signature before it runs, and its exit code is checked (3010 = success, reboot needed). After an install, the script re-runs the check and fails the step if it still doesn't pass.

#### Offline prerequisites

File names the offline lookup matches in `-InstallerSourcePath` (the newest version wins if there are several):

| Prerequisite | File name pattern | Where to get it |
|---|---|---|
| .NET 10 SDK | `dotnet-sdk-10.*-win-x64.exe` | https://dotnet.microsoft.com/download/dotnet/10.0 |
| ASP.NET Core Hosting Bundle | `dotnet-hosting-10.*-win.exe` | same page, "Hosting Bundle" |
| Node.js LTS | `node-v*-x64.msi` | https://nodejs.org/dist/ |
| IIS URL Rewrite 2.1 | `rewrite_amd64*.msi` | https://www.iis.net/downloads/microsoft/url-rewrite |

To have the hash checked as well, put a sidecar file next to the installer, `<installer>.sha512` or `<installer>.sha256`, holding the hash (a bare hash or `sha256sum`-style `<hash>  <file>` line). The IIS role and its Windows Authentication and Application Initialization role services are Windows features (`Install-WindowsFeature`) and need no installer file.

### App pool SQL access

`Database/Manual/02_BlueTrack_GrantAppServiceAccountAccess.sql` makes the audit log append-only for the app's account (D-198): it may add audit rows but not change or delete them, or run the retention purge (that runs from its own SQL Agent job). The same applies to the audit log's seals (D-295). It also gets `db_backupoperator`, for the Deployment page's backup. On an existing install, re-run `-Step Db.AppPoolAccess` to apply it.

With Windows Integrated Security, the API connects to SQL Server as the App Pool's Windows account, and nothing works until that account has a login (D-164, D-171). The account is:

| App Pool identity | SQL Server on the same machine (BlueTrack's normal single-server layout, D-09) | SQL Server on another machine |
|---|---|---|
| `ApplicationPoolIdentity` (the installer's default) | `IIS APPPOOL\<pool>`, e.g. `IIS APPPOOL\BlueTrack-AppPool`. Confirmed on two hosts (Server 2019 and 2022). | The computer account, `DOMAIN\HOSTNAME$` (standard Windows behavior; not yet tested on a BlueTrack host). |
| `NetworkService` / `LocalSystem` | `NT AUTHORITY\NETWORK SERVICE` / `NT AUTHORITY\SYSTEM` (same rule; untested). | The computer account. |
| A custom identity (gMSA or service account) | That account. | That account. |

**Trap:** with SQL Server on the same machine, SQL Server's `Login failed for user '...'` message names the *computer account* even though the connection arrives as `IIS APPPOOL\<pool>`. A login for the computer account is never matched, so the error persists after granting it (this is what D-164 and D-170 both hit). The account that needs the login is the one in the event's SID: `Get-WinEvent -FilterHashtable @{LogName='Application'; Id=18456} -MaxEvents 1 | ForEach-Object { $_.UserId.Translate([System.Security.Principal.NTAccount]).Value }`.

`Db.AppPoolAccess` works this out from the App Pool's identity and whether `-SqlServerInstance` is this machine, creates the login if it's missing and runs filled-in copies of `Database/Manual/02_BlueTrack_GrantAppServiceAccountAccess.sql` and `08_BlueTrack_GrantAppAgentJobStart.sql` for it. `-AppPoolSqlLogin` overrides the account. The installing user needs `securityadmin` (or `sysadmin`). For least privilege, a dedicated gMSA is still preferred: a computer-account grant (remote SQL Server) also covers everything else on the server running as `NETWORK SERVICE`, `SYSTEM` or an App Pool (`User_Docs/Admin_Installation.md`, section 3).

### SQL Server Audit of the audit log (`Db.SqlServerAudit`, D-295)

Runs `Database/Manual/07_BlueTrack_SqlServerAudit.sql`: a server audit to the Windows Security log of every UPDATE and DELETE on the audit log's tables, by anyone. First, when SQL Server is this machine, it does Microsoft's three Windows requirements: turns on the audit policy subcategory **Application Generated** (success and failure; `auditpol`, by its GUID), grants the SQL Server service account **Generate security audits** (`secedit`) and gives it full control of `HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Security`. The right takes effect only after SQL Server restarts, which the step does not do: it says when a restart is needed; restart SQL Server at a quiet time, then run `-Step Db.SqlServerAudit` again to check that the audit is `STARTED`. With SQL Server on another machine, that machine's administrator does the three by hand and the step only runs the script. A domain Group Policy can override the audit policy (`auditpol /get /subcategory:"Application Generated"`). Re-running is safe.

### Seeing what a running load waits on (`Db.SessionActivity`, D-337)

Runs `Database/Manual/10_BlueTrack_SignSessionActivity.sql` on every install. Admin > Data Sources shows, for an Import, Load or Snapshot still running, the procedure it's in, what its SQL Server session is waiting on and which session blocks it. Reading another session's waits needs VIEW SERVER STATE, which the app's login doesn't get: the script signs the one procedure that reads them (`dbo.usp_Get_EtlSessionActivity`, script 68) with a new certificate, removes the certificate's private key, and in `master` creates the same certificate, a login from it (it can't sign in) and `GRANT VIEW SERVER STATE` to that login. The names include the database's: `BlueTrack_<database>_SessionActivity`. It runs every time because a script that alters the procedure drops the signature. It needs a sysadmin; without one it warns and the install goes on, and the page shows the running step without its waits.

### Scheduled backups (D-200)

Set a time (and how many days of scheduled backups to keep) on **Global Application Configuration**; blank means none, the default. The API backs up the BlueTrack database into the Backup Folder at that time each day, then deletes its own scheduled backups older than the setting (files named `<database>_scheduled_<UTC time>.bak`; "Backup App" files are never deleted). The Deployment page lists recent backups and any failure. Before every backup (scheduled or **Backup App**) the API checks the Backup Folder: if a broad group can read it or a backup in it, the API removes that access when the App Pool's account may change the permissions, and otherwise refuses the backup, giving the reason in the backup history; the **Backup Folder** health check shows the same problem without changing anything (D-203).

- SQL Server writes the file as its service account, so that account needs write access to the folder; the App Pool's account needs **Modify** on it for the clean-up. Without it the backup still succeeds and the run's note says the clean-up failed.
- The folder must be local, or inside `-AllowedFileRoots` (D-197). With SQL Server on another machine the path is on that machine; the backup works but the clean-up is skipped.
- The app's SQL account needs `db_backupoperator` (`Database/Manual/02`, D-198; re-run `-Step Db.AppPoolAccess` on an existing install).

### Keeping the API loaded (`Iis.KeepAlive`, D-378)

The nightly pull, AD discovery, the data feeds and the notifications run inside the API, so only while IIS has it loaded. Preload starts it when the pool starts and after each recycle (D-332), but only while the `/BlueTrack` application has **Anonymous Authentication on** and **Require SSL off**: preload's request is anonymous and not over SSL, so either setting rejects it and the API stays down until someone opens the site. `Iis.Site` warns when it finds either; it turns Anonymous back on (BlueTrack still requires sign-in, D-162) and leaves Require SSL as it is.

`Iis.KeepAlive` covers both, and any other cause: it registers the scheduled task `\BlueTrack\<SiteName>-KeepAlive`, which runs as SYSTEM every 5 minutes and requests `https://<Hostname>:<HttpsPort>/BlueTrack/api/me` with Windows sign-in, over HTTPS. That request starts the API if it isn't running. The step runs the task once and warns, without failing the install, when its request fails. Its **Last Run Result** in Task Scheduler is 0 when the request worked and 1 when it failed; `Tools/Get-BlueTrackResourceUsage.ps1` reports it.

When it fails, run the same request from the server, in an elevated PowerShell: `Invoke-WebRequest -Uri https://<Hostname>/BlueTrack/api/me -UseBasicParsing -UseDefaultCredentials`.

- **401:** Windows refused the sign-in to the server's own host name. On a server that isn't a domain controller, the task signs in as the computer account; the loopback check or a missing HTTP SPN for the host name can refuse it. Not yet seen; tested only on the dev host, which is its domain controller.
- **A certificate error:** the server doesn't trust the site's certificate (a self-signed one, for example).

To stop it: `Disable-ScheduledTask -TaskPath \BlueTrack\ -TaskName <SiteName>-KeepAlive`. A later install registers it again.

### Data feed folders

Feed folders (and the Deployment page's backup folder) must be inside a folder listed in `-AllowedFileRoots`, which the installer writes to `FileAccess:AllowedRoots`; with none listed, any local folder is allowed and network (UNC) shares are refused (D-197). The web pages can't change this list, since the server acts on these paths as itself. The Data Sources page's feeds (D-181) are read by the API itself, so the **App Pool's account** (the table above: `IIS APPPOOL\<pool>` for a local folder, the computer account `DOMAIN\HOSTNAME$` for a share on another machine, or the gMSA) needs read access to each feed folder. The page's **Test** button checks this as that account. The installer doesn't grant folder access. After an upgrade adds `ManageDataSources`, an Admin who was already signed in sees Data Sources after **Reload My Rights** (or once their cached rights expire).

### Smoke test failures

Whenever a smoke check fails, the output ends with the two URLs it checks, so you can try them by hand in a browser on the server: **1** the API, `/BlueTrack/api/admin/deployment`, which the SPA calls at that same path (D-196) and which should return JSON (the `Invoke-RestMethod` line it prints does the same as the current Windows user), and **2** the site root, which should show the BlueTrack sign-in page or dashboard.

| Result | Meaning | What to do |
|---|---|---|
| `401` | IIS rejected the Windows login; BlueTrack wasn't reached. Seen live as `401.1` / `0x8009030e`. | Run `klist purge`, then `-Step Smoke` (that cleared it live; a stale Kerberos ticket is the likely, unconfirmed cause). If it persists with a custom App Pool identity, check SPNs and `useAppPoolCredentials` (see the install guide's gMSA section). |
| The SPA's `/api/...` calls fail with `404` (a browser on an old copy of the page) | Since D-196 the SPA calls `/BlueTrack/api/...`; the site root answers `/api/...` with a 404 on purpose. Before D-196 the root rewrote `/api/...` into `/BlueTrack`, and Windows sign-in on that path looped (`401.1`, Win32 `85`). | Reload the page (Ctrl+F5) to get the current SPA. If it persists, `Build.Web` didn't copy the new build to `-WebInstallPath`: re-run `-Step Build.Web`. |
| The site root doesn't serve the SPA | The smoke test's second check. | Check the site's physical path is `-WebInstallPath`, and re-run `-Step Build.Web,Iis.WebConfig`. |
| `403` | Signed in, but without `ViewDeploymentInfo`. | Run the installer elevated as a local administrator (the bootstrap Admin role is mapped to `BUILTIN\Administrators`), or map your group to Admin. |
| `500` | BlueTrack.Api failed; the exception is in the Application event log (`.NET Runtime`, event 1000). | The usual cause is a missing SQL login for the App Pool's account. The smoke test prints SQL Server's matching `Login failed` event if there is one, including the account the connection really arrived as when the message names a different one (see the trap above); run `-Step Db.AppPoolAccess -GrantAppPoolSqlAccess $true`. |
| No response | DNS, binding or certificate. | Check the hostname resolves here, the HTTPS binding exists, and this machine trusts the certificate. |
| `[DEGRADED] <check>` (a warning; the step still completes) | The site works, but a health check reports a problem with what it looks after, e.g. Pull and Load when the latest Import or Load failed (D-352). | Follow the check's message (for Pull and Load, Admin > Data Sources). An `[FAILED]` (Unhealthy) check does fail the step. |

When a step fails, the installer prints the command to continue with its full path and site, e.g. `& 'D:\...\BlueTrack-v1.5.4\Deploy\Install-BlueTrack.ps1' -SiteName 'BlueTrack' -Resume`. Use that line as printed: after `Update-BlueTrack.ps1`, the installer and its saved progress are in the new version's folder, and `Update-BlueTrack.ps1` itself has no `-Resume`.

### Updating to a new version (`Update-BlueTrack.ps1`)

`Update-BlueTrack.ps1` fetches a BlueTrack version from GitHub and offers to redeploy this site from it (D-192). It needs only PowerShell and HTTPS to `github.com` (the repository's source zip through GitHub's public API); git isn't needed on the server.

```powershell
.\Update-BlueTrack.ps1                                   # the latest release (must be a signed tag)
.\Update-BlueTrack.ps1 -Release v1.2.0                   # a specific release
.\Update-BlueTrack.ps1 -Branch main -AllowUnsignedBranch # a branch, for testing
.\Update-BlueTrack.ps1 -ListBranches -AllowUnsignedBranch
```

- **Signed releases only (D-199):** a release's tag must be an annotated tag signed with a key GitHub verifies; otherwise the script refuses it. It then downloads the exact commit the tag points to. A branch isn't a signed release, so it needs `-AllowUnsignedBranch` (with a warning), including the choice offered when there's no release yet.
- **Making a signed release:** register a signing key on GitHub (your account's SSH and GPG keys settings; for an SSH key choose the *Signing Key* type), tell git to use it (`git config --global gpg.format ssh` and `git config --global user.signingkey <path to the .pub>` for SSH, or `user.signingkey <GPG key id>` for GPG). Then make the release with `Tools/New-BlueTrackRelease.ps1` (D-226, `Tools/README.md`, "Making a release"): it sets `<Version>` and the release notes on a release branch and pull request, and after the merge `-Tag -Push` signs the tag (`git tag -s`), pushes it, creates the GitHub release and checks `verification.verified` (`gh api repos/<owner>/<repo>/git/tags/<tag object sha>`), which must be `true`. Confirm the GitHub settings wording when you first do this.

- **Where:** each download is extracted to its own folder in the **download folder**, e.g. `BlueTrack-v1.2.0` or `BlueTrack-main-20261009-2030`, with a `download.json` recording the branch or tag and commit. Earlier versions stay for rollback; delete old ones yourself.
- **Running it again (D-340):** for a version already downloaded, it uses that folder again when it holds the same commit (`download.json`), skipping the download, and offers its installer again with the answers already saved in that copy (it copies this site's answers only when the copy has none), so an install that stopped part-way can be picked up. A folder of that name holding another commit, or without `download.json`, still stops: delete or rename it.
- **Run it elevated.** Its downloads are later run as an administrator, so the script refuses otherwise.
- **Download folder permissions (D-235):** the script **doesn't change them by default**. It checks the folder: if its owner, or anyone who can change it (write, delete, change permissions, take ownership), isn't Administrators, SYSTEM or TrustedInstaller, it warns and names them, because the installer runs as an administrator from there (D-197); a folder made under `C:\` or a data drive's root often lets any signed-in user add files. Pass **`-LockDownFolder`** to fix that: unless the folder already passes the check, it resets the folder's permissions (`icacls /reset`), makes Administrators the owner and limits access to Administrators and SYSTEM, **contents included**. So don't point it at a folder that also holds something with its own permissions, such as the backup folder (the SQL Server service account needs access there); use a folder of its own, e.g. `D:\Installs\BlueTrack\Versions`.
- **Download folder:** the `UpdateDownloadFolder` setting in this site's saved answers (`Deploy\State\answers.<SiteName>.json`). If it isn't set, pass `-DownloadFolder` or answer the prompt once; it's saved either way.
- **Redeploy:** the script copies the saved answers into the new copy's `Deploy\State` and asks whether to run that copy's `Install-BlueTrack.ps1 -ConfigFile <those answers>`, a full install run, including the pre-deployment backup. `-RunInstaller` skips the question; otherwise it prints the command to run later.
- **Afterwards**, use the new copy's `Deploy` folder for further runs (`-Step`, `-Resume`, the next update): its `State` folder now holds this site's answers and progress.
- A copy downloaded from a version older than this script (before D-192) warns that `UpdateDownloadFolder` is an unknown setting when the installer reads the answers; that's harmless.

### Schema baseline and drift check (`Compare-BlueTrackSchema.ps1`)

The database scripts were consolidated into a six-script baseline before the first release (D-195, `Database/README.md`). Upgrading a site built from the older scripts needs nothing special: `Db.Migrate` (App/Migrator) sees the old scripts in the database's journal and records the baseline as applied instead of running it. A database that isn't up to date with the old scripts (through `51_BlueTrack_TargetsFromCyberArkAddress.sql`) is refused; update it from the `pre-sql-baseline` tag first.

`Compare-BlueTrackSchema.ps1` lists every difference between two databases on one SQL Server: tables, columns, defaults, constraints, indexes, procedures/views/functions, types, sequences, synonyms, and database roles with their permissions (not users or logins, which differ by environment). Exit code 1 when anything differs.

```powershell
# Drift check: build a reference from this repo's scripts, compare the live database with it, then drop the reference.
dotnet run --project ..\App\Migrator -- "Server=localhost;Database=BlueTrackReference;Integrated Security=true;TrustServerCertificate=true" ..\Database
.\Compare-BlueTrackSchema.ps1 -SqlServerInstance localhost -ReferenceDatabase BlueTrackReference -DifferenceDatabase BlueTrack -IgnoreComments
```

| Parameter | Meaning |
|---|---|
| `-ReferenceDatabase` / `-DifferenceDatabase` | The two databases (same instance). |
| `-IgnoreComments` | Compare procedure/view/function definitions without their comments. Use for drift checks. |
| `-IncludeData` | Also compare each table's row count and a checksum of its values (except dates, GUIDs and binary data). Only meaningful between freshly built databases. |
| `-UseWindowsAuth` / `-SqlCredential` | As for the installer. |

### The site settings file (`Db.AppSettings`, D-230)

`Db.AppSettings` writes `appsettings.Site.json` into the API folder (`-ApiInstallPath`): the connection string, `Security:EnableHsts` (on only with a trusted certificate), `FileAccess:AllowedRoots` (`-AllowedFileRoots`), and `BlueTrack:EnvironmentName` (the `-Environment` answer, shown on the Deployment page). The API always loads this file. IIS runs it as ASP.NET Core **Production**, whatever `-Environment` says, so the dev-only sign-in and OpenAPI stay off; `-Environment` only names the install folders and the environment.

- With SQL authentication the file holds the password, so its access is limited to Administrators, SYSTEM and IIS_IUSRS (D-197). Windows authentication stores no password.
- **Upgrading from before D-230:** the step removes the `appsettings.<Environment>.json` earlier installers wrote; it was never loaded unless `-Environment` was `Production`. An old `appsettings.Production.json` that holds settings the installer doesn't write is kept, with a warning naming them: move them to `appsettings.Site.json` by hand. Re-run `.\Install-BlueTrack.ps1 -Step Db.AppSettings,Iis.WebConfig` (or a full run). A site with a trusted certificate starts sending HSTS.
- `Build.Api` never overwrites the file: `dotnet publish` leaves files it didn't produce, and the API project never publishes an `appsettings.Site.json`. The file is gitignored, so a copy in `App/Api` is never committed.
- The API reads it only at startup; `Iis.WebConfig` recycles the App Pool, so run it after `Db.AppSettings`.

### The Site URL (`Db.SiteUrl`, D-224)

After `Db.AppSettings`, `Db.SiteUrl` sets `web.app_config.SiteUrl`, the address the notification emails link to pages under, to `https://<Hostname>` (with `:<HttpsPort>` unless it's 443), **only when it is empty**: a Site URL an admin set on Global Application Configuration is never overwritten (the step says which it kept). It needs script 21, so it runs after `Db.Migrate`; under `-WhatIf` it only says what it would do, without connecting. On an existing install, `-Step Db.SiteUrl` fills it in (from the saved `Hostname`/`HttpsPort` answers). The value is passed as a SQL parameter and isn't audited (the page's changes are).

### A note on the nightly Import+Load job

**D-224 (script 21):** the job has one step, `EXEC usp_RunNightlyImportLoad;`: the Import, then the Load if the Import succeeded, then the daily snapshot for Reports > Trends (`usp_RunDailySnapshot`) even when either failed, then the failure is re-raised so the job reports it. **Upgrading from before D-224:** after the Migrator has applied script 21, re-run `.\Install-BlueTrack.ps1 -Step Db.NightlyJob` to update the job to one step (a full run, e.g. after `Update-BlueTrack.ps1`, does this already when `InstallNightlyJob` is on). Until then the old two-step job keeps working, and `usp_RunFullLoad` still takes the snapshot, but a night whose Import fails gets none.

**Re-running keeps the job's history (D-375):** when the job already exists, `Db.NightlyJob` updates it in place instead of deleting and recreating it, so its run history (SQL Server Agent's, and the Import and Load section of `Tools/Get-BlueTrackResourceUsage.ps1`), a run time an admin changed and a job an admin disabled all survive an upgrade. Its step and description are rewritten; the 2:00 AM schedule is added only to a job that has no schedule. A disabled job, or one with no enabled schedule, is left as it is and the step prints a WARNING. `Database/Manual/05_BlueTrack_ScheduleAuditLogPurgeJob.sql` works the same way.

The job holds no source settings (D-211). Its Import (`usp_RunNightlyImportLoad` calls it first) is `EXEC usp_Import_Configured;`, which reads the single row in `web.cyberark_source_config` (Admin > Data Sources, "CyberArk sources") and calls `usp_Import_All`. `Database/Manual/04_BlueTrack_ScheduleImportLoadJob.sql` writes that row from three tokens (`__IMPORT_PC__`, `__IMPORT_SH__`, `__EXPORT_FOLDER__`) **only when no row exists**. If one exists, the saved settings are kept, and a WARNING is printed when they differ from the installer's answers. `Install-BlueTrackNightlyJob` (in `Modules/BlueTrack.Database.psm1`) fills the tokens in a **temporary copy** from `-ImportSources` and `-ExportFolderPath` and runs it via `sqlcmd`; the tracked file is never modified. So those answers only seed the settings on first install; change them on the page afterwards. For a Privilege-Cloud-only or Self-Hosted-only implementation, the job imports just that source and empties the other's staging tables each night. A missing Privilege Cloud export, or a Self-Hosted Direct pull that failed or is too old, still fails the job, with a message saying which.

**Upgrading an install from before D-211:** once the Migrator has applied `Database/12_BlueTrack_CyberArkSourceConfig.sql`, the old job keeps working with the values written into it, but edits on the page have no effect until the job's step is replaced. Re-run the installer with `-Step Db.NightlyJob`: it uses the saved answers, writes the row (none exists yet) and updates the job.

## Structure

```
Deploy/
  Install-BlueTrack.ps1           # entry point
  Update-BlueTrack.ps1            # download a release or branch from GitHub, then offer to redeploy from it
  answers.sample.json             # starting point for a -ConfigFile answer file
  Modules/
    BlueTrack.Prereqs.psm1        # prerequisite verification/auto-install (offline/winget/download)
    BlueTrack.State.psm1          # saved answers + step progress (Deploy/State/)
    BlueTrack.Build.psm1          # dotnet publish + npm run build
    BlueTrack.Database.psm1       # SQL connectivity, App/Migrator, appsettings.Site.json, nightly job
    BlueTrack.Rollback.psm1       # backup/restore rollback mechanism
    BlueTrack.Iis.psm1            # app pool, site, /BlueTrack Application, web.config, bindings
    BlueTrack.Smoke.psm1          # post-install health-check call
  Backup-BlueTrack.ps1            # standalone backup, outside a full install run
  Restore-BlueTrack.ps1           # standalone emergency restore
  Compare-BlueTrackSchema.ps1     # list schema (and optionally data) differences between two databases; the drift check
  Templates/
    site-web.config.template      # SPA URL Rewrite fallback rule
  Logs/                           # transcript logs from each run (git-ignored; older than 90 days removed at the start of each run, D-214)
  State/                          # answers.<SiteName>.json + progress.<SiteName>.json (git-ignored)
```

## Known limitation

Verified end to end on a real new server (DCACYBSQL01, Windows Server 2022, 2026-10-07): every step ran and the smoke test passed. That run surfaced the D-168 to D-171 fixes, and the final SQL grant was applied by hand before `Db.AppPoolAccess` was corrected (D-171), so the corrected step itself hasn't yet run on a fresh server. Not yet tested: SQL Server on a different machine from IIS.
