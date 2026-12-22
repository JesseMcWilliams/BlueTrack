# Web Interface Design Document — Audit Logging

**Blueprint Progress Tracking Web Interface**

## Purpose & Scope

Auditing is a major part of this tool, not an afterthought: user logons and the actions users take in the application both need to be logged, with a full field-level record of what changed — who changed it, from what value, to what value, and when. Retention of that log is controlled by an admin, not hardcoded, via a global application configuration page. (D-10, D-11, D-12)

**Resolved 2026-08-27** (Q-26): by default, logging is scoped to **writes, logons, and approvals** — not every read/view. Logging reads is available as a configurable option, but **off by default**. This fully resolves Q-26. (D-35)

This is distinct from two things already in the schema:
- `fact_account_progress_history`, which only snapshots Stage/Status/Risk Level once daily from the ETL side — not a per-edit, per-field log of web-app activity.
- `import_log`, which only covers the ETL import/load process, not application-level user activity.

## Design Principles

- Consistent with how this project treats other governed/curated data: audit event types are a proper dimension table, not free text (see `[[bluetrack-conventions]]`: dimension tables for governed reference data, not ad hoc fields).
- The audit log itself should be effectively append-only from the application's perspective — normal application code paths write to it but never update or delete existing rows (deletion only happens through the retention/purge process described below).
- **Resolved 2026-08-27 (D-63), Q-32:** tamper-evidence is provided by **standard database access control**, not cryptographic hash-chaining. The app's service account gets insert-only grants on `audit_event`/`audit_field_change`; only the purge job's identity (D-62) can delete, and only aged-out rows. SQL Server **Ledger tables** would give engine-managed cryptographic tamper-evidence essentially for free, but require SQL Server 2022+/Azure SQL — the confirmed target is SQL Server 2017–2019, so that option isn't available. Hand-rolling hash-chained rows was considered and rejected for now: real engineering (serialized inserts, verification tooling) plus added complexity to the already-decided retention purge (D-62), which would need chain-checkpointing to delete old rows without breaking the chain — consistent with this project's pattern of deferring that kind of speculative complexity (D-52, D-33) until a concrete need arises. Revisit if a specific compliance requirement demands cryptographic proof, or if the SQL Server target ever moves to 2022+.
- Field-level diffs are captured for edits to governed data (e.g., `fact_account_progress` fields), not just a description of the action — consistent with the full field-level diff decision (D-10).
- Viewing the audit log is itself a permission-gated action (e.g., a new `ViewAuditLog` permission in `app_permission`), not open to every authenticated user by default.

## Proposed Data Model

**Illustrative starting point, not a fixed requirement** — the same caveat this project's other design docs use for a first-pass schema. Confirm table/column names against actual conventions before this becomes real DDL.

### dim_audit_event_type

| Field | Type | Purpose |
|---|---|---|
| AuditEventTypeKey | int, PK | Surrogate key |
| EventTypeName | text, unique | Logon, LogonFailed, FieldEdit, ExceptionApproved, ProviderConfigChanged, ReloadRights, plus **ExceptionReviewExtended** and **ExceptionRevoked** (added 2026-09-01, D-73 — the original catalog covered exception creation but not the workflow's other two actions, found while wiring real audit logging into the Risk Exceptions pages); later RecordViewed, BulkEdit, ExceptionImported, AccountDeleted/Undeleted, **ConnectionTest** (D-210, script 11: a Secrets Store or Credentials Test button retrieved a secret; Detail says what was asked and the outcome), **BreakGlassLogon** (D-216, script 16: a designated break-glass account signed in), **ReportExport** (D-220, script 17: a report was exported; EntityName `report`, EntityKey the report, e.g. `risk-score`; Detail the format, row count and filter/sort parameters), and **EntitlementMemberResolution** (D-232, script 24: an unresolved entitlement member was resolved or its resolution undone; EntityName `entitlement_member_resolution`, EntityKey the member ID; a `ResolutionMethod` field change) |
| Description | text | What this event type represents, for the admin screen |

### audit_event

| Field | Type | Purpose |
|---|---|---|
| AuditEventKey | bigint, PK | Surrogate key |
| AuditEventTypeKey | FK to dim_audit_event_type | What kind of event this is |
| OccurredAt | datetime2 | When the event happened |
| PerformedByUserKey | FK to app_user | **Resolved 2026-08-27 (D-59):** `app_user`, not `dim_user` — see `Design_Authentication-Architecture.md`. Who did it — the authenticated identity, not a raw provider claim |
| EntityName | text, nullable | Which table/entity was affected, if applicable (e.g. `fact_account_progress`, `risk_exception`) |
| EntityKey | text, nullable | The affected row's key, if applicable |
| SourceIpAddress | text, nullable | Client IP, if captured |
| Detail | text, nullable | Free-form context for events that aren't a field edit (e.g. "Reload Rights triggered for user X") |
| Reason | text, nullable | **New 2026-08-27** (D-51): a structured, required-when-applicable justification for an edit — e.g. why a Blueprint stage was regressed (`Design_Data-Editing-Behavior.md`). Null for edits that don't require justification. |

### audit_field_change

One row per changed field, linked to the parent event — this is what makes the log field-level rather than row-level.

| Field | Type | Purpose |
|---|---|---|
| AuditFieldChangeKey | bigint, PK | Surrogate key |
| AuditEventKey | FK to audit_event | The edit event this change belongs to |
| FieldName | text | Which column changed |
| OldValue | text, nullable | Value before the change (null for a newly-populated field) |
| NewValue | text, nullable | Value after the change (null if the field was cleared) |

### audit_config

A single (or environment-scoped) configuration row, managed through the planned global application configuration admin page.

| Field | Type | Purpose |
|---|---|---|
| AuditConfigKey | int, PK | Surrogate key (or a fixed singleton row) |
| RetentionDays | int | How long audit records are kept before purge — admin-configurable, not hardcoded (D-12) |
| LogReadEvents | bit, default 0 | Whether read/view actions are also logged, in addition to the always-on writes/logons/approvals — off by default (D-35) |
| ModifiedBy / ModifiedDate | FK to app_user / datetime | Change tracking for this admin-editable setting (D-59) |

## Retention & Purge

The retention period is set on `audit_config.RetentionDays` via the global application configuration page.

**Resolved 2026-08-27 (D-62), Q-31:** the purge runs as a **SQL Agent job** calling a stored procedure (e.g. `usp_PurgeAuditLog`) — matching the existing documented pattern for `usp_RunFullLoad` and the history-snapshot job in `02_BlueTrack_Baseline_EtlLoads.sql`, rather than introducing an application-level job scheduler this project hasn't used anywhere else.

The purge run itself is recorded in a new **`audit_purge_log`** table, mirroring the existing `import_log` pattern rather than writing the purge into `audit_event` itself (which would read recursively — an audit table logging its own deletions):

### audit_purge_log

| Field | Type | Purpose |
|---|---|---|
| PurgeBatchId | uniqueidentifier, PK | Same shape as `import_log.ImportBatchId` |
| CutoffDate | date | Records older than this were eligible for deletion, per `audit_config.RetentionDays` at run time |
| RowsPurged | int | How many `audit_event` rows were deleted |
| StartedAt | datetime2 | |
| CompletedAt | datetime2, nullable | |
| Status | text | e.g. `Started` / `Completed` / `Failed`, same convention as `import_log.Status` |
| ErrorMessage | text, nullable | |

## Admin UI Requirements

- A global application configuration page including, at minimum, the audit retention period (`audit_config.RetentionDays`).
- A searchable/filterable audit log view (by user, date range, event type, affected entity) — gated behind a `ViewAuditLog` (or equivalent) permission.
- Visibility into field-level changes for a given event, not just the top-level action description.
- **One record (D-442):** `entityKey` (with `entityName`) narrows the list and the export to one record (the viewer's **Record key:**); a record's page shows its own History from the same tables (`GET /api/history/{kind}/{key}`, `Design_Application-Structure.md`). Script 106's `IX_audit_event_Entity` (EntityName, EntityKey, OccurredAt) serves both.
- **Export (D-231):** Export CSV / Export Excel on the viewer (`GET /api/audit-log/export?format=csv|xlsx`, `ViewAuditLog`), D-220's shared export: every event the filters last applied with **Filter** match (unsubmitted form edits are ignored; the grid's paging and sort use the applied filters too), in the grid's sort, refused above Export Max Rows, and itself logged as a `ReportExport` event (EntityKey `audit-log`). Columns, as the grid: **Occurred At (UTC)**, Event Type, By, Entity (`EntityName EntityKey`), Detail. Unlike the reports' date-only rule, Occurred At keeps the time, to the second, in UTC as stored (the grid shows the same UTC value unconverted); Excel shows it `yyyy-mm-dd hh:mm:ss`. Reason and field changes (the grid's click-to-expand row) aren't exported.

## Implementation Status (added 2026-09-01, D-73)

Real audit logging is now wired in: `AuditLogger` writes to `audit_event`/`audit_field_change` from every write action across the Risk Exceptions pages and all Admin pages, and the Audit Log Viewer (search/filter by user, event type, entity, date range, plus field-level drill-down) is built against it. This was a deliberate retrofit — the user chose to wire it in immediately rather than ship the viewer as an empty shell.

**Logon auditing: resolved 2026-09-04 (D-82).** A real session concept now exists (`UserRightsCache`, a per-identity entry in `web.distributed_cache`) — a cache miss (no live resolution has happened recently for this identity) is what logs a `Logon` event, since there's no other reliable way to distinguish a real logon from a routine call without a session. Verified: three requests in a row from the same identity produced exactly one `Logon` event, not three.

**`LogReadEvents` enforcement: resolved 2026-09-04 (D-83).** Scoped to **detail views only** — GET-by-key endpoints for governed entities (Account Progress detail, Risk Exception detail), not list/search/report endpoints, to avoid flooding the log on every page load. A new `RecordViewed` event type (`04_BlueTrack_Baseline_WebSchema.sql`) is logged via `AuditLogger.LogReadIfEnabledAsync`, checked against `audit_config.LogReadEvents` on each call. If a future page adds another detail-view endpoint, it needs to call the same method explicitly — nothing enforces that automatically across new endpoints. Verified: with the flag off, no event is logged; with it on, each detail-view GET logs exactly one `RecordViewed` event, and list endpoints log nothing.

**Retention/purge: actually built 2026-09-21, roughly a month after `web.audit_purge_log` was created alongside it.** `usp_PurgeAuditLog` (`Database/06_BlueTrack_Baseline_WebLogic.sql`) was, until this pass, only ever mentioned in that table's own schema comment — a real, confirmed gap found while writing `User_Docs/Admin_OperationsGuide.md`'s day-2 content, not something this document itself had been tracking as open. Deletes `audit_field_change` rows before their parent `audit_event` rows (FK dependency) older than `RetentionDays` days (since D-234, not rows still waiting to be forwarded to the SIEM while forwarding is on; see "SIEM forwarding"), records the run in `audit_purge_log`, and no-ops with a logged `'Skipped'` status if `RetentionDays` is still unset — matching this document's own original design exactly, just built a month later than the schema that anticipated it. `Database/Manual/05_BlueTrack_ScheduleAuditLogPurgeJob.sql` schedules it nightly at 3:00 AM, following the same "never through `App/Migrator`, msdb-only" convention as `14`/`38` — see `User_Docs/Admin_OperationsGuide.md` for the operational side (checking whether it ran, what `'Skipped'` means, re-running manually).

## Tamper evidence (D-295)

Supersedes D-63's "access control only". Three layers, chosen by the user on 2026-10-21; none can stop someone with admin rights on the server, together they make a change noticed and attributable.

- **Seals** (`Database/54`, `App/Api/Audit/AuditChain.cs`). `AuditChainBackgroundService` seals new events every 10 s (D-353), one batch of up to 500 under an update lock on `web.audit_chain_state` (so one process seals at a time), reading only committed rows in `WriteVersion` order below `MIN_ACTIVE_ROWVERSION()` (an event is never sealed before its field changes; one committed late isn't skipped). Each seal (`web.audit_chain`: `ChainSeq` 1, 2, 3 ..., the event, the key ID, the hash) is HMAC-SHA256 over the previous seal's hash and the event's canonical text: `BlueTrack-audit-v1`, the key, type, `OccurredAt` (7 decimals), user, entity name and key, source IP, detail, reason and each field change, every value length-prefixed (`5:Hello`, `-` for null). The key (`web.audit_chain_key`) is 32 random bytes made on first use and stored with `ILocalSecretProtector.ProtectStored` (DPAPI, the app pool account's own scope). The app's account may insert seals, not change or delete them (Manual/02). An UPDATE to a sealed event changes its `WriteVersion` but isn't re-sealed (the sealer skips events that have a seal), and the SIEM forwarder sends the changed row again, which a SIEM shows as a second event with the same `externalId`.
- **Verify** (Audit Log page, `GET /api/audit-log/chain` and `POST /api/audit-log/chain/verify`, `ViewAuditLog`; audited as `AuditChainVerified`). Seals what is waiting, then recomputes every seal against the stored seal before it (one edited event is one problem). Problems: **Edited** (the event, a field change or the seal differs), **EventDeleted**, **SealMissing** (a gap the purge didn't record), **SealsMissingAtEnd** (fewer seals than `audit_chain_state` says were made). At most 50 are listed. The result is kept on `audit_chain_state`. The **AuditChainBroken** notification (off) runs it once a day at the digest time and emails when broken.
- **Retention.** `usp_PurgeAuditLog` deletes only sealed events (an unsealed one waits for the next night) and records each run of consecutive seals it deleted in `web.audit_chain_purged` with the last one's hash; Verify continues across exactly those runs.
- **SQL Server Audit** (`Database/Manual/07`, installer step `Db.SqlServerAudit`). A server audit to the Windows Security log and a database audit specification: UPDATE and DELETE on `audit_event`, `audit_field_change`, `audit_chain`, `audit_chain_key`, `audit_chain_purged` by `public`, plus schema object and permission changes. INSERT isn't audited (constant and sealed). Windows must allow it (Microsoft, "Write SQL Server Audit events to the Security log"): the Application Generated subcategory, *Generate security audits* for the SQL Server account (then a SQL Server restart) and full control of `HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Security`. `ON_FAILURE = CONTINUE`; `sys.dm_server_audit_status` shows whether it writes. A domain audit policy can override the subcategory.
- **SIEM forwarding** (below) is the copy kept off the server.

**Limits.** The app pool account can read the key, so someone who can run code as it (or an admin of the server) could rewrite events and re-seal them; the SIEM copy and the Security log are what remain then. Deleting the newest events with their seals and `audit_chain_state` together isn't visible in the database alone.

## SIEM forwarding (D-234)

Every new audit row can be sent to a SIEM as **CEF inside RFC 5424 syslog**, over **TCP or TLS**, configured on **Admin > SIEM Forwarding** (`ManageApplicationConfiguration`, the permission over the audit log's other settings). Script `26_BlueTrack_SiemForwarding.sql`. Code: `App/Api/Siem/` (`CefFormatter`, `SyslogFormatter`, `SyslogTransport`, `SiemForwarder`, `SiemForwardingBackgroundService`), `Data/SiemForwardingRepository.cs`, `Controllers/SiemForwardingController.cs`, `HealthChecks/SiemForwardingHealthCheck.cs`, `Web/src/views/admin/SiemForwarding.vue`.

### Message

`<PRI>1 TIMESTAMP HOSTNAME APP-NAME - MSGID - CEF:0|BlueTrack|BlueTrack|<version>|<Signature ID>|<Name>|<Severity>|<extension>`

| Part | Value |
|---|---|
| PRI | facility (setting, default 20 = local4) × 8 + syslog severity from the CEF severity: 0-3 Informational (6), 4-6 Notice (5), 7-8 Warning (4), 9-10 Critical (2) |
| TIMESTAMP | `OccurredAt`, UTC, milliseconds (`2026-10-14T19:05:03.120Z`) |
| HOSTNAME | setting; blank = this server's FQDN (RFC 5424's first choice). Printable ASCII, max 255 |
| APP-NAME | setting, default `BlueTrack` (max 48). PROCID and STRUCTURED-DATA are `-` |
| MSGID | the event type name (max 32) |
| MSG | the CEF text, UTF-8 **without a BOM** (RFC 5424's MSG-ANY), so it starts with `CEF:` |
| Device Vendor / Product | `BlueTrack` / `BlueTrack` |
| Device Version | `AboutController.ProductVersion()` (the D-226 stamp), max 31 |
| Signature ID | `dim_audit_event_type.EventTypeName` |
| Name | `dim_audit_event_type.Description` (the type name if none), max 512 |
| Severity | `web.siem_event_type_setting.CefSeverity` (0-10; no row = 5) |

| Extension key (CEF dictionary) | From |
|---|---|
| `rt` | `OccurredAt`, milliseconds since the epoch |
| `externalId` | `AuditEventKey` (lets the SIEM drop a repeat) |
| `suser` / `suid` | `app_user.DisplayName` (else `ExternalIdentifier`) / `ExternalIdentifier` (SID, `sub` or NameID) |
| `src` | `SourceIpAddress` when IPv4 (IPv4-mapped IPv6 converted); an IPv6 address goes in `c6a1` with `c6a1Label=Source IPv6 Address` (`src` is typed IPv4 in the dictionary) |
| `cs1` / `cs1Label` | `EntityName` / `Entity` |
| `cs2` / `cs2Label` | `EntityKey` / `Entity Key` |
| `cs3` / `cs3Label` | `audit_field_change` summary / `Field Changes`: `Field: "old" -> "new"; ...` (values clipped to 100), only if at most 1,000 characters; else `N fields changed: names`; else `N fields changed` |
| `reason` | `Reason` (max 1,023) |
| `msg` | `Detail` (max 1,023, the dictionary length) |

Empty fields are left out. `act` and `outcome` aren't sent: an audit row has no separate action or outcome field (a Test button's outcome is in its Detail). Escaping, per the CEF guide: header `\` and `|` with a backslash (a line break there becomes a space); extension `\` and `=` with a backslash, line breaks as `\n`/`\r`; other control characters become spaces. Values are clipped before escaping.

**Default severities** (seeded for every type that existed in script 26): Logon 3, LogonFailed 6 (written since D-285 for rejected SAML and OIDC sign-ins), FieldEdit 3, BulkEdit 4, RecordViewed 1, ExceptionApproved/ReviewExtended/Revoked/Imported 5, ProviderConfigChanged 5, ReloadRights 5, AccountDeleted/Undeleted 5, ConnectionTest 5, ReportExport 5, BreakGlassLogon 8, EntitlementMemberResolution 3, AccountClassification 3. Admin settings changes are logged as `FieldEdit`, so they share its severity; raise it if that matters more than routine edits.

**Size.** Largest message is a setting (default 8,192 bytes, which RFC 5425 says receivers SHOULD accept; minimum 2,048, which they MUST). Over it: the field-change summary becomes `(omitted: too long)`, then `msg` and `reason` are clipped to 256, then 64 characters.

### Transport and framing

- **TCP** (RFC 6587) or **TLS** (RFC 5425); no UDP. Default ports 514 and 6514 (the page switches between them).
- **Framing:** octet counting (`MSG-LEN SP SYSLOG-MSG`) by default, the only framing RFC 5425 defines and the one RFC 6587 calls reliable; **LF** (non-transparent) as a setting for collectors that want it. No message contains a raw line break (CEF escapes them), so LF framing can't split one.
- One connection per batch (up to 100 events): connect, write, close our side (TLS close_notify, then TCP FIN), wait up to 2 s for the collector to close. A refused, timed-out or reset connection fails the batch. Syslog has no acknowledgement, so data written just before a collector dies can still be lost; a failed batch is sent again whole (at least once).
- **TLS trust:** the Windows trust store with the host name checked (default); a pinned **fingerprint** of the collector's certificate, SHA-256 or SHA-1 (RFC 5425 4.2.2 end-entity matching, for a self-signed collector; written `sha-256:AB:CD...`, plain hex also accepted); or a **CA certificate** pasted as PEM, the only trust anchor (chain and host name checked). Revocation is checked online unless the box is cleared (not offered with a pin). TLS version: the operating system's (1.2 or later). There is **no "ignore certificate errors" option**, unlike SMTP's D-116 checkboxes: the pin covers the self-signed case without turning checking off.

### Delivery, ordering and the lease

- `SiemForwardingBackgroundService` runs a pass every 10 seconds (D-353), straight on while batches come back full; after a failure it waits 10 s, doubling to 5 minutes. Progress is in `web.siem_forwarding_state`, so an API restart resumes where it stopped.
- **Watermark and out-of-order commits.** `AuditEventKey` is an IDENTITY: a transaction can commit key 10 after key 11 was read, so "highest key sent" can skip 10 for good. Instead `audit_event` has a **`WriteVersion` ROWVERSION**, and the forwarder reads only rows with `WriteVersion` above the watermark and **below `MIN_ACTIVE_ROWVERSION()`**, the lowest rowversion any open transaction holds (Microsoft documents it for this kind of synchronization). Every row below it is committed and nothing new can appear below it, so the watermark (the last row handled) never passes a row still being written; the forwarder waits for it. A rolled-back row leaves no gap to wait on. Rows go out in WriteVersion order, which is key order except in that case. Cost: a long transaction that wrote audit rows (`usp_Link_FeedAccounts` inside the nightly load) holds back everything after it until it commits. `AuditLogger` now inserts an event and its field changes in one transaction, so the event never goes out before its field changes exist. Tested: `SiemForwarderTests.ARowCommittedAfterALaterOneWasWritten_IsNotSkipped`.
- **One sender.** A single-row lease (`LeaseOwner`, `LeaseExpiresAt`; at least 60 s, or 3 × timeout + 10 s) taken or renewed at the start of each pass and released on shutdown, so two app pool workers or an overlapped recycle never both send. The watermark moves only while the lease is still held and the watermark unchanged; if a send outlives the lease, the next holder may send the batch again, never skip it. Each process's owner ID is `machine:pid:guid`.
- **Per-type filter.** Types switched off are read and skipped (the watermark moves past them). All types are on by default; a type added later is forwarded at severity 5 until set. `RecordViewed` rows exist only when Log read/view events is on.
- **New events only.** Turning forwarding on (off before) sets the watermark to `MIN_ACTIVE_ROWVERSION() - 1`: everything committed then is skipped. Off then on starts again from then; nothing written while it was off is sent. Rows written by SQL (`usp_Link_FeedAccounts`) are covered, because the forwarder reads the table.
- **Retention.** `usp_PurgeAuditLog` (redefined in script 26) keeps rows above the watermark, with their field changes, while forwarding is on, however old; once forwarded, the next run deletes them. With forwarding off it behaves as before.
- **Health check** "SIEM Forwarding" (Deployment page, `Tools\Test-BlueTrackHealth.ps1`): Healthy when off; Degraded when on and the last send failed, or the oldest unsent row of a forwarded type is over 15 minutes old.
- **Test** (**Send Test Event**) sends one CEF event (Signature ID `SiemForwardingTest`, severity 1) with the saved settings, on or off, and is logged as `ConnectionTest`. Saves are logged as `FieldEdit` on `siem_forwarding_config` (the CA as subject and fingerprint, not the PEM).

### Sources

- RFC 5424, The Syslog Protocol: https://www.rfc-editor.org/rfc/rfc5424.html
- RFC 6587, Transmission of Syslog Messages over TCP: https://www.rfc-editor.org/rfc/rfc6587.html
- RFC 5425, TLS Transport Mapping for Syslog: https://www.rfc-editor.org/rfc/rfc5425.html
- Implementing ArcSight Common Event Format (CEF), chapter 1 (header, escaping, encoding): https://www.microfocus.com/documentation/arcsight/arcsight-smartconnectors-8.3/cef-implementation-standard/Content/CEF/Chapter%201%20What%20is%20CEF.htm
- Same guide, chapter 2 (extension dictionary: key names, types, lengths): https://www.microfocus.com/documentation/arcsight/arcsight-smartconnectors-8.3/cef-implementation-standard/Content/CEF/Chapter%202%20ArcSight%20Extension.htm
- The guide as PDF (version 27, SmartConnectors 24.1): https://www.microfocus.com/documentation/arcsight/arcsight-smartconnectors-24.1/pdfdoc/cef-implementation-standard/cef-implementation-standard.pdf
- MIN_ACTIVE_ROWVERSION: https://learn.microsoft.com/en-us/sql/t-sql/functions/min-active-rowversion-transact-sql

**Not verified against a real SIEM yet**: whether the collector accepts octet counting (or needs LF), parses CEF without a BOM inside RFC 5424, takes `c6a1` for IPv6 sources, and maps `suser`, `externalId`, `cs1`-`cs3` and `rt` as expected; and the TLS trust mode with the real collector's certificate.

## Open Questions

None remaining as of 2026-09-04 — Q-32 was resolved 2026-08-27 as D-63 above (superseded by D-295, tamper evidence); `LogReadEvents` enforcement scope (the last open item from the session-layer follow-ups) was resolved 2026-09-04 as D-83.

Resolved: audit scope defaults to writes/logons/approvals with reads as an off-by-default option (Q-26/D-35); break-glass alerting resolved separately as D-24 in `Design_Authentication-Architecture.md`; app-user identity resolved as D-59 in `Design_Authentication-Architecture.md`.

---
*New document added 2026-08-27, following today's decision that auditing (logons + actions, full field-level diffs, admin-configurable retention) is a major part of this tool.*
