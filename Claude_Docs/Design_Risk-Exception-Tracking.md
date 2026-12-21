# Web Interface Design Document — Risk Exception Tracking

**Blueprint Progress Tracking Web Interface**

## Purpose & Scope

Formalizes how an account's Risk Accepted / Excluded status is backed by a real, trackable exception record — replacing what is currently just a free-text Notes field on `fact_account_progress` with a proper identifier, approval trail, and review cadence.

## Why This Needs More Than a Notes Field

A Risk Accepted / Excluded status represents a deliberate decision not to bring an account into full management — it should be auditable on its own terms: who approved it, why, whether it's still valid, and whether it needs to be revisited. A sentence in a Notes column doesn't support any of that, and doesn't give the account a stable identifier that can be referenced from an external ticket, an audit finding, or a later re-review.

## Data Model

### dim_application

**New 2026-08-27, resolving Q-25.** A curated business grouping — not present in any CyberArk export — sitting above `dim_safe`. **Resolved relationship:** a Safe belongs to exactly one Application; an Application can own many Safes. Populated and maintained the same way as `platform_account_type_map` (a curated, manually-reviewed mapping), not inferred automatically from Safe names.

| Field | Type | Purpose |
|---|---|---|
| ApplicationKey | int, PK | Surrogate key |
| ApplicationGUID | uniqueidentifier, unique | **Resolved 2026-08-27** (D-44): a stable external identifier for referencing an application outside this database (e.g., from another system or a future API) |
| ApplicationCode | text, unique | **Resolved 2026-08-27** (D-44): a short, human-readable identifier — distinct from the full `ApplicationName` — for compact display (e.g., in a grid column or a breadcrumb) |
| ApplicationName | text, unique | The business application/system name |
| Description | text, nullable | What this application is, for the admin/curation screen |
| OwnerName | text, nullable | **Resolved 2026-08-27** (D-46): the business owner's name |
| OwnerEmail | text, nullable | The business owner's email |
| TechnicalName | text, nullable | The technical contact's name |
| TechnicalEmail | text, nullable | The technical contact's email |
| Notes | text, nullable | Free-form notes, distinct from `Description` (e.g. curation history, caveats) |

### dim_safe.ApplicationKey

**New 2026-08-27.** Nullable FK to `dim_application`, added to the existing `dim_safe` table. Nullable because not every Safe maps to a business application — system/built-in Safes (e.g. `VaultInternal`, `Notification Engine`, seen in the actual Privilege Cloud export sample) have no application owner. Populate through the same curated-review process as other business mappings in this project — don't infer it from `SafeName` text.

### dim_exception_status

| Field | Type | Purpose |
|---|---|---|
| ExceptionStatusKey | int, PK | Surrogate key |
| StatusName | text, unique | Pending / Active / Rejected / Revoked (Pending and Rejected since D-426; Expired retired by D-427) |

### risk_exception

| Field | Type | Purpose |
|---|---|---|
| ExceptionKey | int, PK | Surrogate key |
| ExceptionID | text, unique, human-readable | e.g. EXC-2026-0001 — the identifier referenced in tickets/audits. **Resolved 2026-08-27:** the numbering scheme must be flexible/configurable rather than a single fixed global sequence, since it differs by organization (D-17). **Implemented 2026-09-01 (D-71):** a configurable pattern string in `web.app_config.ExceptionIdPattern` (default `EXC-{yyyy}-{seq:0000}`), backed by an atomically-incremented, year-scoped sequence counter. See `App/Api/Data/ExceptionIdGenerator.cs`. |
| AccountKey | FK to fact_account, **nullable** | Which account this exception applies to, when scoped to a single account — stored directly here, not only inferred through `fact_account_progress`, so history survives even if the account's current status later changes. |
| ApplicationKey | FK to dim_application, **nullable** | Which application this exception applies to, when scoped to an entire application rather than one account (D-18). **Resolved 2026-08-27** (Q-25): exactly one of `AccountKey` / `ApplicationKey` must be set per exception — enforced at the application layer, consistent with how this project avoids database triggers for business rules (see the workflow step below). |
| Justification | text | Why the exception was granted |
| ApprovedBy | FK to app_user, nullable since D-183 | **Resolved 2026-08-27 (D-59):** was plain text, now a FK — see `Design_Authentication-Architecture.md`. Who approved it. Null for an imported exception, which names its approver in `ApprovedByName` (`CK_risk_exception_Approver` requires one of the two). |
| ApprovedByName | text, nullable | D-183: the approver's name in the tool an imported exception came from. Lists show it where `ApprovedBy` is null. |
| ApprovalDate | date | When it was approved |
| ReviewDate | date | When it needs to be revisited — exceptions are treated as time-bound, not permanent, by design |
| ExceptionStatusKey | FK to dim_exception_status | Pending / Active / Rejected / Revoked (Pending and Rejected since D-426; D-427 retired Expired: Rejected with `RejectedReason` Expiration replaces it) |
| ExternalTicketReference | text, nullable | An optional link to a ticket in an external system (ServiceNow, Jira, etc.) if your org tracks exceptions there too |
| SourceTool, SourceExceptionId, SourceUrl | text, nullable | D-183: where an imported exception came from: the tool, its ID there (unique per tool, `UX_risk_exception_Source`) and a link (http/https only). |
| ImportedBy, ImportedDate | FK to app_user, datetime | D-183: who imported it, and when. |

### fact_account_progress.ExceptionKey

New nullable FK column pointing to the currently-active `risk_exception` row for that account. Populated when `CurrentStatusKey` is set to Risk Accepted / Excluded. For an application-scoped exception, this still resolves per-account through `dim_safe.ApplicationKey` → the accounts in that application's Safes, rather than requiring every affected account's `fact_account_progress` row to be touched individually — the exact mechanics of that resolution (a view vs. a batch update) are an implementation detail for later, not decided here.

## Why AccountKey and ApplicationKey Both Live Directly on risk_exception

If an exception later expires and a new one is granted for the same account or application, keeping the scoping key on `risk_exception` itself (rather than only reachable through `fact_account_progress`'s current pointer) means the full history of exceptions stays queryable — the same reasoning already applied to `account_reconciliation` elsewhere in this project: don't let a "current state" pointer erase history.

## Proposed Workflow

**Decision:** who can add or approve an exception is controlled by a permission (`ApproveExceptions`, per the Authorization Model's permission-based design), not hardcoded to a single named role — that permission can be granted through one role or several, so this stays consistent even if the role structure changes later.

1. A user holding the `ApproveExceptions` permission sets an account's status to Risk Accepted / Excluded (or, once designed, applies an exception at the application level).
2. The interface requires either linking an existing Active exception or creating a new one — the status cannot be set without one, enforced at the application layer (not a database trigger, consistent with how this project has avoided triggers elsewhere).
3. A new exception is assigned the next `ExceptionID` per the org's configured numbering scheme, captures `Justification`/`ApprovedBy`/`ApprovalDate`/`ReviewDate`, and is marked Active.
4. When `ReviewDate` passes, the exception surfaces on a worklist for re-approval or revocation. **Resolved 2026-08-27:** active notification (email, Teams, etc.) will be offered as an **optional/configurable** capability, not a mandatory feature for every exception (D-19). **The actual notification mechanism is designed in `Archive_Design_Notification-Framework.md` (D-109, 2026-09-05)** as `RiskExceptionReviewDue`, one of three event types sharing one consolidated dispatcher — this decision only established that active notification was wanted, not how it's sent.

## Implementation Status (added 2026-09-01)

Built end to end: the exception List, Approval Worklist, Overdue-Review Worklist, and create/extend-review/revoke actions (`RiskExceptionsController`/`RiskExceptionRepository`), each write action logged to `audit_event`/`audit_field_change` (D-73). The Approval Worklist's exact scope — every currently-Active exception — was ambiguous in this document and resolved directly by the user during implementation (**D-70**), since the schema has no separate "pending approval" state: an exception is created Active in one step by whoever holds `ApproveExceptions` (until D-426 added Pending; the worklist now lists the exceptions awaiting the signed-in user's approval). Since D-421 (2026-12-19) both worklists read the exception list with a fixed status (`Active`, or `Overdue`: Active and past review), so they have its Scope filter, sort, paging and export.

**Resolved 2026-09-03 (D-77):** the Account Progress edit form now enforces workflow steps 1-2 for account-scoped exceptions — `fact_account_progress.CurrentStatusKey` cannot be saved as Risk Accepted / Excluded without linking an Active exception scoped to that account (either picking an existing one or creating one inline from the same form), and `ExceptionKey` is set to match. Moving status away from Risk Accepted / Excluded clears `ExceptionKey` back to null (the historical `risk_exception` row itself is untouched — only the "currently active" pointer). Verified end to end: rejection with no link, rejection when the linked exception belongs to a different account, successful link, and the clear-on-status-change, each producing the correct field-level audit diff.

**Resolved 2026-09-04 (D-81):** application-scoped exceptions now do propagate, as a live view rather than a batch update. `web.vw_account_application_exception` joins `fact_account.SafeKey` → `dim_safe.ApplicationKey` → `web.risk_exception` (Active only) at query time — `fact_account_progress.ExceptionKey` itself is untouched, staying exactly the account-scoped pointer D-77 made it. `GET /api/account-progress/{accountKey}/application-exceptions` exposes this, shown read-only on the Account Progress edit form. Verified end to end, including the two self-healing cases the view approach was chosen for: revoking the exception, and reassigning the covering Safe to a different Application, each removed the coverage immediately with no code needing to run.

**Built 2026-10-15 (D-238): an account's own Application.** An account can be assigned to an Application directly (`fact_account_progress.ApplicationKey`, set on the Account Progress edit form), in addition to its Safe's. `web.vw_account_application_exception` now returns the Active application-scoped exceptions for either one; an account whose own and Safe's applications differ is covered by both, and by one row when they are the same. This is how pending accounts, which have no Safe, are covered.

**Built 2026-12-21 (D-426): approvals.** Global Application Configuration's **Approvals required for a Risk Exception** (`ExceptionApprovalsRequired`, 0 to 3, default 1 on new installs and upgrades) and **A rejected Risk Exception can be edited and sent back for approval** (`RejectedExceptionsCanResubmit`, default off). With 1 to 3, anyone with `RequestExceptions` (seeded on every role with `EditAccountProgress`, and Admin) or `ApproveExceptions` requests an exception and it is **Pending**, needing the number stored on it when requested (`ApprovalsRequired`). Each approval (`web.risk_exception_approval`) comes from a different `ApproveExceptions` holder who isn't the requester; the one that makes the number makes it **Active**, with that approver as `ApprovedBy` and that day as `ApprovalDate`. An approver can **reject** it with a comment (**Rejected**, reason *Rejected by approver*). Until it is approved, its requester or an approver can edit its justification, review date and ticket; the edit deletes its approvals. A Rejected exception can be edited, and so sent back as Pending, only when the setting allows; otherwise the requester asks for a new one. With 0, only `ApproveExceptions` creates one and it is Active at once, as before D-426. Imported exceptions (D-183) stay Active. Workflow step 2 changes for an account: creating an exception from the account's **Risk Exception** tab sends `applyToAccount`; when approval is needed the status can't be saved yet (D-77 still needs an Active exception), so the page puts the status back and says the approval will set it. The final approval sets the account to Risk Accepted / Excluded with the exception, as the requester, through `ExceptionAccountLinker` (the import's linking, D-183); if someone else is editing the account it is left alone, the approver is told, and the exception page offers **Apply to the account**. The **Approval Worklist** lists status `AwaitingMe`: the Pending exceptions the signed-in user didn't request and hasn't approved; the list has Pending and Rejected in its Status filter, an Approvals column, and **Approve…** / **Reject…** in its selection bar. Segregation of duties (D-140) refuses any of an exception's approvers linking it, and the SoD report counts any of them.

**Built 2026-12-21 (D-427): reminders and what happens at expiry.** Global Application Configuration has four settings:
- **Remind before a Risk Exception's review date** (`ExceptionReminderDays`, default `30, 7, 1`).
- **When a Risk Exception is past its review date** (`ExceptionExpiryAction`: *Notify only*, the default, or *Reject it after a grace period*).
- The **grace period** (`ExceptionExpiryGraceDays`, 7, 0 to 90).
- The **status for its linked accounts** (`ExceptionExpiryAccountStatusKey`, In Progress).

The reminders are the notification type `RiskExceptionReminders` (`RiskExceptionRemindersCheck`, `Design_Notifications.md`). Each requester and approver with an email on their BlueTrack user gets one email a day at the daily digest time, listing their Active exceptions due in one of those days; with Reject on, it gives the date each will be rejected. They also get an email when one of theirs is rejected at expiry.

`RiskExceptionExpiryService` (`App/Api/RiskExceptions/`, hourly) does the rejection. With Reject on, an Active exception still past its review date after the grace period becomes **Rejected** with reason *Expiration* and a comment, attributed to 'BlueTrack Risk Exceptions (system)'. Each account set to Risk Accepted / Excluded with it gets the chosen status and loses the link, in one transaction with the rejection. It is audited as `ExceptionRejected` and a `FieldEdit` per account.

With *Notify only* nothing changes: the exception stays Active, and so goes on covering what it covers, until someone extends or revokes it, as before. Revoking still leaves accounts as they are. The Expired status is gone: script 94 made the existing Expired rows Rejected / Expiration (accounts untouched), and the list's **Expired** filter finds Active exceptions past review plus those rejected at expiry.

**Built 2026-10-09 (D-183): bulk import from another tool.** Risk Exceptions > **Bulk Actions** (`ApproveExceptions`) imports a CSV (`RiskExceptionImportService`; template from `GET /api/risk-exceptions/import/template`). Each row gets a new ExceptionID from the configured pattern and keeps its source tool, ID and link; a tool + ID already imported is a row error, never an update. Scope is an account by username + address (exact, case-insensitive; both required, so an account without an address isn't matched) or an application by code. Status may be Active, Expired or Revoked; since D-427 Expired is stored as Rejected, reason Expiration. `LinkToAccountProgress = Yes` links an Active account exception to that account's progress (Risk Accepted / Excluded) through the edit page's save rules, skipping an account someone else is editing. Each import writes an `ExceptionImported` audit event. Dates are `yyyy-MM-dd` only, to avoid day/month ambiguity.

**Built 2026-10-09 (D-190): bulk re-approve and revoke; revoke needs a reason.** With `ApproveExceptions`, the list's selection bar offers **Extend review…** (a new review date for every selected Active exception, audited as `ExceptionReviewExtended` per exception) and **Revoke…**. Revoking, single or bulk, now requires a reason, stored on the `ExceptionRevoked` audit event. Non-Active exceptions are skipped and reported.

## Open Questions

None remaining as of 2026-08-27. Q-25 (how an Application relates to `dim_safe`/`fact_account`) was resolved this session — see `dim_application` above.

Resolved this session: ExceptionID numbering flexibility (D-17), exception scope covering account-or-application (D-18), application entity design (Q-25/D-31), and optional review notifications (D-19). Resolved during implementation, 2026-09-01: the ExceptionID numbering mechanism (D-71) and the Approval Worklist's scope (D-70).
