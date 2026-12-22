# BlueTrack: Architecture

> **Stage: Design.** How the system works **now**, at the whole-system level. Each subsystem has its own `Design_*.md`; decisions are in `Design_Decision-Register.md`. Keep this current and under about 500 lines.

## Repository layout

```
App/
  Api/          ASP.NET Core 10 Web API (C#), Dapper over SQL Server, no ORM
  Api.Tests/    xUnit -- unit, integration (against a real BlueTrackTest DB), and contract tests, one project
  Web/          Vue 3 + Vite single-page app (Composition API, Pinia, Vue Router)
  E2E/          Playwright browser tests, run against the built SPA + a real running API
  Migrator/     DbUp-based console app that applies Database/*.sql by script number (D-433)
  BlueTrack.slnx
Database/        SQL scripts run by App/Migrator: the 01-06 baseline (D-195) and later numbered changes;
                 Manual/ (run by hand: SQL Agent jobs, grants), Test/ (test-only seeds) -- see Database/README.md
Deploy/          Install/Backup/Restore PowerShell scripts and modules -- see Deploy/README.md
Tools/           Test-BlueTrack*.ps1 checks against a real install (D-219) -- see Tools/README.md
Claude_Docs/     Design_ (one per subsystem, plus the Decision Register), Planning_, Testing_,
                 Reference_ (lessons learned) and Archive_ docs
User_Docs/       Short, linear, role-based walkthroughs (Admin_*/User_*)
Published_Docs/  .docx deliverables (Installation, Dev Host Setup), refreshed when a release is created
Sbom/            CycloneDX SBOMs of the API, Migrator and web app (D-297), written by Tools/New-BlueTrackSbom.ps1 at each release
Reference/       Sample CyberArk Privileged Cloud/Self-Hosted export files (gitignored) for local dev/first load
```

## How the pieces fit together

- **Data warehouse (`dbo` schema)**: CyberArk Privileged Cloud CSV exports and a Self-Hosted PVWA read through its REST API by `App/Api/CyberArkDirect/` (Self-Hosted Direct, D-248; the only Self-Hosted source since D-278 removed the EVD) are loaded into staging tables, then transformed into `fact_account`/`fact_account_progress`/dimension tables via `usp_Import_All` and `usp_RunFullLoad`. This runs nightly via a SQL Server Agent job on a real environment. An implementation can have either source or both: set on Admin > Data Sources (seeded from the installer's `ImportSources` answer, D-211); a source that's off has its staging tables emptied (D-176). The Self-Hosted Direct pull also reads, beyond REST, classic account details and CyberArk Applications from PVWA, and the AD users of the groups that are Safe members through the configured LDAP domains (D-280 to D-282, script 48; `Design_CyberArk-Direct-Integration.md`, "Beyond REST").
- **Web application (`web` schema)**: everything the browser-facing app owns — authentication/authorization, risk exceptions, audit logging, notifications, secrets-store configuration, and the Risk Scoring inventory (Targets/Access Groups) — lives in its own schema, separate from the warehouse data it reports on.
- **API + SPA**: the API is a thin Dapper-over-SQL-Server layer (stored procedures for anything computation-heavy, e.g. risk scoring), authorization-gated per endpoint; the SPA is a conventional Vue Router + Pinia app that calls it at `/BlueTrack/api` in production (the nested `/BlueTrack` IIS Application, D-196) and at `/api` through the Vite proxy in development, with all its UI text in vue-i18n message files (`App/Web/src/locales/<locale>/<area>.json`, `src/i18n/`; D-227, `Design_Localization.md`).
- **CSV imports (`App/Api/Imports/`)**: the logic of every browser-uploaded CSV import (the risk-scoring inventories and links, applications and safe assignments) lives in `RiskScoringImportService` and `ApplicationMappingImportService`, which take parsed rows and return a result with per-row errors. The import controllers only handle HTTP (routes, permissions, templates, reading the upload), so the scheduled data feeds run the same code (`Design_Data-Sources.md`, phase 1).
- **Name patterns (D-186)**: whether a safe or account is being decommissioned, or a safe is ignored by the import, is decided only by `dbo.fn_MatchesNamePattern` (`02_BlueTrack_Baseline_EtlLoads.sql`), used by the reports' views, the account list and the nightly load alike; the settings page's helper calls it too, so they never disagree.
- **Risk Exception expiry (`App/Api/RiskExceptions/`, D-427)**: `RiskExceptionExpiryService` (in-process, hourly) rejects Active exceptions past their review date and grace period when Global Application Configuration says so, and moves their linked accounts; `ExceptionReminderDays` parses the reminder-days setting. The reminder emails are a notification check (`RiskExceptionRemindersCheck`).
- **Owners from the directory (`App/Api/Owners/`, D-436)**: `IPeopleDirectory` (`LdapPeopleDirectory`, the AD domains with Use for integration on) searches people for the owner picker and matches owner text exactly; `OwnerDirectoryBackgroundService` runs the match and refresh passes off the request path when `OwnerMatchSignal` asks (saves, imports, feed runs, after AD discovery). `web.directory_person` holds the people (`Design_Directory-Owners.md`). D-437: `Notifications/AccountOwners` emails an account's owner (an `Active` person) per type when **Email account owners** is on.
- **Dashboard filters (D-438)**: one `AccountScopeFilter` (`App/Api/Data/AccountScopeFilter.cs`) turns the `application`/`businessUnit`/`safe`/`owner` query keys into one SQL predicate (and its parameters) shared by the KPI, stage and overdue reports, the Risk Exceptions list and the Accounts list; the SPA keeps the filters in the page address (`utils/scopeFilter.js`).
- **Data feeds (`App/Api/DataFeeds/`, D-181)**: `DataFeedBackgroundService` (in-process, like AD Discovery) runs every enabled `web.data_feed` at its own times and days, or nightly at `app_config.DataFeedRunTime` when it has none (D-435); `DataFeedRunner` (singleton, one run at a time, shared with the page's Run now) reads each feed's newest matching file as the **app pool's account** and hands the rows to the import services above, recording each run in `web.data_feed_run`.
- **Security baseline (D-197)**: reading tracked data requires `ViewDashboard`; state-changing `/api` calls require `X-Requested-With: XMLHttpRequest` (`App/Api/Security/RequireApiRequestHeaderMiddleware.cs`, added by the SPA's fetch wrapper); sign-in redirects only to local paths; server-side file paths are limited by `FileAccess:AllowedRoots` (`App/Api/Security/AllowedFileRoots.cs`); browser security headers come from the site-root `web.config` template, HSTS from the API when `Security:EnableHsts`.
- **Garbage collector (D-353)**: the API runs .NET's Workstation GC (`ServerGarbageCollection` false in `BlueTrack.Api.csproj`), not ASP.NET Core's default Server GC, which keeps a heap per core: BlueTrack is one site with few concurrent users, often sharing the server with SQL Server.
- **Memory after large jobs (D-371)**: `MemoryReleaser` (`App/Api/Data/MemoryReleaser.cs`) runs one compacting, aggressive collection 5 seconds after a Self-Hosted Direct pull or a DNA import, so the job's garbage is returned to Windows rather than held by an idle worker.
- **SIEM forwarding (`App/Api/Siem/`, D-234)**: `SiemForwardingBackgroundService` (in-process, like the other background services) sends new `web.audit_event` rows to the admin's syslog collector as CEF over TCP or TLS, every 10 seconds when on (D-353). Progress is a ROWVERSION watermark in `web.siem_forwarding_state` read below `MIN_ACTIVE_ROWVERSION()` (no row skipped by a late commit), and a single-row lease there lets only one API process send. `Design_Audit-Logging.md`, "SIEM forwarding".
- **Report export (`App/Api/Reports/`, D-220)**: each report's `GET .../export?format=csv|xlsx` sits beside the report under the same policy; `ReportExportService` applies `app_config.ExportMaxRows`, writes the file (`CsvReportWriter`, `XlsxReportWriter` on ClosedXML) and the `ReportExport` audit event. Columns per report are in `ReportExports.cs`. Conventions: `Design_Application-Structure.md` (Report Export).
- **Scheduled reports (`App/Api/ScheduledReports/`, D-444)**: `ScheduledReportBackgroundService` checks every minute for due `web.report_subscription` rows; `ScheduledReportRunner` builds each by requesting the report's own export endpoint **in process** (`ReportRequestRunner`: a `DefaultHttpContext` sent through the app's request pipeline, which Program.cs captures at its start, ahead of an explicit `UseRouting`), as the subscriber with their rights as of their latest use (`web.user_rights_snapshot`), so permissions, row-level security, the export limit and the audit entry are the endpoint's own. The file goes out through `INotificationSender` (with attachments) or, over the size limit, as a link. Off in the API tests (`ScheduledReports:RunInBackground`).
- **API errors (D-194)**: 400 = invalid request, 404 = the URL's record is missing, 409 = conflicts with current state or another record. Error bodies are ProblemDetails (`detail`, plus `message`). `App/Api/Errors/` holds the global handlers: `SqlConstraintExceptionHandler` turns unhandled unique/foreign-key/CHECK violations into 409 or 400 instead of a 500 (and `BulkActionRunner` reuses its wording for skipped items); `ApiProblemException` lets code below a controller raise 400/404/409.

## Key functionality (detail)

- **Account Progress** — list/detail tracking of every account's Blueprint stage and status, with multi-layer filtering/sorting, pagination, and permission-gated editing (with pessimistic locking so two people can't edit the same account at once).
- **Risk Exceptions** — account- or application-scoped exceptions with an approval workflow, overdue-review tracking, and audit trail.
- **Risk Scoring** — a governed Target/Access Group inventory (manual CRUD or bulk CSV import, with configurable import field-mapping and a match-review queue for ambiguous matches), a computed 0–1000 risk score per account (two selectable scoring algorithms), admin-configurable risk bands, and an analyst-facing Risk Score report with a per-account contributor drill-down.
- **Audit Logging** — a searchable/filterable log of who changed what, with field-level before/after values on every tracked write.
- **Admin console** — identity providers, role/permission management, secrets-store backend configuration, notification recipients/config, credentials & LDAP, deployment/health info, and more — each screen gated by its own permission.
- **Notifications** — a general-purpose "alert the admins" framework (SMTP via a configurable relay), currently wired to warn when the DevFakeAuth development-only auth provider has been left enabled too long.

## Authentication & authorization

Windows Integrated authentication (Negotiate/Kerberos) is the primary, fully-wired identity provider. SAML2 and OpenID Connect are built as real code paths for environments that need a non-Windows IdP, but are not the default and need real IdP configuration before use. A `DevFakeAuth` provider (Development environment only) lets a developer exercise every permission path against their own local Windows account without a real domain. Authorization is entirely **permission-based** (not raw role checks) — every gated endpoint and UI element checks a specific named permission, resolved from the signed-in user's role(s).

Scoping by Safe membership (D-429): a role without **Sees all data** limits its users to the Safes they can list in the Vault, enforced by SQL Server row-level security (`web.SafeScopePolicy`) through `SESSION_CONTEXT`, which the API sets only on a scoped request's connections (`Data/DataScope.cs`, `Auth/SafeScopeResolver.cs`). Details: `Design_Authorization-Model.md`.

## Secrets storage

Individual privileged credentials this app itself needs (e.g. an SMTP or LDAP bind account) are stored via a pluggable secrets-backend abstraction — Windows DPAPI (the default, encrypt-in-place, no external dependency), CyberArk Central Credential Provider (CCP, a REST call to a configured PVWA host) and CyberArk Credential Provider (CP, a local in-process call via CyberArk's Application Password SDK), with Conjur, Azure Key Vault, and AWS Secrets Manager also present as backend implementations. Exactly one backend is active at a time, switched via the admin Secrets Store Configuration page, not by editing seed data.

## Deployment & operation overview

BlueTrack targets a deliberately simple, **single-server topology**: SQL Server and IIS co-located on the same Windows box, for every environment (Dev/Test/Staging/Prod) — no web farm, no load balancer. The built SPA (`App/Web/dist/`) is served as static files at the IIS site root; the API runs as a nested IIS Application at `/BlueTrack` via the ASP.NET Core Module, in-process (named `BlueTrack`, not `api`, since the controllers' own routes already start with a literal `api/` segment — D-163). The app assumes a domain-joined server for its default Windows Integrated auth path; SAML/OIDC/DevFakeAuth exist for environments where that doesn't hold.

Operationally:
- A **nightly SQL Server Agent job** (installed once via `Database/Manual/04_BlueTrack_ScheduleImportLoadJob.sql`, run by hand or by the installer's `Db.NightlyJob` step — never through the Migrator) imports the latest CyberArk exports and re-runs the full transform/load, including risk-score recalculation for anything marked stale. Its Import step (`usp_Import_Configured`) reads the sources, export folder, file names and EVD database from `web.cyberark_source_config`, edited on Admin > Data Sources; the job script only seeds that row when none exists (D-211).
- The **Deployment admin page** surfaces environment name/version/build time, live health checks (SQL Server connectivity, secrets-backend reachability, identity-provider configuration completeness), SQL Server backup status, and an on-demand application backup — all permission-gated, not an open `/health` endpoint.
- A handful of items are **environment-specific and must be set deliberately on every new environment** — the bootstrap admin group mapping, real IdP configuration, the active secrets backend, and (for the scheduled job specifically) the export file paths — see the Deployment Runbook's own checklist rather than assuming a fresh environment is production-ready out of the box.
- **`Deploy/Install-BlueTrack.ps1`** automates a full from-scratch deployment — prerequisite verification/install, build, database creation/migration, IIS site provisioning, and a smoke test — in one PowerShell script. See `Deploy/README.md` for exactly what it does and its explicit scope boundaries (it never installs SQL Server itself, configures a real identity provider, or loads real CyberArk data). **Not yet run end-to-end against a genuinely blank server** — reviewed and dry-run-traced only; verify on a disposable VM before trusting it for a real environment.

For the complete, authoritative version of everything summarized above, see:
- `User_Docs/Admin_DeploymentRunbook.md` — step-by-step environment stand-up/rebuild procedure
- `Claude_Docs/Design_Deployment-Methodology.md` — build/publish/IIS-deploy process
- `Claude_Docs/Design_Admin-Deployment-Management.md` — the Deployment admin page itself
- `Database/README.md` — every script, in order, with what it does

