# BlueTrack: Feature Gaps Plan

> **Stage: Planning.** The plan for the gaps found in the 2026-12-18 review of the code (two code surveys, the main claims checked by hand) and the user's answers of 2026-12-19 (D-418). Items keep the review's numbers (1 to 23), which the user answered by. When an item ships, record it in its `Design_` doc, give it its own `D-n`, and mark it **Done** in the order table below; when all are done, rename this file `Archive_Planning_Feature-Gaps.md`.

## Decisions already made (the user, 2026-12-19)

| # | Item | Answer |
|---|---|---|
| 1 | Two-step exception approval | Configurable number of approvals: 0, 1, 2 or 3; **default 1**. |
| 2 | Exceptions that expire | A setting for when the reminder email goes out; the customer chooses what happens at expiry, e.g. status **Rejected** with reason **Expiration**. |
| 3 | Limiting what a user can see | Scope by Safe permissions pulled from the PVWA; Auditors and admins need roles that see everything. **Chosen (2026-12-19): option A, Safe membership; widen the seeded Auditor role** to read-only access to everything. |
| 4 | Owners | Owners aren't necessarily BlueTrack users, but they are in the company directory (AD, Entra ID). |
| 5 | Scheduled report delivery | Needed. |
| 6 | Ticketing integration | Future use case; not planned now (backlog). |
| 7 | Program goals and forecast | Needed. |
| 8 | A Safes list page | Needed. |
| 9 | One record's change history | Needed. |
| 10 | Changing CyberArk | **No: BlueTrack is only for reporting.** It never writes to CyberArk. |
| 11 | Backlog items (Privilege Cloud Direct, PSM for Privilege Cloud, discovered-data page, Bulk Onboarding import) | Needed. |
| 12 | Exports | Add them where needed. |
| 13 | Notifications | Needed. |
| 14 | Exception worklists | Needed. |
| 15 | Correcting records | An exception can be edited until it's approved; **any edit removes the approvals it has**. The admin lists without edit get one. |
| 16 | Dashboard and KPI filters | Needed. |
| 17 | Links between pages | Needed; design them from the flow an analyst follows. |
| 18 | Saved views, column chooser | Needed. |
| 19 | A schedule per data feed | Needed. |
| 20 | Monitoring | Needed. |
| 21 | Safe Access Policies | May need to be expanded (proposal below). |
| 22 | API-key limits (doc and code disagree) | **Chosen (2026-12-19): option C, per-key permissions**, read-only by default. |
| 23 | Backlog cleanup | Done with this plan. |

## Order

Small, consistent changes first (they touch many pages but carry little risk), then the exception lifecycle (the biggest control gap), then notifications that build on it, then access and ownership, then the reporting features that build on saved views and scoping. Items 22 and 3 were chosen on 2026-12-19, so they come right after step 7, before notifications, so that steps 8 onwards (notifications by Application, exports, scheduled reports) are built with scoping in place.

| Step | Item | Piece | Depends on (items) | Status |
|---|---|---|---|---|
| 1 | 12 | Exports on every list and report that lacks one | | **Done** (D-419, D-420) |
| 2 | 14 | Exception worklists: filter, sort, paging, export | 12 | **Done** (D-421) |
| 3 | 15 | Edit for Group Role Mapping, Break Glass Accounts, API Client Mappings | | **Done** (D-422) |
| 4 | 8 | Safes list page | 12 | **Done** (D-423) |
| 5 | 17 | The analyst's flow: links, back to the filtered list, next and previous | 8 | **Done** (D-424, D-425) |
| 6 | 1, 15 | Exception approvals (0 to 3) and edit until approved | | **Done** (D-426) |
| 7 | 2 | Exception reminders and what happens at expiry | 1 | **Done** (D-427) |
| 8 | 22 | API-key limits: per-key permissions | | **Done** (D-428) |
| 9 | 3 | Scoping by Safe membership; Auditor and admin roles | | **Done** (D-429) |
| 10 | 13 | Notifications: failures, exception events, digests, a webhook channel | 1, 2, 3 | **Done** (D-430, D-431, D-432) |
| 11 | 20 | Monitoring: status-only health endpoint, backup results | 13 | **Done** (D-434) |
| 12 | 19 | A schedule per data feed | | **Done** (D-435) |
| 13 | 4 | Owners from the directory | | **Done** (D-436, D-437) |
| 14 | 16 | Dashboard and KPI filters, period comparison | 3 (scope) | **Done** (D-438, D-439) |
| 15 | 18 | Saved views and column chooser | | **Done** (D-440, D-441) |
| 16 | 9 | One record's change history | | **Done** (D-442) |
| 17 | 7 | Program goals and forecast | 16 | **Done** (D-443) |
| 18 | 5 | Scheduled report delivery | 18, 12 | **Done** (D-444) |
| 19 | 11 | What each source discovered; Privilege Cloud Direct and PSM; Bulk Onboarding | a Privilege Cloud lab tenant; the customer's answer | |
| 20 | 21 | Safe Access Policies: more than first match | the customer's example | |

## Items

### 12. Exports (step 1)
Add CSV and Excel export, with the page's current filters and sort, through the shared `ReportExportButtons` and an `/export` endpoint like the others:
- **Lists:** Targets, Access Groups, Risk Exceptions, Applications (Admin > Application Mapping). Where the list has an import, the export uses the import template's columns, so a file can be exported, changed and imported back.
- **Reports:** CyberArk Applications (and an AppID's Safes), Safe Access, DNA Accounts.
- Later steps add theirs as they're built: the worklists (14), Safes (8).

### 14. Exception worklists (step 2)
The approval and overdue worklists get the overdue report's filter, sort, paging and export. After step 6 the approval worklist lists the exceptions waiting for the signed-in user's approval.

### 15. Correcting records (steps 3 and 6)
- **Step 3:** edit pages for Group Role Mapping, Break Glass Accounts and API Client Mappings (today create and delete only), audited like the others.
- **Step 6:** a Pending exception can be edited by its requester or anyone with ApproveExceptions; any edit clears its approvals (audited, and the approvers are told, step 10). An Active exception stays as today: extend review or revoke.

### 8. Safes list (step 4)
`/safes`: Safe name, Application, number of accounts, highest risk score, CPM, number of members, Safe Access Policy result; filter, sort, paging, export; each row opens the Safe's page.

### 17. The analyst's flow (step 5)
Walk the flow first and write it into `Design_Application-Structure.md`: Dashboard KPI, then the filtered Accounts list, an account, its Safe, Target, Application, exception, and back. Then add what's missing:
- Account to its exception; Safe to its Application; Access Group to its targets and members; Safe Access report to the Safe; SoD report to the exception and the account; a report's names to their pages throughout.
- "Back to the list" keeps the list's filters and page (they're in the address already); next and previous record on a detail page opened from a list.

### 1 and 15. Exception approvals (step 6)
- Setting **Approvals required**, 0 to 3, default 1 (with the other exception settings). 0 keeps today's behaviour: a new exception is Active at once.
- New statuses **Pending** and **Rejected** (with a reason: *Rejected by approver* or *Expiration*). A new exception is Pending until it has the required number of approvals, each from a different user with ApproveExceptions who isn't the requester; then Active, with the date of the last approval. An approver can reject with a comment.
- The number required is stored on each exception when it's requested, so changing the setting doesn't change exceptions already waiting.
- Only an Active exception can be linked to an account for Risk Accepted or Excluded (D-77, unchanged).
- Imported exceptions (D-183) were approved in another tool and stay Active on import.

### 2. Reminders and expiry (step 7)
- Settings: **remind before the review date** (a list of days, e.g. 30, 7, 1; extends today's single `OwnerReminderDays`) and who gets the reminder (requester, approvers, Application owner, a notification list); the time it goes out is the daily digest time that exists today.
- Setting **at expiry**, applied after a grace period of N days past the review date:
  - *Notify only* (today's behaviour);
  - *Reject*: status Rejected, reason Expiration; each linked account's Risk Accepted or Excluded status changes to a status the customer chooses, and the link is removed. Audited and emailed.
- The unused `Expired` status in `web.dim_exception_status` is retired in favour of Rejected with reason Expiration (old filters mapped).

### 13. Notifications (step 10)
- **Failures:** a data feed, a scheduled backup, an AD discovery run or a DNA import that fails.
- **Exceptions:** requested (to approvers), approved, rejected, edited (approvals cleared), expiring, expired.
- **Digests:** accounts past their target remediation date; Safes newly failing their Safe Access Policy.
- **Recipients by Application or Safe:** a recipient can be limited to chosen Applications.
- **A webhook channel** beside email (a JSON POST to a URL kept in the Secrets Store). Teams and Slack message formats are checked against their current documentation when this is built.

**Answers (the user, 2026-12-21).** Three PRs: (a) failures, exception events and the two digests; (b) recipients limited to Applications; (c) the webhook channel. "Requested" goes to the type's recipients, with target role Approver at first (who holds ApproveExceptions isn't stored). A recipient limited to Applications gets only the Application-related emails (exception events, reminders and overdue reviews, overdue remediation, newly failing Safes, CPM health), each listing only their Applications' rows; system emails go to unlimited recipients only. Each webhook picks its notification types and a format: generic JSON, Microsoft Teams (Workflows webhook, Adaptive Card) or Slack (incoming webhook); the URL is kept in the Secrets Store.

**Part a built (D-430, 2026-12-21):** DataFeedFailed, BackupFailed, AdDiscoveryFailed, RiskExceptionRequested, RiskExceptionDecided, RiskExceptionEdited, RemediationOverdue, SafeAccessPolicyFailing (`Design_Notifications.md`). A *missing* scheduled backup is step 11's.

**Part b built (D-431, 2026-12-21):** a recipient can be limited to chosen Applications (`Design_Notifications.md`).

**Part c built (D-432, 2026-12-21):** webhooks (Teams, Slack, JSON), each with its types; the URL is a stored credential's password (`Design_Notifications.md`). Not yet tried against a real Teams or Slack channel.

### 20. Monitoring (step 11)
- A status-only health endpoint for load balancers and monitoring: `Healthy` or `Unhealthy`, no detail, with a setting to turn it off. The detailed checks stay on the signed-in Deployment page (D-96).
- The backup check reports the last scheduled backup's result and age, not only the folder's permissions; a failed or missing backup is a warning and an email (step 10).
- Optional: `RESTORE VERIFYONLY` on the newest backup after it's written.

**Built (D-434, 2026-12-21).** The user's answers: the endpoint is anonymous and on by default, Unhealthy only when the database can't be read; a backup is missing after 25 hours without a success; verify is a setting, off. `GET /api/health`, a Scheduled Backup check on the Deployment page, the BackupMissing email and **Verify each scheduled backup** (`Design_Admin-Deployment-Management.md`).

### 19. A schedule per data feed (step 12)
Each feed gets its own time (or times, or an interval); `DataFeedRunTime` stays as the default for feeds that don't set one.

**Built (D-435, 2026-12-21).** The user's answers: times and days, no interval; a feed that falls due while another runs is queued; times inside business hours are allowed (the page warns); the purges stay at `DataFeedRunTime`. Script 101, `FeedSchedule`, the feed page's **When it runs** and the list's **Schedule** column (`Design_Data-Sources.md`, section 3).

### 22. API-key limits (step 8): option C chosen

Today a key gets its role's permissions minus nine that are never granted (`ApiAccessRules.NeverGranted`) and can't be given the Admin role. `Design_API-Access.md` says keys can't reach Admin pages at all, which the code doesn't enforce: a key can, for example, start a pull or a data feed (`ManageDataSources`).

| Option | What a key can do | Security effect |
|---|---|---|
| A. Make the code match the doc: no admin permission at all | Read data, edit records its role allows; no settings, sources, feeds or pulls | Smallest damage from a leaked key. Breaks any automation that starts a pull or a feed. |
| B. Keep the code, correct the doc | Everything its role can, except the nine | A leaked key tied to a broad role can change data sources and settings outside the nine. Relies on the admin choosing a narrow role. |
| C. **Per-key permissions** (recommended) | Chosen when the key is made: a subset of its role's permissions (never the nine); read-only by default | Least privilege per caller; a leak exposes only what that caller needed. Small UI and table change; existing keys keep their current rights until edited. |
| D. Read-only keys only | View permissions only | Safest; no writes by script at all. Rules out imports and starting pulls by script. |

### 3. Scoping by Safe permissions (step 9): option A chosen, Auditor widened

**Roles (suggested).** The seeded roles are Admin, Viewer, Analyst, Approver and Auditor (today: the Audit Log only). Proposed:
- **Admin:** every permission, sees everything (unscoped).
- **Auditor:** read-only, sees everything (unscoped): every page, report and export, the Audit Log and the settings, no changes. **The seeded Auditor role is widened to this** (the user, 2026-12-19); existing Auditor users gain read access.
- **PAM Team:** today's Approver, unscoped: works across all Safes.
- **Application Owner / Analyst:** scoped: sees and edits only what their Safe permissions reach.
- A role gets a **Sees all data** switch; every other role is scoped.

**What scoping is based on:**

| Option | How a scoped user's data is found | For | Against |
|---|---|---|---|
| A. **Safe membership from the PVWA** (recommended) | The Safes the user is a member of, directly, through a Vault group or through a directory group (already pulled for "Who can use this account", from Self-Hosted Direct's Safe members and Privilege Cloud's entitlements), with a chosen permission (e.g. List accounts); their accounts, targets and exceptions follow | No upkeep in BlueTrack; matches CyberArk | Safe membership isn't ownership; PAM admins are members of every Safe (give them an unscoped role); changes show after the next pull |
| B. Application assignment in BlueTrack | The Applications a user (or directory group) is assigned to, and their Safes | Matches ownership | Someone has to keep the assignments |
| C. Both (union) | Either rule grants | Covers Safes without an Application | Two places to check when access looks wrong |

Scoping applies everywhere data is read: lists, reports, exports, the dashboard, API keys (by their role) and scheduled reports (by the subscriber).

**Built (D-429, 2026-12-21).** Answers: nothing changes on upgrade (every role sees all data until an admin turns it off); the Safe right is List accounts; the Auditor gets every page, report and export now; the Approver keeps its name and sees all data. Row-level security scopes accounts, Safes, Safe members, progress and Risk Exceptions, so every list, export, dashboard figure and report built on them follows. How it works: `Design_Authorization-Model.md` ("Scoping by Safe membership"). Follow-ups, still to build:
- Scope the pages not keyed by Safe or account: Pending Accounts, Discovered Accounts, Targets and Access Groups, DNA reports, Trends (daily snapshots), and the Audit Log's entries for out-of-scope records.
- Read-only settings pages for the Auditor.
- A scoped API key sees nothing today (it has no Vault identity): decide whether a key can be scoped to its owner's or a chosen set of Safes.
- A sign-in through OIDC or SAML without a SID claim matches AD group members only by DOMAIN\user, which such tokens rarely carry; matching by UPN would need AD Discovery to store it.

### 4. Owners from the directory (step 13)
- Owner picked from the directory: the LDAP domains already set up for AD discovery, and Entra ID through Microsoft Graph (a new integration: its app registration and permissions are checked against Microsoft's documentation when built).
- Stored: display name, UPN, email, directory object ID and which directory. The free-text `OwnerName` stays for imports and is matched to the directory where it can be.
- Uses: emails to the owner (step 10's recipients), a **My accounts** filter for a BlueTrack user whose UPN matches, owner columns in exports and imports.

**The user's answers (2026-12-22):** the account's Owner and the Application's Owner and Technical contact; AD (Use for integration domains) now, Entra ID later; exact automatic matching; a person who left stays the owner, flagged, with no emails; owner emails configurable per notification type, nothing changing on upgrade; **My accounts** and the export/import columns deferred (`Planning_Backlog.md`). Built in two parts.
**13a built (D-436, 2026-12-22):** directory people, the picker, matching, refresh and the Owner filter (`Design_Directory-Owners.md`). **13b built (D-437, 2026-12-22):** owner emails, per type on Admin > Notifications (the user: RemediationOverdue, the exception reminders and expiry, OverdueRiskExceptions and CpmHealth; Application emails to the owner, technical contact or both).

### 16. Dashboard and KPIs (step 14)
Filters on the dashboard and KPI Summary: Application, business unit, Safe, tag, owner. KPI breakdown by Application or business unit. Comparison with 7 or 30 days earlier, from `fact_account_progress_history`. The Accounts list gets Application and business unit filters.

**The user's answers (2026-12-22):** no tag filter; owner as text, as on Accounts; several values per filter; every figure follows the filters and a figure opens its list with them; kept in the page address only; the comparison on the Dashboard and KPI Summary, 7 days by default (30 or off), counting the past with today's Application and Safe membership (as Trends, D-221); the breakdown on KPI Summary, with export. Built in two parts.
**14a built (D-438, 2026-12-22):** the filters on the Dashboard, KPI Summary, Stage/Status Summary, Overdue/At-Risk and both exception worklists, and the Application, business unit and several-Safe filters on Accounts. **14b built (D-439, 2026-12-22):** the 7/30-day comparison on the Dashboard and KPI Summary, and the KPI breakdown by Application or business unit with export.

### 18. Saved views and column chooser (step 15)
Per user, per list: save the current filters, sort and columns under a name; optionally share a view with everyone; choose and order columns, remembered per user. Stored server-side.

**The user's answers (2026-12-22):** the main working lists (Accounts, Safes, Risk Exceptions, Targets, Access Groups); sharing needs a new permission (Admin and Analyst by default); the column chooser on the same lists, exports keeping every column (so an Accounts export can still be imported back); one default view per user per list, which opening the list applies. Built in two parts.
**15a built (D-440, 2026-12-22):** saved views, sharing and the default view. **15b built (D-441, 2026-12-22):** the column chooser (choose and order columns, remembered per user and saved in a view).

### 9. One record's change history (step 16)
The Audit Log filters by record (entity and key). A **History** tab on Account, Target, Access Group, Exception, Application and Safe pages lists who changed what, with before and after values, from the audit log.

**The user's answers (2026-12-22):** whoever may open the record sees its History, who changed it included, within their data scope; the record and its direct parts (an account's risk score, deletion, links and risk exceptions; a Safe's Application and access reviews; an Application's Safes and exceptions); an account's also shows the nightly snapshot's stage, status and risk level changes, with no person; a collapsed section that loads the 50 newest when opened, with Show more.
**Built (D-442, 2026-12-22).**

### 7. Program goals and forecast (step 17)
Goals: a target share of accounts at a stage or status by a date, overall or per Application or business unit. Trends shows the goal line, the actual, the pace (over the last N weeks) and the projected completion date; the dashboard shows each goal as on track or at risk.

**The user's answers (2026-12-22):** a goal counts % Compliant, the share at or past a stage, or the share with a status; a new permission ManageGoals (Admin and Analyst) manages them; the pace is the last 4 weeks in a straight line (on track when it reaches the target by the date, at risk otherwise or with no progress); a Goals card on the Dashboard and the goal on Trends, managed on their own page.
**Built (D-443, 2026-12-22).**

### 5. Scheduled report delivery (step 18)
Subscriptions: a report or saved view, a format (CSV or Excel), a schedule (daily, weekly, monthly, a time), recipients. The report runs with the rights and scope of the user who made the subscription. Size limit on attachments; a link instead when it's over.

**The user's answers (2026-12-22):** every export can be scheduled, with the page's filters and sort (Schedule... beside the export buttons); a new permission ScheduleReports (Admin and Analyst) plus the report's own permission, and administrators see and stop everyone's; recipients only at allowed email domains (a setting; none set: only the subscriber's own address); over the size limit (10 MB, a setting) the email links to the page with the same filters; a run uses the subscriber's permissions and Safes as of their latest use of BlueTrack, and waits (emailing them) after 30 days without sign-in or stops when they've lost a permission; the last run and result are shown and failures emailed, a mail-server failure retried for up to an hour; a Scheduled Reports page in the user menu.
**Built (D-444, 2026-12-22).** Then (D-445) a mail-server failure is retried with a back-off: 5 minutes, doubling, six retries, never past the next run.

### 11. Backlog items (step 19)
- **What each source discovered:** a page per source run (LDAP objects found, a pull's accounts, Safes and members), like DNA's.
- **Privilege Cloud Direct and PSM for Privilege Cloud:** need a Privilege Cloud lab tenant and its API sign-in (backlog).
- **Bulk Onboarding Template import:** waiting on the customer's answer (backlog).

### 21. Safe Access Policies (step 20): proposal
A setting for how policies combine: *first match* (today), *all matching must pass*, or *any matching passes*; the report shows every policy that applies to a Safe and which failed; rule templates. Waiting on the customer's example Safe to confirm which mode they expect.

## Not planned
- **6. Ticketing (ServiceNow, Jira):** future; kept in the backlog.
- **10. Changing CyberArk:** BlueTrack is reporting-only (D-418).
