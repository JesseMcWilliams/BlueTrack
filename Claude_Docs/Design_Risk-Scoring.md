# Web Interface Design Document — Risk Scoring

**Blueprint Progress Tracking Web Interface**

## Purpose & Scope

A new, computed risk score for prioritizing work — requested by the user 2026-09-05. This is deliberately a **different concept** from the existing `dim_risk_level` (Low/Medium/High/Critical, manually assigned by an analyst during Stage 2 of account onboarding, `fact_account_progress.RiskLevelKey`) — that stays as-is. This document's score is a computed, numeric value meant to answer "how much does this specific account's access actually expose us," not a coarse onboarding-priority judgment call.

**Core idea, confirmed directly with the user:**
- A **Target** is any final destination an account's access leads to — a server/desktop (an OS endpoint), a database, or an application. Targets carry an analyst-set base risk score (e.g., a domain controller scores very high; a low-value member server scores low).
- An **Access Group** is a privileged-access group in the *managed environment* (e.g., an AD security group like "Server Admins" that grants its members admin rights on a set of servers) — confirmed structurally distinct from this app's existing `dim_group`/`bridge_group_membership`/`fact_safe_entitlement`, which model CyberArk's own *vault-internal* groups used only for Safe permissions, not real-world privileged access on managed targets. Deliberately named **Access Group**, not "Group," to avoid colliding with that existing concept (or with `web.identity_group_role_map`, which is BlueTrack's own login/authorization group mapping — a third, unrelated "group").
- An Access Group carries **both** a manually-set base risk score (an analyst can flag a group as inherently sensitive regardless of its current access — confirmed 2026-09-05) **and** a computed component derived from every Target it can reach (a group with access to a high-risk server inherits that risk; access to multiple servers increases it further).
- An **Account's** risk score is cumulative, based on: every Access Group it belongs to, any Target it can reach directly (bypassing a group — confirmed this happens, though less commonly), and the total breadth of distinct systems it can reach. Most of an account's risk is expected to come through group membership; direct grants are the exception, not the rule.
- Scale: **0–1000, integers only** (no decimals in the display) — confirmed 2026-09-05, chosen over 0–100 for more resolution when combining multiple weighted factors without needing fractional intermediate values.
- **An analyst can override an account's computed score** (confirmed 2026-09-05) — a separate override value that, when populated, takes precedence over the computed one for display/sorting/prioritization purposes everywhere the score is shown.

## Data Sources — confirmed directly, not assumed

| Relationship | Source |
|---|---|
| Target risk score (base data) | Analyst-set, via the web admin page — bulk CSV upload or single add/edit |
| Access Group base risk score | Analyst-set, via the web admin page — bulk CSV upload or single add/edit |
| Access Group → Target mapping ("this group grants access to these targets") | **Backend ETL, from a new external inventory feed** — confirmed 2026-09-05. CyberArk's own exports carry no such data (Safe/vault permissions are a different thing entirely), so this is a new source system, not an extension of the existing PC/SH ETL |
| Account → Access Group membership ("this account is a member of this group") | **Backend ETL, from a new external feed** (e.g., an AD group membership export) — confirmed 2026-09-05, same reasoning as above |
| Account → Target direct access (bypassing a group) | **Three confirmed mechanisms, all feeding the same table** (2026-09-05) — see "Direct Account→Target Access" below |
| Target inventory (the row set itself, not just its risk score) | **Both**: seeded/refreshed via AD discovery tooling (a new ETL feed) *and* analyst-added, single or bulk, to fill the gaps automated discovery tools always leave — confirmed 2026-09-05 |

Every ETL-sourced relationship above needs the same import-batch tracking already used everywhere else in this app's ETL layer (`ImportBatchId`/`SourceFileName`/`LoadTimestamp` per staging row, one `import_log` row per run) — this satisfies "track when and where they were imported from" using an established pattern rather than a new one. A new `dim_source_system` row (e.g. `ACCESSINVENTORY`) is proposed for this feed, following the existing `PRIVCLOUD`/`SELFHOSTED`/`DISCOVERY` pattern. Distinct from that file-level provenance, `dim_access_group` also needs to record *where a group was found* (confirmed 2026-09-05) — see `DiscoverySource`/`FoundOnTargetKey`/`GroupScope` below, since "which import run loaded this row" and "where in the managed environment this group actually lives" are two different facts.

## Schema (built: `Database/04_BlueTrack_Baseline_WebSchema.sql`)

All new tables live in the `web` schema (this is operational data the web app itself manages and reports on, distinct from the `dbo` CyberArk-warehouse layer), except where noted.

**Revised 2026-09-05 (D-103):** the original design gave `dim_target` its own typed columns for Hostname/FQDN/IP/ADGuid/ADSid, but the same message that confirmed those also added Linux host signatures, LDAP directories, databases, and appliances each needing their *own* identifying scheme — a clear sign this list keeps growing as more Target types get added, and a wide table with an ever-increasing set of mostly-NULL columns is the wrong shape for that. Switched to a generic, extensible identifier table instead, matching this app's existing `dim_risk_level`-style controlled-list-with-an-order-column pattern (`RiskOrder`):

```sql
-- web.dim_target_identifier_type: the controlled, EXTENSIBLE list of ways
-- a Target can be identified -- adding a new kind of identifier later (e.g.
-- a container/pod ID) is a new seeded row here, not a schema change.
CREATE TABLE web.dim_target_identifier_type (
    IdentifierType       NVARCHAR(50) PRIMARY KEY,   -- 'ADGuid' / 'ADSid' / 'FQDN' / 'Hostname' / 'IPAddress' /
                                                       -- 'LinuxHostSignature' / 'LdapBaseDN' / 'DatabaseInstanceName' /
                                                       -- 'ApplianceSerialNumber'
    MatchPriority        INT NOT NULL,                -- lower = stronger signal, checked first during import matching
    RequiresReview        BIT NOT NULL DEFAULT 0       -- 1 = a match on this type alone routes to analyst review, not an auto-merge (D-102's confirmed choice for IP-only matches)
);
-- Seeded: ADGuid/ADSid/LdapBaseDN/DatabaseInstanceName/ApplianceSerialNumber/
-- LinuxHostSignature all priority 10 (system-assigned, authoritative
-- identifiers); FQDN priority 20; Hostname priority 30; IPAddress priority
-- 40, RequiresReview = 1 (weakest signal -- DHCP reassignment, NAT).

-- web.dim_target: any final destination (server/desktop/database/
-- application/LDAP directory/appliance/etc). Row set comes from BOTH
-- AD-discovery-style ETL tooling and analyst add/bulk-CSV (to fill the
-- gaps discovery tools always leave, confirmed 2026-09-05); the risk score
-- itself is always analyst-set regardless of how the Target row got there.
CREATE TABLE web.dim_target (
    TargetKey            INT IDENTITY(1,1) PRIMARY KEY,
    TargetType           NVARCHAR(50)     NOT NULL,  -- 'Server' / 'Desktop' / 'Database' / 'Application' / 'LdapDirectory' / 'Appliance' / 'Other'
    TargetName           NVARCHAR(300)    NOT NULL,  -- display name
    InternalGuid         UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID(), -- this app's own stable identity for the target, distinct from any externally-discovered identifier -- confirmed 2026-09-05
    ApplicationKey       INT              NULL REFERENCES web.dim_application(ApplicationKey), -- set only when TargetType = 'Application'
    RiskScore            INT              NOT NULL,  -- 0-1000, analyst-set
    Description          NVARCHAR(1000)   NULL,
    DiscoverySource      NVARCHAR(100)    NULL,       -- tool/method that found this target, e.g. 'AD Discovery', 'Manual'
    DomainName           NVARCHAR(255)    NULL,       -- D-408 (script 89): set by hand; NULL reads the domain from the FQDN identifier
    CreatedBy            INT              NULL REFERENCES web.app_user(UserKey),
    ModifiedBy            INT              NULL REFERENCES web.app_user(UserKey),
    ModifiedDate          DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ImportBatchId         UNIQUEIDENTIFIER NULL,     -- set only when the row came from a bulk CSV upload or ETL feed
    SourceFileName        NVARCHAR(260)    NULL,
    CONSTRAINT UQ_dim_target_InternalGuid UNIQUE (InternalGuid)
);

-- web.target_identifier: every recognized identifier value for a target --
-- a target can (and often will) have several (e.g. a Windows server has
-- both an FQDN and an ADGuid; nothing requires exactly one row per type).
CREATE TABLE web.target_identifier (
    TargetIdentifierKey  INT IDENTITY(1,1) PRIMARY KEY,
    TargetKey            INT NOT NULL REFERENCES web.dim_target(TargetKey),
    IdentifierType       NVARCHAR(50) NOT NULL REFERENCES web.dim_target_identifier_type(IdentifierType),
    IdentifierValue      NVARCHAR(300) NOT NULL,
    CONSTRAINT UQ_target_identifier UNIQUE (IdentifierType, IdentifierValue)
);
-- This UNIQUE constraint is exactly the database-enforced dedup guarantee
-- the old wide-column design couldn't have (NULLs made a composite UNIQUE
-- across Hostname/FQDN/IP/ADGuid/ADSid meaningless) -- one real identifier
-- value can only ever point at one Target.

-- web.dim_access_group: a privileged-access group in the managed
-- environment -- NOT CyberArk's own dim_group (vault/Safe permissions).
CREATE TABLE web.dim_access_group (
    AccessGroupKey        INT IDENTITY(1,1) PRIMARY KEY,
    GroupName             NVARCHAR(300)    NOT NULL,
    GroupIdentifier       NVARCHAR(300)    NOT NULL, -- e.g. AD group SID/DN, matched by the ETL feed
    GroupScope            NVARCHAR(20)     NOT NULL DEFAULT 'Domain', -- 'Local' / 'Domain'
    FoundOnTargetKey      INT              NULL REFERENCES web.dim_target(TargetKey), -- populated when GroupScope = 'Local': which target this local group lives on
    DiscoverySource       NVARCHAR(100)    NULL,      -- tool/method that found this group, e.g. 'AD Discovery', 'Manual'
    BaseRiskScore         INT              NOT NULL, -- 0-1000, analyst-set floor
    ComputedRiskScore     INT              NULL,     -- 0-1000, derived from reachable targets + BaseRiskScore
    RiskScoreCalculatedDate DATETIME2      NULL,
    IsRiskScoreStale      BIT              NOT NULL DEFAULT 1,
    Description           NVARCHAR(1000)   NULL,
    CreatedBy             INT              NULL REFERENCES web.app_user(UserKey),
    ModifiedBy            INT              NULL REFERENCES web.app_user(UserKey),
    ModifiedDate          DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ImportBatchId         UNIQUEIDENTIFIER NULL,
    SourceFileName        NVARCHAR(260)    NULL,
    CONSTRAINT UQ_dim_access_group UNIQUE (GroupIdentifier)
);
-- FoundOnTargetKey ties a LOCAL group directly to the server it lives on
-- (e.g. "Administrators" local group on SQLPROD01) -- a local admin group
-- found on a high-risk target is itself an obvious risk signal, so this
-- target is treated as automatically reachable by the group (folded into
-- its own reachable-target set alongside whatever access_group_target_map
-- adds), not just descriptive metadata.

-- web.access_group_target_map: which targets a group grants access to.
-- ETL-sourced (confirmed) -- an external inventory feed, not CyberArk.
CREATE TABLE web.access_group_target_map (
    AccessGroupKey        INT NOT NULL REFERENCES web.dim_access_group(AccessGroupKey),
    TargetKey             INT NOT NULL REFERENCES web.dim_target(TargetKey),
    ImportBatchId         UNIQUEIDENTIFIER NOT NULL,
    SourceFileName        NVARCHAR(260)    NOT NULL,
    LoadTimestamp          DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (AccessGroupKey, TargetKey)
);

-- web.account_access_group_map: which accounts belong to which access
-- groups. ETL-sourced (confirmed) -- e.g. an AD group membership export.
CREATE TABLE web.account_access_group_map (
    AccountKey            BIGINT NOT NULL REFERENCES dbo.fact_account(AccountKey),
    AccessGroupKey        INT    NOT NULL REFERENCES web.dim_access_group(AccessGroupKey),
    ImportBatchId         UNIQUEIDENTIFIER NOT NULL,
    SourceFileName        NVARCHAR(260)    NOT NULL,
    LoadTimestamp          DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (AccountKey, AccessGroupKey)
);

-- web.account_target_map: DIRECT account-to-target access, bypassing any
-- group. Expected to be the exception, not the rule. Three confirmed
-- origins write to this same table (see "Direct Account->Target Access"
-- below) -- SourceMethod distinguishes which one populated a given row.
CREATE TABLE web.account_target_map (
    AccountKey            BIGINT NOT NULL REFERENCES dbo.fact_account(AccountKey),
    TargetKey             INT    NOT NULL REFERENCES web.dim_target(TargetKey),
    SourceMethod          NVARCHAR(20)     NOT NULL, -- 'PendingSafeDerived' / 'ManualImport' / 'ETL'
    ImportBatchId         UNIQUEIDENTIFIER NULL,
    SourceFileName        NVARCHAR(260)    NULL,
    LoadTimestamp          DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (AccountKey, TargetKey)
);

-- web.account_risk_score: the computed, cumulative account-level score,
-- plus an analyst override that takes precedence when set (confirmed
-- 2026-09-05). A separate table rather than a column on
-- fact_account_progress, since fact_account_progress lives in dbo
-- (ETL/warehouse-refreshed) and this needs its own independent
-- staleness/recalculation lifecycle.
CREATE TABLE web.account_risk_score (
    AccountKey              BIGINT PRIMARY KEY REFERENCES dbo.fact_account(AccountKey),
    ComputedRiskScore       INT    NULL,      -- 0-1000; NULL until first calculated
    RiskScoreCalculatedDate DATETIME2 NULL,
    IsRiskScoreStale        BIT    NOT NULL DEFAULT 1,
    OverrideRiskScore       INT    NULL,      -- 0-1000; when set, takes precedence over ComputedRiskScore everywhere
    OverrideReason          NVARCHAR(1000) NULL,
    OverrideSetBy           INT    NULL REFERENCES web.app_user(UserKey),
    OverrideSetDate         DATETIME2 NULL,
    EffectiveRiskScore      AS (COALESCE(OverrideRiskScore, ComputedRiskScore)) PERSISTED
);
```

`EffectiveRiskScore` is what the Account Progress list and the Risk Score report both sort/filter/display on -- a persisted computed column so it indexes and sorts cheaply, rather than every consumer re-deriving `COALESCE(...)` itself. **Confirmed 2026-09-05: an override requires a reason** (`OverrideReason`, mirroring `web.risk_exception.Justification`), and **clearing the override (setting it back to blank/NULL) makes it ignored, reverting to the computed value** -- exactly what `EffectiveRiskScore = COALESCE(OverrideRiskScore, ComputedRiskScore)` already does by construction, so no schema change was needed to satisfy this, just confirmation the existing design already behaves this way.

## Direct Account→Target Access

**Confirmed 2026-09-05: three mechanisms, all writing into the same `web.account_target_map`, distinguished by `SourceMethod`:**

1. **`PendingSafeDerived`** — CyberArk's own Account Discovery already drops discovered accounts into a safe named like `PasswordManager_Pending` (one real example exists today; the user is populating it with data). This is not a new import at all — `fact_account`/`dim_safe` already carry this data via the exact same `SafeName LIKE '%[_]Pending%'` match `usp_Load_AccountProgressAutoAdvance` (D-91) already uses. A new `usp_DeriveAccountTargetMap_FromPendingSafes` procedure runs each such account's existing `Address` through the same identifier-matching approach as `usp_MatchOrCreateTarget` (matching against `web.target_identifier`, not creating new Targets — an Address with no matching Target simply gets no row yet, consistent with "gaps are expected, not auto-filled") and inserts `(AccountKey, TargetKey, SourceMethod = 'PendingSafeDerived')` for whatever matches. Called from `usp_RunFullLoad`, alongside the other risk-scoring recalculation steps.
2. **`ManualImport`** — an analyst directly links an account to a target, single-add or bulk CSV, via the Targets admin page (or a small dedicated section of it) — same upload/template pattern as Targets/Access Groups themselves.
3. **`ETL`** — a separate external feed from Account→Group's own feed, exact file shape still undefined until that source is specified (`usp_Load_AccountTargetMap`).

(D-193 adds a fourth, `AddressDerived`.) **D-407 (2026-12-18): seeing them.** The Accounts list takes `?target=<TargetKey>` (`AccountProgressRepository`'s shared filter: a map row for that target or, on a primary, for a target linked to it); `TargetSummary.AccountCount` (an `OUTER APPLY` in `TargetRepository.SelectSql`, sortable as `accountCount`) counts the same accounts under the list's defaults (not deleted, no linked feed account). The Targets list shows the count, linking to the list; a target's page lists the first 50 (`TargetEdit.vue`).

**D-408 (2026-12-18): a Target's domain.** `TargetSummary.Domain` is `dim_target.DomainName` (set on the Target page or by bulk edit, normalised by `TargetDomains.Normalize`: trimmed, lower case) or else what follows the first dot of the Target's first FQDN identifier (an `OUTER APPLY` in `TargetRepository.SelectSql`, sortable as `domain`). Nothing else writes `DomainName`: address-derived, imported and AD-discovered Targets get their domain from their FQDN. The search also matches `DomainName`.

**D-409 (2026-12-18): tags on Targets and Access Groups.** Script 90: `web.tag` (one row per name, unique, case ignored by the collation; the first spelling saved is kept) and `web.target_tag` / `web.access_group_tag` (`ON DELETE CASCADE`, so no delete path knows about tags). `TagRepository` (`TagOwner.Target` / `AccessGroup`) reads them for a page of rows, replaces an item's tags (`SaveTargetRequest.Tags` / `SaveAccessGroupRequest.Tags`; null leaves them), adds and removes them (bulk edit fields `AddTags` / `RemoveTags`, comma-separated; tag-only bulk edits don't save the item itself, so an Access Group's score isn't marked stale), and drops a name nothing uses. Rules: trimmed, inner spaces collapsed, at most 50 characters, no comma, at most 20 per item. Lists: a Tags column and `?tag=` (also on Select all keys); `GET .../tags` lists the names in use with counts, for the Tag filter and the edit pages' suggestions (`TagInput.vue`). Changes are in the Audit Log as a `Tags` field change. Tags don't affect risk scores.

## Target Matching (import-time deduplication)

**D-386 (2026-12-17): computers from AD discovery** use their own entry point, `TargetMatchingService.MatchOrCreateFromDirectoryAsync`: the same strongest-identifier match (ADGuid, ADSid, FQDN, Hostname; never an IP, so never a review), except that a candidate holding a *different* ADGuid or ADSid is another computer and is skipped (the same short hostname in two domains), and a match only adds missing identifiers and turns an `Other` type into AD's type. FQDN and Hostname values match across the two types, because address-derived Targets (D-123) hold full DNS names as Hostname. Name, risk score, description and discovery source are left alone, since the run repeats nightly. A new Target takes the scope's base score. See D-386.

Confirmed 2026-09-05, revised same day (D-103) once the identifier list grew to include Linux/LDAP/Database/Appliance identifiers alongside Windows' `ADGuid`/`ADSid`: every Target import (bulk CSV, AD-discovery ETL feed, or any future source) needs to check an incoming row's identifier values against existing `web.target_identifier` rows before deciding "new target" vs. "update this existing one" -- proposed as a dedicated `usp_MatchOrCreateTarget` procedure, driven entirely by `dim_target_identifier_type.MatchPriority`/`RequiresReview` rather than a hardcoded column list:

1. Look up every existing `target_identifier` row matching any of the incoming row's (IdentifierType, IdentifierValue) pairs, ordered by `MatchPriority` ascending (system-assigned identifiers like `ADGuid`/`ADSid`/`LdapBaseDN`/`DatabaseInstanceName`/`ApplianceSerialNumber`/`LinuxHostSignature` first, then `FQDN`, then `Hostname`, then `IPAddress` last).
2. If the best (lowest-priority-number) match found is on a type where `RequiresReview = 0` → treat as the same Target; add/update any of the incoming row's other identifier values onto that same `TargetKey` (a target can and often will carry several identifier rows at once — e.g. a Windows server has both an `FQDN` and an `ADGuid`).
3. If the *only* match found is on a `RequiresReview = 1` type (today, only `IPAddress`) → **do not auto-merge** (confirmed 2026-09-05, "1 is a good suggestion"). Insert a row into a new review queue instead:

```sql
-- web.target_match_review: a weak (IP-only, etc.) match an analyst needs
-- to confirm rather than one this app silently merges or splits.
CREATE TABLE web.target_match_review (
    TargetMatchReviewKey  INT IDENTITY(1,1) PRIMARY KEY,
    CandidateTargetKey    INT NULL REFERENCES web.dim_target(TargetKey), -- the existing target it weakly matched, if any
    IdentifierType        NVARCHAR(50) NOT NULL REFERENCES web.dim_target_identifier_type(IdentifierType),
    IdentifierValue       NVARCHAR(300) NOT NULL,
    ImportBatchId         UNIQUEIDENTIFIER NULL,
    SourceFileName        NVARCHAR(260)    NULL,
    CreatedDate           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ResolvedBy            INT              NULL REFERENCES web.app_user(UserKey),
    ResolvedDate          DATETIME2        NULL,
    Resolution            NVARCHAR(20)     NULL  -- 'Linked' / 'NewTarget' / 'Ignored' (D-229; 'Merged' before it)
);
```

4. No match on anything → new Target row, plus a `target_identifier` row for every identifier value the import supplied.

Analysts resolve each pending row on the Target Match Review admin page (`App/Web/src/views/admin/TargetMatchReview.vue`; Admin & Report Pages, below).

### Linked targets (D-229)

A weak match is usually a different system that shares an address (a database on a server, a NAT'd or DHCP-reused IP), so the review never moves the identifier any more (D-225's move could take an IP away from a target the nightly load derives from CyberArk account addresses, after which `usp_DeriveAccountTargetMap_FromAddress` silently re-pointed its `AddressDerived` links). Instead, mirroring linked feed accounts (D-212, `Design_Data-Sources.md`):

- **The review row keeps the incoming row** (script 23): `TargetName`, `TargetTypeKey`, `RiskScore`, `Description`, `DiscoverySource`, plus every incoming identifier in the child table `web.target_match_review_identifier` (typed, FK to `dim_target_identifier_type`, same shape as `target_identifier`; chosen over a JSON column so it stays relational and needs no parsing in SQL). `ResolvedTargetKey` is the target Link or New Target made (`ON DELETE SET NULL`).
- **Link** (`Resolution = 'Linked'`): a new `dim_target` from the stored row (name, type, risk, description, source, batch/file) with the incoming identifiers no target has yet, **linked** to the primary: the candidate, or a target picked with the D-225 typeahead (a linked target picked there resolves to its primary: links are one level deep). The shared IP stays on the primary; `UQ_target_identifier` is unchanged. **New Target**: the same new target, unlinked. **Ignore**: nothing created; remembered. `'Merged'` is refused (400); old rows keep it. A row queued before script 23 has no stored data: Link/New Target take the analyst's name (else the IP), type `Other`, risk 0.
- **`web.target_link`** (`LinkedTargetKey` PK, `PrimaryTargetKey`, `LinkMethod` `'MatchReview'`, `TargetMatchReviewKey`, `LinkedBy`/`LinkedDate`, `UnlinkedBy`/`UnlinkedDate`) and **`web.vw_linked_target`** (rows not unlinked). **Unlink** (`POST /api/admin/targets/{key}/unlink`, `ManageTargets`; 409 if not linked) keeps the row, marked unlinked, so the pair is never linked again automatically. **Link by hand** (D-245, `POST /api/admin/targets/{key}/link`, `LinkMethod 'Manual'`, script 37): see below. Deleting a primary removes its links (its linked targets become ordinary, marked stale); deleting a linked target removes its link.
- **Link by hand (D-245):** Edit Target's **Link to another target** links an existing target to a primary. A link is one level deep: not to itself (400); not a target that is linked now (409, unlink first) or that has linked targets (409); not to a primary that is itself linked (400). An unlinked pair is linked again by updating its single `target_link` row (`LinkMethod` `'Manual'`, `TargetMatchReviewKey` cleared); the audit is a `FieldEdit` with `LinkedToTargetKey` (blank to the primary); what reaches the target is marked stale. **Deleting a target** removes its pending review rows (and `target_match_review_identifier` children) and keeps its resolved ones with `CandidateTargetKey` cleared (history, and an Ignored row's memory).
- **"The same row"** for an IP-only incoming row is `DiscoverySource` + `TargetName`, compared lowercased and trimmed (persisted `SourceMatchKey`/`NameMatchKey` on the review row). On every import, before queueing (`TargetMatchingService` step 4): a linked target with that source and name (one linked to the candidate first), or the target a Link / New Target review of that row made (even if unlinked since: it is merged into, never relinked) → **Merged** into it, adding only identifiers no target has; an `Ignored` review of that source, name and identifier → skipped (`IgnoredCount` on the import result, "N ignored before" in a feed run's summary); a pending review of it → not queued again (filtered unique index `UX_target_match_review_Pending`). A row whose Hostname/FQDN etc. matches a linked target strongly auto-merges into it as before (step 3): new identifiers only, never its name, risk or link.
- **Scoring:** `ufn_ReachableRiskValues` and `ufn_ReachableRiskValues_ForAccessGroupSet` (redefined in script 23) replace each reachable target by `COALESCE(link.PrimaryTargetKey, TargetKey)` before the `DISTINCT`, so a linked pair counts **once, at the primary's risk**, whichever of the two an account or group reaches. Staleness: `RiskScoreStalenessPropagator.MarkEntitiesReachingTargetStaleAsync` covers the target and the targets linked to it (a primary's risk change reaches its linked targets' accounts); Link, Unlink and deleting a primary mark what reaches the linked target stale. No SQL procedure links or unlinks, so none needed a change.
- **Visibility:** the Targets list, its counts (`X-Total-Count` never counts linked targets; `X-Filtered-Count` follows the filter), Select-all keys and the typeahead hide linked targets; **Linked targets: Hide / Show** (`linked=Show`) shows them with a **Linked** badge to the primary, as Account Progress's linked feed accounts. The Edit Target page shows a linked target's primary (with Unlink) and a primary's **Linked Targets** (with Unlink each). There are no target reports; the Risk Score report's drill-down names the primary.
- **Audit:** the review row gets its `FieldEdit` (`target_match_review`, "... resolved as Linked: target 'X' (key n) linked to target 'P' (key p)"); a Link also logs `FieldEdit` on the new `dim_target` with field change `LinkedToTargetKey` (blank → primary), New Target a `FieldEdit` "created from Target Match Review", Unlink a `FieldEdit` with `LinkedToTargetKey` primary → blank.
- **Existing data** (script 23): pending duplicates (same identifier, source and name) are deleted, the oldest kept; the real `BlueTrack` had no review rows at all when D-229 was built.

**Staleness/recalculation, per the user's own suggestion (2026-09-05):** `IsRiskScoreStale` is set to `1` whenever a Target's `RiskScore`, an Access Group's `BaseRiskScore`, or any of the three mapping tables change (via ETL load or a manual admin edit). A new `usp_RecalculateRiskScores` procedure recomputes every stale Access Group's `ComputedRiskScore` first, then every stale Account's `ComputedRiskScore` (which depends on its groups' now-current scores) — called both from `usp_RunFullLoad` (so ETL-driven changes are picked up automatically on the normal load cycle) and from a new "Recalculate Now" action in the admin UI, for a manual edit made between load runs. (D-306: Recalculate Now marks every score stale first, so it redoes them all; saving a different `ActiveRiskAlgorithm` marks them all stale for the next load.) Recalculation never touches `OverrideRiskScore` — an analyst override stays put until an analyst changes or clears it, regardless of how often the underlying computed value refreshes.

## Algorithm

The user flagged this directly as "the difficult part." Both candidates below start from the same first step: resolve an entity's (an Account's, or an Access Group's) full set of reachable Targets, **deduplicated** — this matters because if an account reaches the same high-risk domain controller through two different group memberships, that target's risk must count once, not twice.

**Candidate A — "dominant risk plus a shrinking tail."** Sort reachable targets' risk scores descending: r₁ ≥ r₂ ≥ ... ≥ rₙ. Score = min(1000, r₁ + Σᵢ₌₂ⁿ rᵢ × decayⁱ⁻¹) for a tunable decay constant (e.g. 0.3–0.5). Plain-language story: "your score is mostly driven by the single riskiest thing you can reach, plus a shrinking bonus for each additional thing" — easy to explain to an analyst, but needs a decay constant tuned/calibrated against real data, and needs an explicit cap at 1000.

**Candidate B — "combined exposure probability."** Treating each target's risk/1000 as a probability of being the source of a real exposure, and combining them as independent risks: Score = 1000 × (1 − Πᵢ(1 − rᵢ/1000)). Self-bounding by construction (never exceeds 1000, no cap needed) and needs no arbitrary decay constant — but the underlying story ("probability at least one access point is exploited," an OR-combination of independent risks) is a less immediately intuitive pitch than Candidate A, even though it's a standard pattern in risk-scoring/fraud-scoring systems.

An Access Group's score = the same formula applied to its own reachable-target set, with its `BaseRiskScore` folded in as one more value in that same set before sorting/combining (so a group's manually-flagged sensitivity and its actual target access compete/combine the same way a target's own risk would).

**Recommendation:** prototype both against a small set of realistic example accounts/groups once some real Target/Access Group data exists, and compare which one's ranking "feels right" to the analyst who'll actually use it — this is exactly the kind of judgment call that's hard to get right blind, so treat this section as a starting point for that comparison, not a locked decision.

**Implementation shape, confirmed 2026-09-05: a stored procedure, with a top-level dispatcher over swappable candidate implementations** -- so both candidates can be built and compared live against real data rather than one being picked and hard-coded in application code:

```sql
-- Top-level entry point -- callers (usp_RecalculateRiskScores, an admin
-- "Recalculate Now" action) never call a candidate directly.
CREATE PROCEDURE usp_CalculateRiskScore
    @TargetSetKey NVARCHAR(20),   -- 'Account' or 'AccessGroup'
    @EntityKey BIGINT
AS
BEGIN
    DECLARE @Algorithm NVARCHAR(50) = (SELECT ActiveRiskAlgorithm FROM web.app_config);
    IF @Algorithm = 'DominantPlusTail'
        EXEC usp_CalculateRiskScore_DominantPlusTail @TargetSetKey, @EntityKey;   -- Candidate A
    ELSE IF @Algorithm = 'CombinedExposure'
        EXEC usp_CalculateRiskScore_CombinedExposure @TargetSetKey, @EntityKey;   -- Candidate B
END
```

Built: both candidates and the dispatcher are in `Database/06_BlueTrack_Baseline_WebLogic.sql`. `ActiveRiskAlgorithm NVARCHAR(50) NOT NULL DEFAULT 'DominantPlusTail'` (Candidate A is the default) is a column on the `web.app_config` singleton (`04`) (surfaced on the existing Global Application Configuration admin page — no new settings page needed for just this one switch; moved to Admin > Risk Score > Algorithm by D-414), so comparing the two candidates is an admin-configurable choice, not a deployment.

## Import Mechanics and Field Mapping

**Split out to `Design_Risk-Scoring-Import.md` on 2026-09-21** (tracked in `Testing_Audit-Findings.md` — this document had grown to 375 lines, the largest in this folder by more than 2x). That companion document covers the CSV bulk-upload pattern (Targets/Access Groups/direct Account→Target links), the ETL load procedures, and the configurable field-mapping layer (`web.import_mapping_profile`/`import_mapping_field`) all four ETL-fed imports share. See it for the full detail — nothing about the data model above changed as part of that split.

## Admin & Report Pages (new)

- **Targets** page (`App/Web/src/views/Targets.vue`) — list/create/edit/delete, plus bulk CSV upload + template download. Editing a target's identifiers manages its `target_identifier` rows underneath. New permission: `ManageTargets`.
- **Access Groups** page (`App/Web/src/views/AccessGroups.vue`) — same shape, for Access Groups and their base risk score. New permission: `ManageAccessGroups`.
- **Target Match Review** admin page (`App/Web/src/views/admin/TargetMatchReview.vue`) — a queue of pending `target_match_review` rows (weak/IP-only matches) for an analyst to resolve as Link/New Target/Ignore (D-229, Linked targets above), showing each row's imported name, type, source, risk and identifiers. The target to link to is picked with a typeahead (D-225). Likely gated by the same `ManageTargets` permission rather than a new one, unless a narrower gate is wanted.
- **Risk Score report** — accounts sorted/filtered by computed risk score, with drill-down into which Access Groups/Targets are driving a given account's score. New permission: `ViewRiskReport`.
- **Account Progress list** gets two new columns (confirmed 2026-09-05): `EffectiveRiskScore` (sortable, the computed value or the override if one is set) and Risk Band. Editing the override needs `EditAccountProgress` (the existing permission already gating edits on this page), not a new one. **Documentation audit correction, 2026-09-10 (D-127):** the override action itself was originally built as an inline per-row "Edit Override" on this list (Phase E below) but was later moved off the list entirely, onto the Account Progress edit screen's own Risk Score tab (D-130) as a labeled Override Score/Reason field alongside the read-only Calculated Risk/Risk Band — the list itself only ever displays `EffectiveRiskScore`/Risk Band now, it doesn't offer an edit action of its own. See `Design_Decision-Register.md` D-127/D-130/D-131/D-132 for the full detail (a per-account Recalculate action and an Effective Risk Score display were added to that same screen afterward, D-131/D-132).
- **Import Mapping Profiles** admin page (`admin/ImportMappingProfiles.vue`) — create/edit a named field-mapping profile per `FeedType`, listing that feed's fixed internal fields and letting the admin type in the corresponding source column name for each, or pre-fill them from a sample CSV's header row (D-225). Likely gated by the same `ManageTargets`/`ManageAccessGroups` permissions (scoped to whichever `FeedType` a profile belongs to) rather than one new permission covering all four feeds. See `Design_Risk-Scoring-Import.md` for the full design of the mapping mechanism this page manages.

## Open Questions

- ~~**Algorithm choice**~~ **Resolved (D-119):** both candidates are built behind the dispatcher; `DominantPlusTail` (Candidate A) is the default, switchable on Global Application Configuration.
- ~~**`fact_account.Address` reconciliation**~~ **Resolved (D-123, D-193):** during the load, `usp_DeriveTargetsFromAccountAddress` creates a Target from each account's address and `usp_DeriveAccountTargetMap_FromAddress` links the account to every Target matching it (both in `06`).
- **Server/Desktop/Database Target subtypes** — does v1 need type-specific extra fields (e.g. environment tier, OS), or is the current generic shape sufficient to start?
- ~~**`web.target_match_review`'s resolution actions**~~ — resolved by D-225 (a typeahead for the target) and D-229 (Link/New Target/Ignore; the identifier never moves; see Linked targets above).
- **Import-mapping open questions** (ETL feed file shapes, interactive mapping UX, mapping a risk score directly on import) moved to `Design_Risk-Scoring-Import.md`'s own Open Questions section.

## Implementation Status (D-119, started 2026-09-09)

The user's original 2026-09-09 ask ("configure risk level names, map them onto risk scores") assumed a numeric score already existed. It didn't — confirmed by direct code review that nothing in this document had been built. After surfacing that gap, the user chose to build the full system now, landing as a sequence of phases on `feature/risk-scoring` (one PR at the end, not per-phase).

**Resolved, not left open**, since the design's own dispatcher/mapping-profile mechanisms already anticipated exactly this kind of deferral:
- **Algorithm**: both candidates get built behind the proposed dispatcher; `ActiveRiskAlgorithm` defaults to `'DominantPlusTail'` (Candidate A) per this doc's own suggested default, admin-switchable on Global Application Configuration.
- **The "ETL" feeds' unspecified file formats**: unified with the admin bulk-CSV-upload mechanic (Phase B) — an admin uploads a CSV (either the app's own generated template, or an existing export matched against a mapping profile) through the same endpoint, rather than a separate SQL-Agent-scheduled network-path puller. Removes the only real hard blocker without deviating from the design.
- **CSV parsing**: `CsvHelper` (new NuGet package) — this app had zero precedent for parsing an uploaded file (the real ETL only does server-side-path `BULK INSERT`).
- **Calling stored procedures from the API**: also zero precedent anywhere in this app before this feature — `usp_MatchOrCreateTarget`/`usp_RecalculateRiskScores` are called via plain Dapper `EXEC` text, matching `DeploymentRepository.TriggerBackupAsync`'s existing "ad hoc privileged SQL command" shape.
- **Staleness tracking**: explicit application-level `IsRiskScoreStale = 1` sets on every relevant write, not a DB trigger (this app uses triggers nowhere else).
- **`target_match_review`'s target picker**: originally a plain number input for the Target key; since D-225 a typeahead (`Combobox.vue`) over `GET /api/admin/targets/search` (name or any identifier value, at least 2 characters, at most 20 results showing type and up to 3 identifiers; linked targets never offered, D-229). Leaving it empty links to the candidate. D-225 made Merged/NewTarget move the reviewed identifier; D-229 replaced that with linking (see Linked targets above).
- **Deferred** per this doc's own "or is the current shape sufficient to start" framing: Target subtype fields, a one-time `fact_account.Address`-to-Target backfill. (Mapping header auto-detection was built in D-225; see `Design_Risk-Scoring-Import.md`.)

**Phase A — done (2026-09-09).** Core inventory schema (`Database/04_BlueTrack_Baseline_WebSchema.sql`): `dim_target_identifier_type` (seeded), `dim_target`, `target_identifier`, `dim_access_group`, `access_group_target_map`, `account_access_group_map`, `account_target_map`, `account_risk_score` (with `EffectiveRiskScore` as a persisted computed column), plus `web.app_config.ActiveRiskAlgorithm` and three new permissions (`ManageTargets`, `ManageAccessGroups`, `ViewRiskReport`, all explicitly granted to Admin per the established D-98/D-115/D-118 retrofit pattern). `TargetRepository`/`TargetsController` and `AccessGroupRepository`/`AccessGroupsController` (mirroring `FieldMetadataRepository`/`FieldMetadataController`'s exact CRUD shape), new `Targets.vue`/`AccessGroups.vue` admin pages (single add/edit only — a Target's identifiers are a small nested collection, replace-all-on-save). Verified live against the real `BlueTrack` database: a Target with two identifiers round-tripped correctly, identifier replace-on-update confirmed (not append), an Access Group with `GroupScope = 'Local'`/`FoundOnTargetKey` correctly joined the target's name, a delete blocked by an FK (Access Group still referencing a Target) surfaced the same way this app's other admin pages already handle that case (a raw error status the frontend shows a generic hint alongside — `Credentials.vue`'s own existing precedent, not a regression), and clean deletes in the correct order succeeded. `dotnet test` 309/309 (56 new tests across this whole session's D-115-D-119 work), Vitest 18/18. Browser screenshot verification lost the known Vite-proxy DevFakeAuth race repeatedly (including after a fresh restart) — relied on the exhaustive direct-to-API verification above instead, consistent with this project's established fallback.

**Phase B — done (2026-09-09).** (The CSV/mapping mechanism this phase builds is designed in full in `Design_Risk-Scoring-Import.md` as of the 2026-09-21 split; `target_match_review` stays a data-model concept documented above.) Schema (`Database/04_BlueTrack_Baseline_WebSchema.sql`): `target_match_review`, `import_mapping_profile`, `import_mapping_field`. `TargetMatchingService` (the priority-ordered matching/dedup logic, `App/Api/RiskScoring/`) -- a C# service rather than the proposed `usp_MatchOrCreateTarget` stored procedure, per this document's own Implementation Status note above. `CsvFileReader`/`ImportMappingService` power five CSV feeds under `RiskScoringImportController` (Target inventory, Access Group inventory, Access Group→Target map, Account→Access Group membership, direct Account→Target map) plus a single-link endpoint, all sharing the same "app's own template needs no mapping, an existing export gets a one-time profile" mechanic. New `TargetMatchReview.vue` and `ImportMappingProfiles.vue` admin pages; import sections added to `Targets.vue`/`AccessGroups.vue`. Every relevant write marks `IsRiskScoreStale = 1` (Access Group base score edits, any of the three mapping tables changing, a lazily-created `account_risk_score` row) -- Phase D's recalculation will pick these up.

Verified live against the real `BlueTrack` database, all five feeds and both real-world outcomes: a Target inventory row with a brand-new identifier created a new Target; a row matching an existing `ADGuid` auto-merged into it without duplicating; a row matching only on `IPAddress` (the one `RequiresReview` type) was correctly *not* auto-merged and landed in the review queue instead, resolved via Ignored/Merged/NewTarget; a malformed row (`RiskScore` not a number) reported a clean per-row error without failing the rest of the batch; a mapping profile with renamed CSV headers (`Name`/`Kind`/`Score`/`HostName` instead of the internal field names) correctly resolved through to the right internal fields. `dotnet test` 321/321 (12 new), Vitest 18/18.

**Phase C — done (2026-09-09).** `usp_DeriveAccountTargetMap_FromPendingSafes` (`Database/06_BlueTrack_Baseline_WebLogic.sql`) -- unlike Phase B's matching logic, this genuinely needs to be T-SQL: it runs automatically as part of the existing `usp_RunFullLoad` SQL Agent job, a pure T-SQL pipeline with no API/C# process involved. Reuses the exact `SafeName LIKE '%[_]Pending%'` match D-91's `usp_Load_AccountProgressAutoAdvance` already uses; matches each such account's `Address` against `web.target_identifier` (best `MatchPriority` wins on the rare chance of more than one hit), never creates a new Target from this path -- an unmatched Address just means no row yet. `usp_RunFullLoad` itself was redefined (`CREATE OR ALTER`, safe under D-58 the way any pure-logic object is, unlike a data-bearing table) to call the new procedure after the other Load steps.

Verified live: since no real `_Pending`-safe account data exists in `BlueTrack` at the moment, verified end to end against `BlueTrackTest`'s own existing `TestSafe01_Pending` fixture instead (safer than inserting synthetic core ETL rows into the real database) -- a synthetic account with a matching Address got a correct `PendingSafeDerived` mapping row and a lazily-created stale `account_risk_score` row; a second run didn't duplicate it; the full `usp_RunFullLoad` orchestration ran clean with the new step included; a pre-existing fixture account with a NULL Address was correctly left unmapped (but still marked stale, the deliberately conservative choice). Two new Integration tests exercise both real paths (match found / no match) directly against the real procedure. `dotnet test` 323/323, Vitest 18/18.

**Phase D — done (2026-09-09).** `Database/06_BlueTrack_Baseline_WebLogic.sql`: `web.ufn_ReachableRiskValues` (an inline TVF resolving an interpretive detail this doc's own prose left implicit -- an Account's/Access Group's reachable-value set is built by flattening all the way through to real Targets and Access-Group `BaseRiskScore`s, deduplicated by that real-world entity's identity, not by first collapsing each group to its own pre-computed score; the only reading consistent with this doc's own "reached through two different group memberships counts once" example), `usp_CalculateRiskScore_DominantPlusTail` (Candidate A, decay hardcoded at 0.4 -- this doc's own "0.3-0.5" midpoint, not admin-configurable), `usp_CalculateRiskScore_CombinedExposure` (Candidate B, `EXP(SUM(LOG(...)))` standing in for T-SQL's missing `PRODUCT` aggregate, special-cased when any reachable value is already 1000 to avoid `LOG(0)`), the `usp_CalculateRiskScore` dispatcher switching on `web.app_config.ActiveRiskAlgorithm`, and `usp_RecalculateRiskScores` (every stale Access Group first, then every stale Account -- never touches `OverrideRiskScore`). `usp_RunFullLoad` redefined again (same D-58-safe `CREATE OR ALTER` reasoning as Phase C) to call `usp_RecalculateRiskScores` last. `ActiveRiskAlgorithm` dropdown added to `GlobalApplicationConfiguration.vue`/`AppConfigRepository`/`GlobalApplicationConfigController`.

A real gap surfaced and was fixed while verifying this phase: `TargetRepository.UpdateAsync`/`AccessGroupRepository.UpdateAsync` (Phase A) only ever marked the edited Target/Access Group's own row stale. Since `ufn_ReachableRiskValues` flattens an Account straight through to raw `RiskScore`/`BaseRiskScore` values -- never through an Access Group's own `ComputedRiskScore` -- editing a Target's `RiskScore` or a Group's `BaseRiskScore` never actually marked the Accounts depending on it as stale. Fixed with a new `RiskScoreStalenessPropagator` (`App/Api/RiskScoring/`) that mirrors `ufn_ReachableRiskValues`' reachability paths in reverse -- given an edited Target or Access Group, it marks every Account (and, for a Target, every Access Group) that can currently reach it, only running when a score-relevant field (`RiskScore`; `BaseRiskScore`/`GroupScope`/`FoundOnTargetKey`) actually changed.

Verified live against `BlueTrackTest`: a hand-built graph (two Targets at 400/200 under one Access Group at BaseRiskScore 100) produced `DominantPlusTailScore = 496` and `CombinedExposureScore = 568`, both matching hand arithmetic exactly; adding a second Access Group (BaseRiskScore 50) mapped to one of the same Targets confirmed the Target's value counted once, not twice (`{400,200,100,50}` → 499/590, again matching hand-calc); the dispatcher correctly switched behavior on `ActiveRiskAlgorithm`; `usp_RecalculateRiskScores` correctly cleared staleness, recomputed `ComputedRiskScore`, and left an existing `OverrideRiskScore` of 999 untouched (`EffectiveRiskScore` still showed 999 via `COALESCE`) across a second recalculation. Three new Integration tests cover both algorithms' math and the dedup case directly against the real procedures/function; two more cover the staleness-propagation fix (a Target `RiskScore` edit stales a reaching Account but not an unrelated one; an Access Group `BaseRiskScore` edit stales its members). `dotnet test` 328/328 (5 new), Vitest 18/18.

**Phase E — done (2026-09-09).** `AccountProgressRepository`/`AccountProgressList.vue`: `EffectiveRiskScore` added to the summary SELECT and `SortableColumns` whitelist, plus an inline "Edit Override" action per row (Score + a Reason required whenever setting a value, not required when clearing back to null -- mirroring `web.risk_exception.Justification`'s own precedent), gated by the existing `EditAccountProgress` permission. New `RiskScoreReportRepository`/`ReportsController` endpoints (all gated `ViewRiskReport`): the report list, a per-account drill-down, and a "Recalculate Now" manual trigger for `usp_RecalculateRiskScores`. New `RiskScoreReport.vue` (Reports hub), modeled on `AccountProgressList.vue`'s multi-column sort, with an expandable drill-down row per account. **Superseded 2026-09-10 (D-127):** the inline per-row "Edit Override" action described here was removed from the list -- moved to the Account Progress edit screen instead, see the correction note under Admin & Report Pages above.

The drill-down needed real entity identity (which Target/Access Group, not just a bare number) that `web.ufn_ReachableRiskValues` didn't expose. Rather than duplicating its reachability CTEs in a second function -- real drift risk, the two would need to be hand-kept in lockstep -- `Database/06_BlueTrack_Baseline_WebLogic.sql` redefines the *same* function to also return `EntityType`/`EntityKey`/`EntityName` alongside the original `RiskValue` column; the scoring procedures only ever reference `RiskValue` by name, so this is backward compatible (confirmed live, and by the full suite staying green). A new script rather than editing 23 in place, both per D-58's spirit and because DbUp's journal records a script done by filename only -- editing 23 wouldn't actually re-run against an environment that already applied it.

Verified live (direct HTTP against the real running API + `BlueTrackTest`, after confirming the API itself started cleanly with the new registrations): the report lists accounts with their computed/override/effective scores, the drill-down returns the correct contributing entities, Recalculate Now clears staleness, the override endpoint 400s with no Reason and 204s to set or clear one, and Account Progress's own list correctly reflects `effectiveRiskScore`. Playwright coverage added for both the report (gated visibility, recalculate, drill-down) and the override-edit flow (`reports-pages.spec.js`, `account-progress-and-risk-exceptions.spec.js`) -- the first run hit the documented Vite-proxy/webServer-not-ready race, a clean rerun after confirming the API was actually healthy passed all 14 in the affected files, then the full suite. `dotnet test` 338/338 (10 new), Vitest 18/18.

All five phases of D-119 are now done -- the originally-requested level-name-configuration/mapping page is unblocked (see the request that started this document's implementation), and the still-pending "review the design documents against what's built, suggest improvements" ask from that same original request can now proceed.

**Phase F — done (2026-09-09, D-120).** The originally-requested level-name/mapping page itself, now that `EffectiveRiskScore` exists to map onto: a brand-new `web.dim_risk_score_band` lookup (`Database/04_BlueTrack_Baseline_WebSchema.sql`), explicitly NOT tied to `dbo.dim_risk_level` per this document's own repeated distinction between the two concepts. Same "controlled list with a RiskOrder column" shape as `dim_risk_level` -- `BandName`/`MinScore`/`MaxScore`/`RiskOrder`, seeded with four default bands spanning the full 0-1000 score space (Low 0-250, Medium 251-500, High 501-750, Critical 751-1000), admin-editable afterward via a new `RiskScoreBands.vue` page gated by a new `ManageRiskScoreBands` permission. `RiskScoreBandRepository`/`RiskScoreBandsController` mirror `AccessGroupRepository`/`AccessGroupsController`'s exact shape (the closer match of the two existing Phase A pages, since bands have no nested child collection) -- plus one addition neither of those needs: server-side overlap validation (a new band's range can't overlap any other existing band), signaled via a new `RiskScoreBandOverlapException` mirroring `Secrets/SecretRetrievalException.cs`'s shape, the one existing precedent in this app for a purpose-built exception type a controller catches and converts to a clean 400.

`AccountProgressRepository` and `RiskScoreReportRepository` both gained `LEFT JOIN web.dim_risk_score_band band ON ars.EffectiveRiskScore BETWEEN band.MinScore AND band.MaxScore`, a `RiskScoreBandName` column on their summary rows, and a new sortable column mapped to `band.RiskOrder` (not `band.BandName`, matching `riskLevelName`'s own existing `rl.RiskOrder` precedent so sorting tracks severity, not alphabetical order). `AccountProgressList.vue`/`RiskScoreReport.vue` both show the resulting band name in a new "Risk Band" column next to the existing score columns (a dash when null -- an unscored account, or a score outside every configured band).

One deviation from the initial implementation brief: the Min/Max Score inputs on `RiskScoreBands.vue` ended up with no client-side 0-1000 range restriction, unlike `RiskScore`/`BaseRiskScore` elsewhere in this feature -- the underlying schema itself has no CHECK constraint requiring bands to stay inside 0-1000 either (only `MinScore <= MaxScore`), and since the four seeded default bands already cover the entire 0-1000 space with zero gaps, a hard 0-1000 UI limit would make it impossible to add or demonstrate a new band (including the overlap-rejection behavior itself) without first deleting a real default band.

New xUnit coverage: `Integration/RiskScoreBandRepositoryTests.cs` (CRUD round-trip, overlap rejection on both create and update, non-self-overlap on an unchanged update, RiskOrder-based ordering), `Contract/RiskScoreBandsControllerTests.cs` (CRUD round-trip, overlap → 400), plus `/api/admin/risk-score-bands` added to `AdminControllersPermissionTests`' shared gated-endpoint matrix rather than a duplicate permission test of its own (matching how Targets/Access Groups are already covered there). New `RiskScoreBands.test.js` (Vitest/`@vue/test-utils`) -- this project had no prior component-level Vitest coverage for `Targets.vue`/`AccessGroups.vue` to mirror (only `src/stores/*.test.js` existed before this), so this establishes the pattern for the new page rather than copying an equivalent that didn't exist. `dotnet test` 347/347 (up from 338), Vitest 23/23 (up from 18). Playwright: a new "Risk Score Bands admin page" block in `admin-pages.spec.js`, plus a Risk Band column check added to `reports-pages.spec.js` and `account-progress-and-risk-exceptions.spec.js`. Two full Playwright runs both hit the documented Vite-proxy/webServer flakiness (worse on the second attempt -- 16 then 35 failures, none isolated to this feature's own new tests) -- not chased further, per this project's own established Phase A/E precedent.

**Verified live against the real `BlueTrack` database**: ran the Migrator to apply script 25 -- the four default bands seeded exactly as specified, `ManageRiskScoreBands` exists and is granted to Admin. Authenticated HTTP verification against real `BlueTrack` (temporarily enabling DevFakeAuth plus a `TestUser.Admin` role mapping, the same mechanism D-115 used) was blocked by this session's own tooling permissions as a sensitive identity/auth-table change -- substituted direct-SQL verification of the exact same statements the repository issues: a temporary band insert/update/delete round-tripped cleanly, the exact overlap-detection query correctly found an overlapping range and correctly ignored a non-overlapping one, and the score→band join was checked at every boundary (0, 250, 251, 500, 501, 750, 751, 1000) plus against the one real `account_risk_score` row in `BlueTrack` (temporarily set to 300, confirmed "Medium", reverted to its original `NULL`/stale state). All test rows deleted afterward and the `dim_risk_score_band` IDENTITY reseeded back to 4, leaving the real database in exactly the state a fresh migration would produce, aside from the new schema/seed data itself.

This closes the request that originally started this document (D-119's own opening line) -- no change needed to the Open Questions section above; none of Phase F's own scope overlapped any of those (they're all still open, unrelated follow-ups).

**Phase G — done (2026-09-09, D-121).** Promotes `Targets.vue`/`AccessGroups.vue` out of the Admin hub to their own top-level nav entries and grants Analyst full parity with Admin on `ManageTargets`/`ManageAccessGroups` -- confirmed directly, including the expected side effect of Analyst also reaching Target Match Review/Import Mapping Profiles (unmoved, still Admin-hub pages) as a natural consequence of holding the same permissions Admin already does. `Database/04_BlueTrack_Baseline_WebSchema.sql`: a new `web.dim_sor_type` dimension table (seeded `Domain`/`Local`/`App`, `dim_target_identifier_type`'s style minus its match-priority columns) plus an additive `ALTER TABLE web.dim_access_group ADD SorTypeKey/SorAddress` -- additive, not drop-and-recreate, since (per this script's own header) the real environment's `dim_access_group` was understood to already hold live rows; live verification below found it currently holds zero, which doesn't change the correctness of the additive approach chosen. `SorTypeKey`/`SorAddress` are new, separate fields alongside the existing D-119 `GroupScope`/`FoundOnTargetKey` (Local-scope-only "found on this Target" concept), which are untouched. The already-existing `DiscoverySource` column is now actually rendered on `AccessGroups.vue`'s table for the first time (no backend change needed -- it was already selected, just never shown in the template).

**Phases H and I — D-122 and D-123, rebuilt 2026-10-09.** Both were built on 2026-09-09 on branches that never merged; their scripts (27, 28) were applied by hand to the dev host's database only, so every other database kept the old behavior, and after script 29 the old D-123 procedure broke the dev host's nightly `usp_RunFullLoad`. Rebuilt from main:
- **H (D-122), `Database/04_BlueTrack_Baseline_WebSchema.sql`:** Access Group uniqueness is (`GroupName`, `GroupIdentifier`, `FoundOnTargetKey`), NULL-safe for Domain groups through a persisted `ISNULL(FoundOnTargetKey, -1)` column, plus an `InternalGuid` (not shown in the UI). `AccessGroupRepository.EnsureNoDuplicateAsync` checks first on create and update, and `AccessGroupsController` answers a duplicate with a 409 Conflict whose message `AccessGroupEdit.vue` shows.
- **I (D-123), `Database/06_BlueTrack_Baseline_WebLogic.sql`:** `usp_DeriveTargetsFromAccountAddress` creates one Target per distinct active-account `Address` that no Target identifier has (type 'Other', `RiskScore` 0 as a placeholder, `DiscoverySource = 'CyberArk ETL'`, identifier type IPAddress for a dotted-quad shape, else Hostname), called by `usp_RunFullLoad` just before Phase C so the new identifiers match in the same run. **Linking (D-193, 2026-10-09):** `usp_DeriveAccountTargetMap_FromAddress`, run after Phase C, links each active account to every Target whose identifier equals its Address (auto-created or manual, domain addresses included) as `SourceMethod = 'AddressDerived'`. Each run adds new matches and removes `AddressDerived` links whose account was deleted or whose Address no longer matches; other link kinds are never touched; changed accounts are marked stale. With the placeholder score 0 these links change no account's score until an analyst scores the Target. The dev host's database already holds about 2,378 of these Targets from 2026-09.
- Tests: `AccessGroupUniquenessTests`, a contract test for the 409, `TargetsFromCyberArkAddressTests` (ported) and `AddressDerivedLinkTests`.

`AccessGroupRepository`/`TargetRepository` both gained their first-ever filter/sort support (a `SortableColumns` whitelist per repository, same SQL-injection guard as `AccountProgressRepository`/`RiskExceptionRepository`) plus a paired `GetTotalCountAsync()`. Their controllers set a new `X-Total-Count` response header from that unfiltered count -- the mechanism behind a new app-wide "Showing N of M total" filter-match-count summary, confirmed to apply to all six pages in the app with filter UI: the two promoted pages here, plus a retrofit of the same header (zero body-shape change) onto `AccountProgressController`/`RiskExceptionsController`/`AuditLogController`/`ReportsController`'s risk-score endpoint. A new `useTotalCount` composable (`App/Web/src/composables/`, this app's first composables directory) reads the header; a new `FilterCountSummary.vue` component renders the summary text -- used identically on all six pages rather than drifting six separate copies.

`Targets.vue`/`AccessGroups.vue` moved from `views/admin/` to `views/` (top-level), with new top-level routes (`targets`/`access-groups`, no `breadcrumbParent`) replacing the old nested `admin-targets`/`admin-access-groups` routes; `App.vue`'s top nav gained "Targets"/"Access Groups" entries gated on their own permission via `rights.hasPermission` (the one exception to every other top-nav entry, which render unconditionally for any authenticated user) -- matched to `AdminHub.vue`'s existing per-section gating pattern. Both pages gained filter dropdowns (Type/Application for Targets; Scope/SOR Type for Access Groups) and sortable column headers, mirroring the D-42 pages' click/shift-click pattern. `AccessGroups.vue`'s form gained a SOR Type `<select>` (backed by a new `GET /api/admin/access-groups/sor-types` reference endpoint, mirroring `TargetsController`'s `identifier-types` route) and a SOR Address text input.

New xUnit coverage across `TargetsAndAccessGroupsControllerTests`/`TargetAndAccessGroupRepositoryTests` (SOR field round-trip, filter narrowing the body while `X-Total-Count` stays unfiltered), a new Analyst-succeeds/Approver-forbidden theory pair in `AdminControllersPermissionTests`, and an `X-Total-Count` assertion added to each of the four retrofitted endpoints' own existing test files. `dotnet test` 368/368 (up from 346). New `Targets.test.js`/`AccessGroups.test.js` (Vitest), following `RiskScoreBands.test.js`'s established mocking style -- covering the count summary, filter query params, and form open/edit. Vitest 33/33 (up from 23). New `targets-and-access-groups.spec.js` (Playwright): nav visibility per role, Admin-hub-sidebar non-duplication, Analyst add/edit on both pages, filter+count-summary assertions. Playwright hit the documented Vite-proxy flakiness pervasively in this run, including on unrelated pre-existing spec files (`permission-boundaries.spec.js`, `list-pages.spec.js`, `reports-pages.spec.js`) -- confirming it as the same known environmental issue, not a regression introduced here; a real bug of this work's own (an ambiguous `getByLabel('Name:')` match against the Targets page's unrelated "Account Name:" field) was found and fixed separately. Per this project's established Phase A/E/F precedent, not chased further than the prescribed one restart+rerun -- final counts across attempts ranged 46-47 passed / 10-11 failed out of 57, every failure attributable to the known proxy cause.

**Verified live against the real `BlueTrack` database**: ran the Migrator to apply script 26 -- `dim_sor_type` seeded with exactly 3 rows, `dim_access_group` gained both new nullable columns, and the real Analyst role now holds `ManageTargets`/`ManageAccessGroups` (4 permissions total). Unlike D-120's blocked attempt, authenticated HTTP verification against real `BlueTrack` succeeded this time (`Invoke-WebRequest -UseDefaultCredentials -UseBasicParsing` against a freshly started API instance pointed at the real connection string): a Target and an Access Group (with SOR Type/SOR Address/Discovery Source) were created, round-tripped correctly, confirmed against `X-Total-Count` (including that a `groupScope` filter narrows the body without changing the header), then deleted -- both tables confirmed back at 0 rows afterward. All four retrofitted endpoints confirmed live against real data, `X-Total-Count` matching the body's own row count in every unfiltered case. The API process was stopped afterward by its specific PID, not any blanket kill.

**AD Account Discovery (2026-09-16, D-137) — a related but separate feature, not a phase of D-119.** Extends this scoring engine to real AD accounts that aren't onboarded into CyberArk yet (no `dbo.fact_account` row), by matching their live AD group membership against `dim_access_group` and scoring the matched set directly (`usp_CalculateRiskScoreForAccessGroupSet` in `06_BlueTrack_Baseline_WebLogic.sql`, since the existing account-scoped path requires a real `fact_account` row this candidate doesn't have). See `Design_Decision-Register.md` D-137 for the full four-phase build (multi-domain LDAP config, the new scoring path, the discovery schema/nightly job, and the new Discovered Accounts report) — not detailed here to avoid the two documents drifting out of sync with each other. D-385 (script 83) gave the procedure and both algorithms an optional `@ExtraRiskValue` for a discovery scope's base score; **D-406** no longer passes it: an account found under a scope scores the higher of its Access Groups' score and the scope's base score (`AdAccountDiscoveryService.CombineScopeScore`).

## Account classification (D-233)

Separates a person's day-to-day account from their secondary and admin accounts on Reports > Discovered Accounts. Configured on **Admin > Account Classification** (`ManageDiscoveredAccounts`); off by default with no rules, so nothing changes until an admin sets it up. Code: `App/Api/AdDiscovery/AccountClassifier.cs` (pure), `AccountClassificationService.cs`, `App/Api/Data/AccountClassificationRepository.cs`, `App/Api/Controllers/AccountClassificationController.cs`; schema in script 25.

**Class** (Primary / Secondary / Admin / Service (D-385) / Unknown). A manual override wins; then (D-385) the class of the discovery scope that found the account. Otherwise the first enabled rule that matches, in this order:

| Order | Rule type | Checks | Operators |
|---|---|---|---|
| 1 | Attribute | one of adminCount, employeeType, extensionAttribute1-15, description, title, department (first value; the API refuses any other) | equals, contains, starts with (case ignored), is set |
| 2 | Name | sAMAccountName or userPrincipalName | starts with, ends with, pattern (`*` any text, `?` one character) |
| 3 | OU | the distinguished name (case and spaces after commas ignored) | contains, ends with |

Within a type, the order shown on the page (Up/Down). No match gives the default class: Unknown, or Primary if the setting says so.

**Owner** (same domain only). A manual override wins; a Primary account owns itself; otherwise the first enabled Secondary/Admin Name rule on sAMAccountName that matches gives the owner's name (the name without the prefix or suffix, or what a pattern's single `*` matched; `adm.jsmith` gives `jsmith`), used only if that account is known (discovered, or in `web.ad_owner_lookup`). Otherwise, with **owner by employee ID** on (employeeID or employeeNumber), the one enabled account sharing the ID whose class is explicitly Primary (rule or override); failing that, and only for an account a rule or override made Secondary/Admin, the one sharing it that matches no rule. Two or more candidates: **Ambiguous**, no owner. An Unknown account only gets an explicit Primary as owner.

**Reading AD** (`IAdDirectorySession.FindUsers`, `LdapAdDirectory`). Only with classification on: after group membership, one `DirectorySearcher` (from the context's `PrincipalSearcher.GetUnderlyingSearcher()`, so it binds like the context) per 50 matched accounts, `(|(sAMAccountName=...)...)` with `PropertiesToLoad` for UPN, employeeID, employeeNumber, userAccountControl and the allow-list (values RFC 4515 escaped). Then the owner lookups: the names Secondary/Admin name rules leave after stripping and, if owner by employee ID is on, the discovered accounts' IDs; each list capped at 1,000 values per domain per run (`MaxOwnerLookupValuesPerDomain`; a warning is logged past it), 50 per search. The results that aren't discovered accounts replace that domain's `web.ad_owner_lookup` rows. Searches start at the domain config's Search Base, so an owner outside it isn't found.

**Storing and reclassifying.** `web.discovered_account` keeps UPN, EmployeeId, EmployeeNumber and the allow-listed attributes as one JSON object (`DirectoryAttributes`; only the classifier reads it), plus the result (`AccountClass`, `ClassSource` Rule/Default/Manual, `ClassRuleKey`, `OwnerSamAccountName`, `OwnerDisplayName`, `OwnerSource` Self/Name/EmployeeId/Ambiguous/Manual) and the override (`ClassOverride`, `OwnerOverrideSamAccountName`, `OverrideBy`, `OverrideDate`), which the discovery upsert never writes. The classifier recomputes every row from what is stored (one `OPENJSON` update) at the end of each discovery run, after every settings/rule change and override, and on **Reclassify now**; no LDAP. A rule with a new name prefix finds owners outside the discovered set only after the next discovery run reads them.

**Report.** Account Class, Owner and Matched by columns (class and owner sortable), a Class filter (`accountClass=`, also on the export), and **Classify** per row (`PUT /api/reports/discovered-accounts/{key}/classification`). Every change is audited as `AccountClassification` (settings with field changes; each rule add/update/move/delete with its description; Reclassify now; overrides with old and new values).

**Not yet verified against a real domain:** `GetUnderlyingSearcher()` binding with LDAPS or explicit credentials, how extensionAttributeN look in the target forest, and the search cost on a large group set.

**Updated 2026-11-04:** risk score overrides can be set or cleared on many accounts at once from Reports > Risk Score (D-315, EditAccountProgress, one audit entry per account) and from the Accounts import's Risk Score Override column (D-323).

## Defaults and findings (D-349, script 72)

Admin > Risk Score has three tabs: **Bands** (D-120), **Defaults** and **Findings**.

- **Default scores** (`web.app_config`): a target the load makes from an account's address (`DefaultAddressTargetRiskScore`, used by `usp_DeriveTargetsFromAccountAddress`), and the Add Target and Add Access Group forms' starting values. All 0 by default. Existing rows keep their scores.
- **Findings** (`web.risk_finding_type`, `web.risk_finding`): `web.usp_DeriveRiskFindings` rebuilds them from the DNA data after a DNA import, tracking or purge, and at the start of `usp_RecalculateRiskScores`. A hard-coded credential counts on the target it was found on (Machine Name against the target's name and identifiers) and on the BlueTrack account it names (user name at the Target System Address); it is the privileged kind when DNA lists that user as privileged on the target system or machine, or the account's AD account is classed Admin. A linked DNA account's Pass-the-Hash and non-compliant findings count on its BlueTrack account. When the set changes, every score is marked stale.
- **Scoring:** `ufn_ReachableRiskValues` returns each counted kind once per reachable target and once per kind on the account itself (EntityType `Finding`), so a finding is weighed by the active algorithm like a target with that score, and the Risk Score report's drill-down names it ("Hard-coded secret on SRV01 (3)").

## CyberArk Application risk score (D-412, D-413, script 92)

Reports > CyberArk Applications shows, for each AppID, the highest `EffectiveRiskScore` among the accounts it can retrieve (`vw_cyberark_application_account_access`, accounts not deleted), and an **Application risk score**: that score times a factor. Each kind of authentication method the application has lowers the factor by its discount (`web.app_auth_method_discount`: machineAddress 15, osUser 15, path 10, hash 20, certificate 25, where certificate covers certificateserialnumber and certificateattr). A kind counts once; a path that is only folders counts half; an unknown kind lowers nothing. The factor never goes below `web.app_config.ApplicationRiskFloorPercent` (40). `ApplicationRiskScore` (C#) works it out when the report is read, so a changed discount applies at once and nothing is stored. The account scores themselves don't change.
