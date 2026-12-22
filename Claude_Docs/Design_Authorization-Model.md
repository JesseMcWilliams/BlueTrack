# Web Interface Design Document — Authorization Model

**Blueprint Progress Tracking Web Interface**

## Purpose & Scope

Defines how a signed-in identity (from any authentication provider) is mapped to what they're allowed to do in the application. Authorization here is entirely driven by AD/Entra/Okta group membership, normalized to one shape regardless of which provider authenticated the user, and resolved against a database-driven mapping rather than anything hardcoded in application config.

## Design Principles

- Authorization logic never branches on "which provider authenticated this user" — it only ever looks at the normalized group/role claims produced by the authentication layer.
- Group-to-role mapping is data, not code: adding a group to a role is an admin-screen change, not a deployment.
- Prefer a small number of purpose-built, app-specific security groups (e.g., `BlueTrack-Viewers`, `BlueTrack-Approvers`) over reusing broad existing groups — cleaner to reason about, and sidesteps a real technical limit described below.

## Data Model

Revised to a permission-based model: rather than a fixed role hierarchy with assumed cumulative rights, individual permissions exist as their own catalog and get bundled into roles — and, critically, the same permission can be granted through more than one role. This directly supports the decision that exception-approval rights (and similarly scoped capabilities) shouldn't be hardcoded to one specific role.

### app_permission

| Field | Type | Purpose |
|---|---|---|
| PermissionKey | int, PK | Surrogate key |
| PermissionName | text, unique | e.g. `ViewDashboard`, `EditAccountProgress`, `ApproveExceptions`, `ManageIdentityProviders`, `ManageGroupRoleMapping`, `CuratePlatformMapping`, `ConfirmReconciliation`, `ReloadRights`, `ManageRolesAndPermissions`, `CurateApplicationMapping`, `ManageSecretsStore`, `ManageFieldMetadata`, `ViewAuditLog`, `ManageApplicationConfiguration`, `ViewDeploymentInfo`, `ManageTargets`, `ManageAccessGroups`, `ViewRiskReport`, `ManageRiskScoreBands` — **updated 2026-08-27 (D-61)** to cover every admin page in the finalized page inventory (`Design_Application-Structure.md`); the last six were missing on review. **`ViewDeploymentInfo` added 2026-09-05 (documentation audit) for D-98**, which had updated the actual database/seed scripts but never made it back into this catalog listing. **`ManageTargets`/`ManageAccessGroups`/`ViewRiskReport` added 2026-09-09 (documentation audit) for D-119 (Risk Scoring)**, same class of gap as `ViewDeploymentInfo` above — the database/seed scripts and `Permissions.cs` had them; this catalog listing didn't. **`ManageRiskScoreBands` added 2026-09-09 for D-120 (Risk Score Bands, `Design_Risk-Scoring.md` Phase F)**, gating the new admin page that maps named bands onto the computed risk score. |
| Description | text | What this permission actually allows, for the admin screen |

### app_role

| Field | Type | Purpose |
|---|---|---|
| AppRoleKey | int, PK | Surrogate key |
| RoleName | text, unique | A named bundle of permissions — not an assumed hierarchy (a role doesn't automatically include a "lower" role's rights unless explicitly given the same permissions) |
| Description | text | What this role is intended to cover, for the admin screen |
| SeesAllData | bit | D-429: 1 = sees every account; 0 = only the Safes its users can list in the Vault (see "Scoping by Safe membership") |

### role_permission

| Field | Type | Purpose |
|---|---|---|
| RoleKey | FK to app_role | Part of the composite key |
| PermissionKey | FK to app_permission | Part of the composite key — many-to-many: one role can carry many permissions, and one permission can be granted through more than one role |

### identity_group_role_map

| Field | Type | Purpose |
|---|---|---|
| MappingKey | int, PK | Surrogate key |
| ProviderKey | FK to identity_provider_config | Scopes this mapping to a specific provider (a group name can mean different things across providers) |
| IdentityGroupName | text | The AD/Entra/Okta group identifier, or a DevFakeAuth simulated group name. **Resolved 2026-09-01 (D-69):** for WindowsIntegrated specifically, this is the raw Windows group SID (e.g. `S-1-5-32-544`) read straight off the access token — not a friendly group name. Found ambiguous during implementation (a seeded row used a friendly name instead) and corrected; see `App/Api/Auth/GroupIdentifierExtractor.cs`. The admin screen's lookup/test tool (below) still takes a friendly name and resolves it to the SID server-side, so nobody has to hand-type one. |
| AppRoleKey | FK to app_role | The role granted to members of this group |

A user can belong to more than one mapped group, and therefore hold more than one role simultaneously — confirmed by design decision. A user's effective permissions are the union of every permission reachable through every role granted by every group they belong to, not just their "highest" role.

## Example Permission Bundles

**Resolved 2026-09-04 (D-94): confirmed as literal default rows, not just illustrative.** The user confirmed directly — seed Viewer/Analyst/Approver as real default roles (`05_BlueTrack_Baseline_WebSeed.sql`), plus a new **Auditor** role scoped to `ViewAuditLog` only, deliberately kept separate from Viewer/Analyst/Approver (none of which include `ViewAuditLog`) so a person can be given audit-log visibility without also getting dashboard/account-progress read access. `Admin` is unchanged (the existing bootstrap role, `05_BlueTrack_Baseline_WebSeed.sql`) and remains the only other role with `ViewAuditLog` by default.

| Role | Permissions Included |
|---|---|
| Viewer | ViewDashboard |
| Analyst | ViewDashboard, EditAccountProgress, ManageTargets, ManageAccessGroups, RequestExceptions (D-426), ShareViews (D-440), ManageGoals (D-443), ScheduleReports (D-444) |
| Approver | ViewDashboard, EditAccountProgress, ConfirmReconciliation, ApproveExceptions, RequestExceptions (D-426) |
| Auditor | ViewAuditLog; since D-429 also ViewDashboard, ViewRiskReport, ViewDiscoveredAccounts, ViewRiskExceptionSodReport (sees all data) |
| Admin | ViewDashboard, EditAccountProgress, ConfirmReconciliation, ApproveExceptions, ManageIdentityProviders, ManageGroupRoleMapping, CuratePlatformMapping, ManageRolesAndPermissions, CurateApplicationMapping, ManageSecretsStore, ManageFieldMetadata, ViewAuditLog, ManageApplicationConfiguration, ReloadRights, ViewDeploymentInfo, ManageTargets, ManageAccessGroups, ViewRiskReport, ManageRiskScoreBands, ShareViews (D-440), ManageGoals (D-443), ScheduleReports (D-444) |

**Updated 2026-12-22 (D-440)**: `ShareViews` (share a saved view of a list with everyone) is granted by script 104 to Admin and Analyst. Saving private views needs only a sign-in, and so does using a shared one: a view holds a list's filters, and the list checks its own permission and data scope when it opens. An admin (`ManageApplicationConfiguration`) may change or delete anyone's shared view.

**Updated 2026-12-22 (D-443)**: `ManageGoals` (create, change and delete program goals) is granted by script 107 to Admin and Analyst. Seeing goals and their progress needs `ViewDashboard`; the figures follow the user's Safe scope (D-429).

**Updated 2026-12-22 (D-444)**: `ScheduleReports` (subscribe to an export, edit and send your own) is granted by script 108 to Admin and Analyst; `ManageApplicationConfiguration` sees, pauses and deletes anyone's. A scheduled run is not a signed-in request: it uses `web.user_rights_snapshot`, the subscriber's roles, permissions and SeesAllData as of their latest request (recorded by `SafeScopeMiddleware`, at most every 10 minutes per user), and their `web.user_safe_scope` as it stands. `ScheduledRunMiddleware` gives the in-process request a principal with those claims (an identity of type `BlueTrack.ScheduledReport` and a `BlueTrack.Permissions` identity, so the claims transformation doesn't run); only server code can mark such a request (`ScheduledRunFeature`). A snapshot older than 30 days stops the run.

**Updated 2026-12-21 (D-426)**: `RequestExceptions` (request a Risk Exception that approvers then approve or reject) is granted by script 93 to Admin and to every role holding `EditAccountProgress`, so a customised role with that permission gets it too. Creating an exception needs it or `ApproveExceptions`; with 0 approvals required, only `ApproveExceptions`. A route in the SPA's `routePermissions.js` may now name a list of permissions, any one of which opens it (New Exception).

**Updated 2026-09-09 (D-121)**: Analyst granted `ManageTargets`/`ManageAccessGroups` — confirmed directly as full parity with Admin on these two specific permissions (not a general narrowing of the Admin/Analyst distinction), so Analyst can now reach the newly-promoted top-level Targets/Access Groups pages, plus (as an accepted side effect of holding the same permission Admin does) the Target Match Review/Import Mapping Profiles admin sub-pages that remain gated by `ManageTargets` alone.

Because permissions are bundled per role rather than inherited through a hierarchy, `ApproveExceptions` could just as easily be granted through a narrower, purpose-built role (e.g., an "Exception Approver" role with only that one permission) instead of folding it into a broader Approver role — exactly the flexibility the Risk Exception Tracking design calls for. These four non-Admin roles are still only a starting point for an admin's own group mappings, not a claim that every real deployment needs exactly this shape — narrower or additional roles can be added any time via the Roles & Permissions admin screen.

Note: `Database/Test/01_BlueTrack_Test_DevFakeAuthMatrixSeed.sql` seeds its own same-named `Viewer`/`Analyst`/`Approver` test fixtures for BlueTrackTest, with slightly different bundles (each includes `ViewAuditLog`, to exercise that permission boundary in tests) — that was always a separate, test-only judgment call, not a preview of this real seed. `05_BlueTrack_Baseline_WebSeed.sql`'s guard (skip if the role name already exists) means it left BlueTrackTest's existing test fixtures untouched and only added the new `Auditor` role there.

## Reload Rights

Since a user can hold multiple roles and roles can change over time, a role/permission change needs a way to take effect without requiring a full logout — but also without re-evaluating group membership on every single request, which has real performance cost. The resolution is an explicit "Reload Rights" action: re-fetches current group membership and rebuilds the active session's permission set on demand, rather than automatically on a timer or per-request.

- **Self-service:** a user can trigger "Reload My Rights" themselves after knowing they were just added to a new group, without waiting for their session to expire.
- **Administrative:** an Admin-permission holder can trigger a reload for another user's active session — useful immediately after correcting a group-role mapping mistake.

**Built 2026-11-03 (D-303), for Windows sign-in only:** Reload Rights reads the user's groups from AD (`tokenGroups`, through the LDAP domains on Admin > Credentials & LDAP) and keeps doing so at each cache refresh until the user's Windows sign-in changes, or 7 days; if AD can't be read, the sign-in's groups are used and the user is told. OIDC and SAML groups still come from the sign-in's claims, and the page tells the user to sign out and back in after a group change. Until D-303 Reload Rights only re-mapped the session's own groups.

**Resolved 2026-08-27:** Reload Rights performs a **live query** against the IdP/AD in real time — it does not refresh from a cached group-membership snapshot. (D-13) Self-service Reload Rights is available to **every user**, not restricted to Admins acting on someone else's session — the administrative reload-for-another-user path remains available in addition to, not instead of, self-service. (D-14)

## Claims Normalization Pipeline

1. Authentication completes; the raw provider-specific claims/token groups are available.
2. A single shared normalization step extracts group identifiers regardless of source shape (Windows token SIDs, an OIDC groups claim, a SAML group attribute).
3. Each normalized group identifier is looked up in `identity_group_role_map`, scoped to the provider that authenticated this session.
4. Every matched role's permissions (via `role_permission`) are unioned together into the session's effective permission set — nothing downstream ever inspects the original provider-specific claim, or even a single role in isolation, again.

## Entra Group Claim Limit — a real constraint, not a hypothetical

Microsoft Entra ID currently caps the number of groups included directly in a token at 100; beyond that, the groups claim is omitted entirely and a separate Microsoft Graph call is required to enumerate membership. If any user who needs this app is a member of more than 100 groups overall, relying on broad, pre-existing groups risks silently losing the groups claim for that user.

**Recommended mitigation:** map only a small number of purpose-built, app-specific security groups (per the Design Principles above) rather than depending on a user's full group list — this avoids the 100-group ceiling being relevant at all, rather than working around it after the fact.

## Admin UI Requirements

- Manage `app_permission` and `app_role` definitions, and which permissions each role bundles (`role_permission`).
- Add/edit/remove `identity_group_role_map` entries, scoped per provider. **D-179 (2026-10-09):** the list shows WindowsIntegrated groups by name. `GET /api/admin/group-role-mappings` resolves each stored SID to `DOMAIN\Group` when it's read (`WindowsGroupResolver.TryGetAccountName`, field `groupDisplayName`), so a renamed group shows its current name; the page shows the SID beneath it, or "(name could not be resolved)" if Windows can't resolve it. Other providers' identifiers are shown as stored. **D-422 (2026-12-19):** a row's role can be edited in place (`PUT /api/admin/group-role-mappings/{key}`); its provider and group can't.
- A lookup/test tool: given a group name and provider, show which role(s) and resulting permission set it resolves to — useful for verifying a mapping before relying on it.
- **D-204 (2026-10-12): every provider, not just Windows.** The Add Mapping page and the lookup tool have a provider choice (`GET /api/admin/group-role-mappings/providers`, under `ManageGroupRoleMapping`; DevFakeAuth isn't listed). For WindowsIntegrated the name is still resolved to a SID; for OIDC/SAML it's stored trimmed, exactly as typed, since sign-in matches the provider's groups claim value (`groupsClaimType`/`groupClaimType` in its settings) as-is. The request's `providerKey` is optional and means WindowsIntegrated when left out. A duplicate is 409.
- Trigger a Reload Rights action for another user's active session (requires the `ManageGroupRoleMapping` or an equivalent admin permission).

## Scoping by Safe membership (D-429, current)

A role's **Sees all data** switch (`web.app_role.SeesAllData`) decides whether its users see every account or only their own Safes. A user sees all data if any of their roles does. Defaults: on upgrade every role keeps seeing all data; on a new install Admin, Auditor and Approver see all, Analyst and Viewer are scoped; a role added later is scoped until switched on (Roles page, "Data this role sees").

**A scoped user's Safes** are those where an entitlement grants **List accounts** (`dim_permission` `ListAccounts`) to them:
- a Vault user (`dim_user`) whose Username or Email equals the account name, DOMAIN\user, UPN, email or preferred username they signed in with, directly or through a Vault group (`bridge_group_membership`), except a Vault group AD Discovery has read (as `vw_safe_access_people`);
- an AD group member (`ad_group_member`) with their SID (Windows sign-in, or an `onprem_sid` / primary SID claim) or DOMAIN\sam.

`SafeScopeResolver.IdentityOf` collects these from the sign-in; `web.usp_Refresh_UserSafeScope` writes `web.user_safe_scope` and `web.user_scope_identity` (the names, SID, count and time). The API refreshes a user at most every 10 minutes, on Reload Rights, and for everyone when a role is saved. The role switches are read once per 30 seconds.

**Enforcement** is SQL Server row-level security: `web.SafeScopePolicy` filters `dbo.dim_safe`, `dbo.fact_account`, `dbo.fact_safe_entitlement` (by SafeKey), `dbo.fact_account_progress` (by its account's Safe) and `web.risk_exception` (its account's Safe, or any Safe of its application). Each predicate passes every row unless `SESSION_CONTEXT(N'BlueTrack.ScopeUserKey')` is set. `SafeScopeMiddleware` (after authorization) sets `DataScope` for a scoped request; `SqlConnectionFactory` then sets the session key, read-only, each time a connection opens. Connection pooling resets it before the next use, so ETL, SQL Agent jobs, background services and unscoped users never see it. Lists, counts, exports, the dashboard and reports that read these tables are therefore scoped with no change to their queries; a record outside the scope is Not Found.

**Never scoped:**
- an endpoint that needs a settings or maintenance permission (`SafeScopeResolver.AllDataPermissions`: the Manage* settings permissions except ManageTargets and ManageAccessGroups, plus CuratePlatformMapping, CurateApplicationMapping, DeleteAccounts, TriggerBackup and ViewDeploymentInfo), so an import, recalculation or purge it runs always covers every row; whoever holds one is trusted with all data;
- a background job started from a request (`DataFeedRunner`, `SelfHostedDirectRunner`, `AdDiscoveryRunner` call `DataScope.Clear()`).

**Sees nothing:** a scoped user with no matching Vault identity, a user with no roles, and an API key or API client whose role is scoped (no Vault identity to match). My Profile says "All data" or how many Safes were found (`/api/me` `seesAllData`, `scopedSafeCount`).

**Not yet scoped** (the plan's step 9 follow-ups): tables not keyed by Safe or account (pending accounts, discovered accounts, targets and access groups, DNA, trend snapshots, the Audit Log).

## Implementation Status (added 2026-09-01)

Permission-based authorization is fully built: `GroupIdentifierExtractor` → `AuthorizationRepository` → `PermissionClaimsTransformation` resolves effective permissions on every authenticated request, backing one ASP.NET Core policy per permission (`AuthorizationExtensions`). The Group → Role Mapping admin page's lookup/test tool is built (`WindowsGroupResolver`, using `NTAccount`/`SecurityIdentifier` translation) and was verified resolving `BUILTIN\Administrators` correctly.

**D-197 (2026-10-10):** cached rights now expire after at most 15 minutes even for an active user (the sliding idle timeout alone never expired), and any change to a role, a group mapping or an identity provider clears every user's cached rights, so it applies on their next request. A disabled provider grants nothing, including to sessions signed in before it was disabled. Reading tracked data (Account Progress, the dashboard reports, Risk Exceptions, Applications) requires `ViewDashboard` on the server, not just a sign-in. Permissions come only from BlueTrack's own role mapping: `permission` claims in an OIDC/SAML token are discarded.

**Resolved 2026-09-04 (D-82).** Both gaps above are closed: `UserRightsResolver` now resolves cache-first (`UserRightsCache`, a per-identity entry in `web.distributed_cache` — not an ASP.NET Core cookie session, since Negotiate doesn't need one for anything else this app does) — a cache miss triggers exactly the live re-fetch the design calls for. Self-service Reload Rights (`POST /api/me/reload-rights`) bypasses the cache and refreshes it. The admin-triggered path (`POST /api/admin/users/{userKey}/reload-rights`, gated by the `ReloadRights` permission — matching this section's "an equivalent admin permission") invalidates the target user's cache entry rather than querying AD on the admin's behalf; their own next request re-resolves live via their own Negotiate token. Verified end to end: repeated requests produced exactly one live resolution until an explicit reload or invalidation forced another.

## Open Questions

None remaining as of 2026-08-27 — both prior open questions (live vs. cached Reload Rights; self-service scope) were resolved this session as D-13 and D-14 above. Still true as of the 2026-09-05 permission-catalog refresh (`ViewDeploymentInfo` added above) — a documentation correction, not a new open question.

**Updated 2026-11-03 (D-304):** every page of tracked data names the permission its first API call needs in `routePermissions.js`, so the router sends a user without it to Access Denied instead of the page showing "Request failed: 403". The top nav and the Reports hub hide what the user can't open (D-305).

**Updated 2026-11-03 (D-307, replacing D-305's first-page redirect):** everyone with a role starts on **Home** (`/`), which offers only the areas the user may open (`canOpen`, `canOpenReports`, `canOpenAdmin`); the Dashboard is at `/dashboard` and needs ViewDashboard like any tracked-data page.
