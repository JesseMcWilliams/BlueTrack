# User Guide

**Blueprint Progress Tracking Web Interface**

## Scope

This is a task-oriented, "how do I use this" guide for BlueTrack administrators working in the web UI — distinct from the `Design_*.md` documents in `Claude_Docs/`, which record *why* something was built a particular way, not how to operate it day to day.

**Scope note**: this guide now covers every page in the application inventory (`Claude_Docs/Design_Application-Structure.md`) — the core analyst workflow (Dashboard, Account Progress, Risk Exceptions, Reports), Targets/Access Groups, and every section of the Admin hub. Each section was written from the actual Vue component source, not guessed. Kept up to date feature by feature as the app changes, rather than a one-time snapshot — if a page's UI changes, its section here should be revisited.

## Getting Around

The top navigation reads **Home | Dashboard | Access Groups | Accounts | Safes | Exceptions | Targets | Reports | Admin | Help**, with a menu showing your name on the right: **Profile & Preferences**, **About** (shows BlueTrack's version) and **Sign out**. **Access Groups** appears only with `ManageAccessGroups`, **Targets** only with `ManageTargets`, and **Admin** only if you can open at least one Admin section. The entry for the area you're in is marked; an account's page marks **Accounts** and a Safe's page marks **Safes**. Inside **Admin** and **Reports**, the sidebar lists only the pages you may open, in titled groups, and marks the one you're on. Every page except Home shows a breadcrumb trail at the top so you always know where you are. Wherever a page or report names an account, Safe, exception, target, access group or application, the name opens that record's page, if your permissions let you open it; otherwise it's plain text. On a record you opened from a list (Accounts, Safes, Exceptions, Targets, Access Groups), **‹ Previous** and **Next ›** at the top step through the rows that list was showing, in its filter and sort; they stop at the end of the list's page.

On a narrow screen (under about 900 pixels wide, such as a phone), the top navigation wraps onto more lines, the Admin and Reports sidebars sit above the page instead of beside it, and a wide table scrolls sideways inside the page.

Seeing tracked data (the Dashboard, Accounts, Exceptions and most reports) needs a role with `ViewDashboard`. Without it, those pages show **Access Denied**. An administrator's changes to roles or group mappings apply straight away. A change to your own group membership (for example, being added to an AD group) can take up to 15 minutes; **Reload My Rights** on **Profile & Preferences** picks it up straight away with Windows sign-in; with a single sign-on provider, sign out and back in.

When BlueTrack refuses a save or delete, the page says why: for example, a name, identifier or score range that's already used, something still in use by other records, or a record someone else changed first. A save that takes you back to a list shows a line such as "*name* saved." there. An empty list says whether nothing exists yet or nothing matches your filters. A list shows its page controls (and the **Rows per page** choice beside them) only when it has more than one page.

**Home.** Signing in opens **Home**: a greeting, your roles, a card for each area you can open (the **Accounts** and **Exceptions** cards also show what needs action, such as the number of accounts overdue or at risk, exceptions past their review date and, with `ApproveExceptions`, exceptions awaiting approval; each count opens its worklist) and, if your roles include `ViewDashboard`, the Key Progress Indicators (everything discovered, all accounts, in scope, onboarded, managed, compliant, each with its share of the step before; click a count to see those accounts). The **Dashboard** has its own entry in the top nav.

**Pages you can't open.** The top nav and Home show only the pages your roles allow. A page your roles don't allow shows **Access Denied**, with **Go to Home** and **See my roles**; an address with no page behind it shows **Page Not Found**. If you're signed in but have no role at all, BlueTrack shows only a "You don't have access to BlueTrack yet" page with your name, what to ask an administrator, and **Check again** (it re-reads your roles once they've been given).

**Help.** **Help** in the top navigation opens these guides inside BlueTrack. Type words in **Search the help** to list the sections that contain all of them, best first, with the words marked; click one to open the guide at that section. The search stays in the address, so you can share it. The list on the left opens a whole guide; links between guides stay in Help. The administration guides are listed for people who may open Admin. Help shows the guides as they were when BlueTrack was installed or upgraded.

**Sharing a view.** The Accounts, Targets, Access Groups and Risk Exceptions lists, the Audit Log, and the Trends, Discovered Accounts, Risk Score, Overdue / At-Risk and Accounts Flagged for Deletion reports keep their filters, sort and page in the page address. Copy the address to share exactly what you see, or bookmark it. Opening a row and coming back (Save, Cancel or the breadcrumb) returns you to the list as you left it.

## Signing in

**Where**: the **Sign in** page (`/login`), which opens on its own when you aren't signed in.

How it behaves depends on the **Default sign-in method** your administrator sets (Admin > Identity Providers):
- **Windows** is the default: you're signed in silently and land on the page you asked for (**Home** by default). If that doesn't finish, the page lists the methods; choose **Continue** next to Windows. If it still fails, the page says "Windows sign-in didn't complete"; check any credentials your browser asked for and choose **Continue** again.
- **OIDC or SAML** is the default: you go straight to your organization's identity provider, sign in there, and come back to BlueTrack.
- **No default**: the page says "Choose a sign-in method:" and lists every enabled method. The default, if there is one, is marked *(default)*.
- If your administrator turned on **Remember each browser's last method**, the page starts the method you last signed in with on this browser instead of the default. After you sign out, the page lists the methods without starting one, so you can pick another.

Each method also has its own direct address, which uses that method whatever the default is: `/login/windows`, `/login/oidc` and `/login/saml` (after the site's address, e.g. `https://<server>/login/saml`; the Identity Providers page shows the full addresses). Your administrator may give you one of these, or use it as the launch link of an app tile in your identity provider. A direct OIDC or SAML address goes to the identity provider without a Windows prompt first. If that method isn't enabled, the page says "That sign-in method isn't enabled. Choose one below."

If you sign in with OIDC or SAML and your identity provider sends no full name, BlueTrack shows your username instead.

### Signing out

Open the menu with your name at the right of the top nav and choose **Sign out**. BlueTrack ends your session and shows the sign-in page with "You're signed out."; it doesn't start the default sign-in method again on its own.

- **Windows sign-in:** if Windows Integrated is the default method, going to any other page signs you straight back in with your Windows account. To use another account, choose another method on the sign-in page.
- **SSO (OIDC or SAML):** you're signed out of BlueTrack, not out of the identity provider. Choosing the same method again may sign you in without asking for your password, if your session with the identity provider is still open.

**Inactivity.** If you don't use BlueTrack for the Idle Timeout your administrator set (30 minutes by default), it signs you out and the sign-in page says so. About two minutes before, a warning says when you'll be signed out; **Stay signed in** keeps you signed in. Using BlueTrack in any tab counts as activity for all of them. After an inactivity sign-out, signing in again takes you back to the page you were on.

## Dashboard

**Where**: **Dashboard** in the top nav (`/dashboard`).

Four at-a-glance summaries, each linking into the full report/worklist behind it. The two that need someone's attention come first, side by side:
- **Overdue / At-Risk Accounts** — a count of accounts past their target remediation date. Links to that worklist.
- **Risk Exceptions Needing Attention** — a count of exceptions past their review date (everyone sees this). If you hold `ApproveExceptions`, you also see how many exceptions are waiting for your approval.

Below them, the two charts, side by side on a wide screen; each pie has a legend naming its colours:
- **Accounts by Stage** — a table plus a small pie chart of how many accounts sit at each Blueprint stage, with a count of how many are Complete. Each stage's count opens the Accounts list filtered to that stage. Links to the full Stage/Status Summary report.
- **Key Progress Indicators** — the four KPI Summary ratios (In Scope vs. All Accounts, Onboarded vs. In Scope, Managed vs. Onboarded, Compliant vs. Managed) as percentages, plus a pie chart breaking every account into exactly one of six buckets: Out of Scope, Archived, In Scope-Not Onboarded, Onboarded-Not Managed, Managed-Not Compliant, or Compliant. Links to the full KPI Summary report.

## Account Progress

**Where**: **Accounts** in the top nav (`/accounts`).

### The list

**Search** finds accounts whose username, address or account name contains what you type. An account with no username is listed by its CyberArk account name, marked *(no username)*; click it to open the account. Filter by Stage, Status, Risk Level, or Owner (a "contains" text match) — filters stack together; **Search** and **Owner** search once you pause typing, not on every keystroke; **Clear filters** removes them all. A count opened from the KPI Summary adds its own filter, named above the list ("Showing the accounts counted in the KPI Summary as: ..."), with **Show all accounts** to remove it. Click any column header to sort by it; shift-click another header to add it as a secondary sort key (a small numbered arrow shows the resulting priority). Click an account's **Username** to open it.

A **⚠** next to a username means the account is flagged for deletion: it's in a safe matching the safe decommission pattern, or its name matches the account pattern. Point at it (or use a screen reader) for the safe's name and any other safe the account is also in; the account's page shows the same as a notice.

**Deleted accounts** are hidden. The **Deleted accounts** filter, under **More filters** below the other filters (it opens by itself while this filter, **Linked feed accounts** or **Used as another account's** is in use), shows them alongside the others (**Show**) or on their own (**Only deleted**). A deleted account is marked **Deleted**; point at the mark to see who deleted it and why, whether CyberArk deleted it, **Deleted in CyberArk (internal Safe)** for an account in one of CyberArk's own internal Safes (which PVWA doesn't return to the Self-Hosted pull), or **Not imported (ignored safe)** for an account in a safe matching the ignored safe pattern.

**Logon and reconcile accounts.** The **Used as** column shows when other accounts use an account as their logon account or reconcile account, and how many, for example **Logon (2), Reconcile (5)**. **Used as another account's**, under **More filters**, shows only those used as a **Logon account**, a **Reconcile account**, or either. The export has the same **Used As** column (only for reading: the import ignores it). These links come from PVWA's account details, so they are known for Self-Hosted accounts.

**Address links to its target.** With `ManageTargets`, an account's address is a link to the target it names: the one the nightly load linked from that address, or the target that one is linked to. An address with no such target is plain text.

**Accounts from other systems.** An account an administrator imports from another system (an account inventory data feed) is marked **from** and the system's name. When CyberArk has the same account (the same user name and address), BlueTrack links the two: the other system's account moves from **Discovered** to **Onboarded to Vault** and is hidden, so the list and the reports count the account once, as its CyberArk account. Set the **Linked feed accounts** filter (under **More filters**) to **Show** to see them; each is marked **Linked**, and the mark opens its CyberArk account.

### Exporting and importing the list

**Export CSV** and **Export Excel** above the list download every account the list's filters match (not only the page shown), in its sort order: **Account Key**, the account's Username, Address, Account Name and Safe, its **CPM Status** and whether it is **Managed by the CPM** (these six are only for reading), and the fields you can edit (Stage, Status, Risk Level, Account Type, Source of Record, Application, Owner, Business Unit, the two dates and Notes), and the **Risk Score Override** with its **Override Reason**.

With `EditAccountProgress`, **Import changes...** reads such a file back, as CSV or Excel. Change values in the file and import it. Each row's **Account Key** finds the account. A blank cell leaves that field as it is, unless you tick **Clear a field when its cell is blank** (Stage and Status are never cleared). A Risk Score Override needs a reason (its **Override Reason** cell, or the form's **Reason**); with the clear option, a blank override clears it. Names are matched ignoring case, dates are `yyyy-MM-dd`, and Username, Address, Account Name and Safe are only for reading. Each row is saved with the same rules as the edit page: an account someone else is editing is skipped, a row a rule refuses (for example an earlier stage without a **Reason**) is reported, and every change is in the Audit Log. At most **Bulk Edit Max Accounts** rows at once.

### The Safes list

**Safes** in the top navigation (`/safes`, needs `ViewDashboard`) lists every Safe BlueTrack has read, with:
- **Source** and **Application** (the BlueTrack application mapped to the Safe).
- **Accounts**: its active accounts, and **Highest risk score** among them, with its band.
- **CPM**: the CPM that manages it.
- **Members**: its direct members (users, groups and members BlueTrack couldn't resolve), not counting CyberArk's built-in users. People who are members through a group aren't counted.
- **Safe Access Policy**: **Compliant**, **Failing**, **No policy applies**, or **Not checked yet** (no check has run since it was read), with the policy's name.

Filter by **Safe name contains**, **Source**, **Safe Access Policy** result, or **Only Safes without an Application**. Click a column heading to sort (shift-click another to add a second sort). **Export CSV** and **Export Excel** hold every Safe the filters match. The filters, sort and page stay in the address, so the view can be bookmarked or shared. Click a Safe to open its page.

### A Safe's page

The Safes list, the **Safe** column on the Accounts list, and the Safe named on an account's page, open the Safe's page: the BlueTrack application mapped to the Safe (its name, code and owner; an administrator maps it on Admin > Application Mapping), its description, source, **Safe ID** (CyberArk's), managing CPM and created date, a note if the decommission or ignore patterns name it, how many accounts it holds, and its first 50 accounts. **Show all on Accounts** opens the list filtered to that Safe; **Show every Safe** there removes the filter.

### Selecting accounts for bulk actions

Tick **Select accounts for bulk actions** above the list (you need `EditAccountProgress` or `DeleteAccounts`) to add a checkbox to every row. The bar shows how many accounts are selected (and how many of those are on this page), with:
- **Select all on page**, **Invert selection on page** and **Clear**.
- **Select all matching**: every account matching the current search and filters, on every page. It refuses, with a message, if more match than the bulk limit (500 by default; Global Application Configuration).
- **Bulk edit…** (`EditAccountProgress`): opens the Bulk Edit page. Tick **Change** next to each field to set (Stage, Status, Risk Level, Account Type, Source of Record, Application, Owner, Business Unit, the two dates, and Notes, added to or replacing the existing notes; choosing no Application clears it); other fields stay as they are on each account. A field that needs a permission you don't have (see "Editing an account") can't be ticked and says which permission it needs. **Reason** is required if the new stage is earlier than an account's current one. **Apply to *n* accounts** first asks you to confirm, listing the fields it will change; a field you ticked and left blank is listed as "(will be cleared)". Risk Exception can't be bulk edited; link it on each account.
- **Delete…** / **Undelete…** (`DeleteAccounts`): asks for a reason, then deletes or undeletes every selected account.

The selection stays as you page, sort and filter. After a bulk action, a summary lists any account that was skipped and why (for example, someone else is editing it); skipped accounts stay selected.

### Deleting and undeleting accounts

With `DeleteAccounts`, an account's page has **Delete account…** (or **Undelete account…** if it was deleted in BlueTrack) in its **Deletion** section, at the end of the page, and the list has the bulk **Delete…** / **Undelete…** buttons above.
- **A reason is always required**, for undelete as well as delete. Every delete and undelete is kept, with who, when and why: open **Delete / undelete history** under **Deletion** on the account's page. Each is also in the Audit Log.
- A deleted account keeps its progress, risk exceptions and history; it's just hidden from the list, the Dashboard and the reports. A delete made in BlueTrack stays in place through the nightly import.
- **Undelete** reverses a BlueTrack delete only. An account CyberArk deleted is marked "Deleted in CyberArk" and comes back only if it reappears in CyberArk.
- An account someone else is editing is skipped, not deleted.

### Editing an account

Opening an account tries to acquire an edit lock automatically if you hold `EditAccountProgress`. If someone else already has it locked, you see "Currently being edited by" with who and since when, and a **Force Release Lock** button if you need to take over; it asks you to confirm first, since anything they've typed and not saved is lost. Without a lock you get a read-only view; without `EditAccountProgress`, the page says you can view the account but not change it. The fields are laid out in a grid, and **Save** and **Cancel** (with the **Reason** box) stay in view at the bottom of the window while you scroll the form; the reason box there is needed only when you move the account to an earlier stage.
- An account you already have open elsewhere (another tab, or a visit you left without saving) opens for editing as usual; your own lock never blocks you.
- While the page is open it keeps the lock alive. A lock with no activity for the **Account Progress Lock Timeout** (Global Application Configuration; 30 minutes on a new install) is treated as abandoned: the next person to open the account gets the lock, with no force-release needed.
- If you lose the lock while editing (it expired, or someone forced it), the page says so and who holds it now. What you typed stays on the page, but **Save** is off until you click **Take the lock again**.

Above the form, a CyberArk account also shows **Created in CyberArk:** and **Last CPM action:** (the action, its result and when) where CyberArk gives them. The account's **Safe** is named with its **Safe ID:** and **Folder:** beside it, then the account's CyberArk **Account ID:**; an account that other accounts use as their logon or reconcile account lists them (**The logon account of N accounts:**, then **The reconcile account of N accounts:**), each a link to its page, with its address and Safe; a Self-Hosted account whose details haven't been read from PVWA yet shows "(not read yet)". An account that other accounts use as their logon or reconcile account takes its folder from them, and shows no device type or "created by", because CyberArk's search can't return such an account. A Self-Hosted account also shows its **Device type:**, **Created by:** (how it was added, such as PVWA or AutoDetected), and its **Logon account:** and **Reconcile account:** when it has linked ones; a linked account that BlueTrack tracks is a link to its page. A **CPM** section shows the account's CPM status (a failure stands out, with since when), whether the CPM manages it and, if not, why, when it was last verified, reconciled and changed, and whether its platform requires PSM (Self-Hosted). If a Progress Rule moved the account to its stage, the page says which and when; if an archive rule set it to **Archived**, the page says which and when, and it stays Archived until someone changes its status (a rule then doesn't archive it again until the account stops matching the archive rules, for example after it leaves the archive folder). If an Active application-scoped risk exception covers the account, the page names it. Below the form, **Compliance** shows whether the account's Safe passed its Safe access policy at the last check (and what failed), and whether the account's compliance has been reviewed, by whom and when; with the `ReviewAccountCompliance` permission you can **Mark reviewed** (with an optional note) or **Clear review**. A review lasts until the account moves to another Safe or someone clears it.

Below the form, **Who can use this account** lists who can reach the account's Safe. Open it (the summary counts the direct members and the groups) to see the direct members first, marked **Direct**, then one row for each group that is a member of the Safe, marked **AD group** or **Vault group**, with its member count and whether it may **Use**, **Retrieve** and **List** accounts there. Click a group to see the people in it, with their names and their own rights; someone who is in a nested AD group, or in a directory group that is a member of a Vault group, is shown "through" the groups in between (a Vault group's directory groups come from CyberArk's own member lists, Self-Hosted only). An AD group's users are read from AD each night, nested groups included. A group whose AD members weren't read is still listed and says why: not found in AD (and the Vault lists no members for it), or the read failed at the last pull, in which case any members read before are shown. The line below the list says when the AD groups were last read. **CyberArk Applications that can retrieve it** lists the application IDs that may retrieve the account, directly or through a Vault group. AD groups are read each night (by the Self-Hosted Direct pull, or on their own at the same time when Self-Hosted is off) through the domains on Admin > Credentials & LDAP; applications come from Self-Hosted only.

The edit form is split into up to three tabs:
- **Details** — the governed set of editable fields (stage, status, risk level, account type, source of record, **Application**, owner, business unit, dates, notes, etc.). **Application** is the account's own application. An account in a safe that is mapped to an application already counts under that one; set it for an account with no safe (such as a pending account) or one that belongs to a different application from its safe. An Active risk exception on either application covers the account. A **Reason** field at the bottom of the form is only required if you're regressing the account to an earlier Blueprint stage than it's currently at. Some fields need a permission of their own: on a new install, **Source of Record** (Admin), **Actual Completion Date** (Admin and Approver) and **Risk Level** (Admin and Analyst). Without it you see the field read-only, with "Changing this needs the … permission." under it; your administrator sets these on Field Metadata Management.
- **Risk Score** — read-only Calculated Risk / Risk Band / Effective Risk Score, a **Recalculate** button that refreshes just this one account's score right now, and an editable **Override Score** (a Reason is required when setting one, not when clearing it back to blank). The override is saved on its own with **Save Override**; the form's Save and Cancel don't include it, and Cancel doesn't undo it.
- **Risk Exception** — only appears when Status is set to "Risk Accepted / Excluded." Pick an existing Active exception scoped to this account from the dropdown, or click **+ Create New Exception** to add one inline without leaving the page.

Saving (or Cancel) returns you to the Accounts list as you left it.

## Risk Exceptions

**Where**: **Exceptions** in the top nav (`/exceptions`).

### The list

The list shows **Active** exceptions until you change the Status filter: **All**, **Active**, **Pending** (waiting for approval), **Rejected**, **Expired (past review date, or rejected at expiry)** (Active exceptions whose review date has passed, and those rejected at expiry or imported as Expired) or **Revoked**. Filter by Scope (Account/Application) too. If you hold `RequestExceptions` or `ApproveExceptions`, a **+ New Exception** button appears above the filters. **Reviews overdue** and **Approval worklist** (the latter with `ApproveExceptions`) open the worklists below. Click an Exception ID to open it.

**Export CSV** and **Export Excel** download every exception the Status and Scope filters match, in the list's sort, with its justification, ticket and source. (The exceptions import is for exceptions approved in another tool, so this file isn't meant to be imported back.)

Columns: Exception ID, Scope, Approved By, Approval Date, Review Date, Status, **Approvals** (how many it has of the number it needs), Justification and **Source**. An account's name in Scope opens the account. Source names the tool and ID an imported exception came from, as a link when the import gave one; it's blank for exceptions created in BlueTrack.

With `ApproveExceptions`, tick **Select exceptions for bulk actions** for checkboxes and the selection bar (see Account Progress, "Selecting accounts for bulk actions"): **Extend review…** sets a new review date on every selected Active exception (a re-approval), and **Revoke…** revokes them after you give a reason. Exceptions that aren't Active are skipped and listed. **Approve…** adds your approval to every selected Pending exception (a comment is optional), and **Reject…** rejects them after you give a comment; the ones you can't approve or reject (you requested it, or already approved it) are skipped and listed.

### Importing exceptions approved in another tool

With `ApproveExceptions`, **Bulk Actions** (next to **+ New Exception**) opens the import page. **Download template**, fill one row per exception, choose the file and click **Import**.
- Each row gets a new BlueTrack Exception ID; the result lists the new IDs next to the source IDs.
- **SourceTool** and **SourceExceptionId** are required; the same tool and ID imported twice is an error. **SourceUrl** (optional) is a link to it in that tool.
- The exception covers either an account (**AccountUserName** + **AccountAddress**, both required, an exact match, so an account without an address can't be matched) or an application (**ApplicationCode**).
- **Justification**, **ApprovedByName** (the approver in the other tool), **ApprovalDate** and **ReviewDate** are required, with dates as yyyy-MM-dd. **Status** (Active, Expired or Revoked) is optional and blank means Active; Expired is stored as Rejected, reason Expiration; **ExternalTicketReference** is optional.
- **LinkToAccountProgress** = Yes also sets the account to Risk Accepted / Excluded, linked to the exception (Active account exceptions only).
- A bad row is reported with its row number; the other rows still import.

An imported exception's page shows its **Approved By** (the other tool's approver), **Source**, and **Imported** (when and by whom).

### Creating one

Choose Account or Application scope. For Account scope, type part of the user name, account name or address in **Account:** and choose the account from the list; Application scope gets a dropdown. Fill in Justification, Review Date, and an optional External Ticket Reference, then **Create Exception**.

If your organization requires approvals (Admin > Global Application Configuration, **Approvals required for a Risk Exception**, 1 by default), the form says how many, and the new exception is **Pending** until that many approvers other than you approve it. When no approval is required, only approvers can create an exception, and it is Active at once.

### Managing an existing exception

An exception's page names what it covers: the account (a link to it) or the application. It shows who **Requested** it and when, and its **Approvals** so far (who, when and any comment) against the number it needs. An application exception also lists the **Accounts covered** right now, each linked, with its safe; a long list shows the first ones and the total. A revoked exception shows who revoked it, when, and the reason.

While an exception is **Pending**, its page offers what you may do:
- **Approve** (approvers who didn't request it and haven't approved it yet), with an optional comment. The last approval it needs makes it Active. If it was requested from an account's page, that account is set to Risk Accepted / Excluded at the same moment; if someone is editing the account just then, the page says so and offers **Apply to the account** for later.
- **Reject** (approvers who didn't request it), with a comment, which is required. A rejected exception shows who rejected it, when and why.
- **Edit** (its requester, or an approver): change the justification, review date or ticket. Saving clears the approvals it has, so it needs them again. A **Rejected** exception can be edited, and so sent back for approval, only if your administrator allows it; otherwise ask for a new one.

While an exception is Active, its edit page offers:
- **Re-approve** — pick a new date and click **Extend Review Date**; nothing else changes.
- **Revoke** — enter a **Reason to revoke** (required) and click **Revoke Exception**; after you confirm, it ends immediately. There's no undo. The reason is recorded in the Audit Log.

An exception that's no longer Active can't be re-approved or revoked; if someone else changed it first, the page says why.

### Worklists

- **Approval Worklist** (`Exceptions > Approval Worklist`, requires `ApproveExceptions`) — the Pending exceptions waiting for your approval: ones you didn't request and haven't approved yet. It shows who requested each one; click a row to open it.
- **Overdue Reviews** (`Exceptions > Overdue Reviews`) — Active exceptions past their Review Date, needing re-approval or revocation. It opens with the oldest Review Date first.

**Reminders and expiry.** If your administrator turned on the RiskExceptionReminders notification and your BlueTrack user has an email address, you get an email 30, 7 and 1 days (or the days your organization set) before the review date of each Active exception you requested or approved. If your organization chose to reject exceptions at expiry, an exception still past its review date after the grace period (7 days by default) is **Rejected** with reason *Expiration*. Accounts set to Risk Accepted / Excluded with it move to the status your organization chose (In Progress by default), and you get an email. To keep an exception, extend its review date before then.

Both worklists have the list's **Scope** filter, sortable columns (click a heading; shift-click another to add it as a second sort), pages, and **Export CSV** / **Export Excel** for every row the filter matches.

## Reports

**Where**: **Reports** in the top nav (`/reports`). The reports are listed in a column on the left (as in the Admin hub), in four groups: **Progress** (Overdue / At-Risk, Stage/Status Summary, KPI Summary, Trends), **Reconciliation and discovery** (Reconciliation Review, Possible Account Matches, Unresolved Entitlement Members, Discovered Accounts, Pending Accounts, DNA Accounts, DNA Hard-Coded Credentials), **Risk and access** (Risk Score, Risk Exception SoD, Safe Access, Safe Administrators, CyberArk Applications, CPM Health, Logon and Reconcile Accounts) and **Decommission** (Safes Flagged for Deletion, Accounts Flagged for Deletion). The chosen report fills the right. Only the reports you may open are listed: a report marked with a permission below needs it, and the others need `ViewDashboard`. **Reports** in the top nav opens the first report you may see.

**Exporting.** Every report has **Export CSV** and **Export Excel** buttons. The file holds every row that matches the report's current filters and sort, not just the page you see, with the same columns in the same order. Anyone who can view a report can export it. If more rows match than the **Export Max Rows** limit your administrator set (100,000 unless changed), the export is refused with the number of matching rows: narrow the filters and export again. Each export is recorded in the Audit Log (event type `ReportExport`). The file is named `BlueTrack_<Report>_<date-time>`.

- **Overdue / At-Risk** — accounts past their target remediation date that aren't yet Complete, with **Days overdue**, a **Search:** box, sorting and pages.
- **Stage/Status Summary** — an account count per Stage × Status cell, with row totals. Each count opens the Accounts list showing those accounts.
- **Reconciliation Review** (requires `ConfirmReconciliation`) — unconfirmed matches between a Self-Hosted and a Privilege Cloud account, for review only: the page has no confirm or reject buttons. To link accounts from data feeds to CyberArk accounts, use Possible Account Matches.
- **Possible Account Matches** (requires `ConfirmReconciliation`) — accounts from other systems that may be a CyberArk account (same user name; the addresses agree by host name or DNS). Each account's name opens it. **Link** (after a confirmation) treats them as one account, as an exact match would; **Dismiss** (also after a confirmation) means they're different, and the pair isn't suggested again. Tick **Show dismissed matches** to see dismissed pairs, with **Restore** to bring one back. Both are recorded in the Audit Log.
- **Unresolved Entitlement Members** — Safe entitlements whose member BlueTrack can't match to a user or group, with the member's name, ID and **Source** (Privilege Cloud or Self-Hosted). Self-Hosted members that match no user or group are listed too. The nightly load matches a member by its exact name (ignoring case) when exactly one user or group has that name; the rest are listed here, typically built-in cloud roles or CyberArk Identity / Entra ID identities. Tick **Show resolved** to also list resolved members, with how each was resolved: *Matched by name*, *Linked by* someone, or *External / cloud role*. If you hold `ConfirmReconciliation` (Approvers and Admins), **Resolve** opens a short form: link the member to a user or group (type at least 2 characters to search; the one user or group with exactly the member's name is filled in for you), or choose **External / cloud role** (for a Self-Hosted member, **External (not a Vault user or group)**) with an optional note. A member is linked only to a user or group of its own source. A resolution applies to that member on every safe, takes effect at once and is kept through the nightly load; **Undo** removes it, so the member is matched by name again or listed as unresolved. Both are recorded in the Audit Log (event type `EntitlementMemberResolution`).
- **Safe Administrators** — who can manage Safes: everyone who holds **Manage Safe** or **Manage Safe Members** on a Safe, directly or through a Vault or AD group (**How**), and whether they hold **Full rights** (every account, folder, member and audit permission; the request-approval levels aren't counted). CyberArk's built-in users (such as Master, Administrator and the component users) are hidden until you tick **Show CyberArk's built-in users**; the page says how many rows that hides. Built-in groups such as Vault Admins aren't hidden: the people in them are listed. **Only full rights** and a **Safe or person** search narrow it. **Show: By person** lists each person once with how many Safes they hold each right on, most full-rights Safes first. The export follows the view and the built-in choice.
- **CPM Health** — every account whose CPM status is failure (the CPM couldn't verify, change or reconcile it at its last try), longest failing first, with its last CPM action, last verified and changed dates, whether the CPM manages it, and its owner. Export it like the other reports.
- **Logon and Reconcile Accounts** — every account that other accounts use as their logon or reconcile account (from PVWA's account details, Self-Hosted): how many accounts use it each way, the Safes those accounts are in, and its CPM status and last verified, reconciled and changed dates. If one of these fails or is deleted, the CPM can't log on to or reconcile the accounts that depend on it, so failing and deleted ones come first, then the most used. One BlueTrack doesn't track is named as PVWA gives it (Safe\Name) and marked "(not in BlueTrack)". Export it like the other reports.
- **CyberArk Applications** — the application IDs (AppIDs) defined in Self-Hosted CyberArk, read each night: description, business owner, status (Enabled, Disabled, or Deleted in CyberArk), allowed hours, how each authenticates (machine address, OS user, path, certificate; a hash is shown without its value), how many accounts and Safes each can retrieve from, the **Highest risk score** among those accounts, and the **Application risk score**: that score lowered for each kind of authentication method the application has (the discounts are on Admin > Risk Score > Defaults; an application with no method keeps the whole score, and its page warns about it). Click an AppID to open its page: its details, its authentication methods (with their comments), and **Safes it can retrieve from**, highest risk score first, each with its number of accounts (which opens them on Accounts), their highest risk score and **How** the application reaches the Safe (Direct, or Via Vault group). **Export CSV** and **Export Excel** there download that list of Safes.
- **Risk Score** (requires `ViewRiskReport`) — every account's Computed/Override/Effective risk score and Risk Band, sortable, with a **Recalculate Now** button (it recalculates every score; it needs `ManageTargets`), bulk **Set override...** and **Clear override...** on the accounts you select (it needs `EditAccountProgress`; setting one needs a reason) and a per-account click-to-expand drill-down showing the real Targets, Access Groups and findings (such as "Hard-coded secret on SRV01") behind that score and a link to open the account.
- **Pending Accounts** (requires `ViewDiscoveredAccounts`) — CyberArk's Pending Accounts list: the accounts its discovery found and nobody has onboarded yet, as the Self-Hosted pull last read it (when an administrator has turned on **Read the Pending Accounts list**). The page says when it was read. Each account shows its platform type, address, user name and display name, whether it is privileged (and why) and enabled, its groups, last logon, when its password was set, when it was discovered and its dependencies. **In BlueTrack** names the BlueTrack account it is: one tracked from here, or an account from another source with the same user name and address, or the same SID. Filter by **Platform type**, **Privileged**, **Enabled**, **In BlueTrack** and a **Search** (user name, address, display name, groups, OU). Click a heading to sort; shift-click to add a column. **Export CSV** and **Export Excel** give the whole filtered list. With `ManageDiscoveredAccounts`, tick accounts and **Track in BlueTrack**: each becomes a BlueTrack account (source CyberArk Pending Accounts) at the first stage. Once CyberArk has a tracked account (same user name and address), it is linked to it and moves to Onboarded, after the next pull.
- **DNA Accounts** (requires `ViewDiscoveredAccounts`) — the accounts of the latest CyberArk Discovery & Audit (DNA) workbook an administrator imported, by finding (the workbook's sheet), with their machine, account, category, group, state, password age and last login. Filter by **Finding**, **In BlueTrack** (**Tracked** or **Not tracked**), **Only unresolved SIDs** and a **Search**, then **Apply**. Click a heading to sort; shift-click to add a column. Columns your administrator restricted are blank unless you hold `ViewDnaSensitiveColumns`, and the page says how many are hidden; they're blank in an export too.
  - **In BlueTrack** names the BlueTrack account each one is (a link to it), or **No**. A DNA account matches a BlueTrack account with the same user name by its Account Type: a local account (including a SQL login) on the same machine, full or short name; a domain account whose domain is given, when the BlueTrack account's address is that domain or its first part. Groups aren't matched. An account DNA could only give as a SID is marked "Unresolved SID: DNA couldn't name this account (an account in a trusted domain, or a deleted one)." and matches only a BlueTrack account kept under that SID, such as an accepted discovered account.
  - With `ManageDiscoveredAccounts`, tick untracked accounts (the box in the heading chooses every untracked account on the page) and click **Track in BlueTrack** (up to 1,000 at a time): each becomes a BlueTrack account at the first stage, in Account Progress, with DNA as its source. Tracking makes one account per machine: the same account on two machines is two accounts. The **In BlueTrack** column then says who tracked it; accounts tracked by a DNA tracking rule (set up on Admin > Data Sources) are tracked the same way.
- **DNA Hard-Coded Credentials** (requires `ViewDnaSensitiveColumns`, for viewing and exporting) — the hard-coded credentials the latest DNA workbook found: the **Machine**, **Application** and **File** each one is in, the **Account**, the **Target system**, the **Password length** and DNA's line from the file (**Where in the file (masked)**), with the password masked. Sortable; **Search** looks in the machine, application, account, file and target. Each export is in the Audit Log.
- **Discovered Accounts** (requires `ViewDiscoveredAccounts`) — real AD accounts not yet onboarded into CyberArk, found nightly (as members of the inventoried Access Groups, or under an OU set on Admin > Data Sources) and risk-scored the same way as tracked accounts; an account found under an OU scores at least the OU's base risk score (the higher of that and its groups' score). **Found by** says whether a group, an OU or both found it (with the OU), and **Created in AD** when the account was created; **Found by:**, **New in AD** (in the last 30 days, or the days you choose) and **Not seen in the last run** filter the list and the export. If you hold `ManageDiscoveredAccounts`, **Accept**/**Dismiss** buttons (each after a confirmation) let you move a candidate into real Blueprint tracking or resolve it as a false positive. An account that's already been accepted can't be dismissed; the page says so. A candidate that may already be onboarded links to that account. **Show dismissed accounts** lists the dismissed ones instead, with **Restore** to bring one back. **Account Class**, **Owner** and **Matched by** (set up on **Admin > Account Classification**) show whether the account is a person's Primary account, a Secondary or Admin account, a Service account (used by a process, not a person), or Unknown; whose it is; and which rule (or the default, or a manual setting) decided it, with how the owner was found. **Class:** filters by class, and the export uses the same filter. With `ManageDiscoveredAccounts`, **Classify** on a row sets the class and/or the owner (the owner's sAMAccountName) by hand; that stays through later discovery runs until you **Clear Override**, and is recorded in the Audit Log.
- **Risk Exception SoD** (requires `ViewRiskExceptionSodReport`) — see "Reviewing past cases" below.
- **Safes Flagged for Deletion** — safes whose name matches the *safe decommission pattern* (Global Application Configuration), with their application and how many of their accounts aren't deleted yet. A safe's count opens Accounts Flagged for Deletion for that safe only (**Show all Safes** removes it). Ignored safes aren't listed. BlueTrack only reports these: delete or move them in CyberArk, and the report updates after the next data load.
- **Accounts Flagged for Deletion** — accounts in those safes, or whose own name matches the *account decommission pattern*, with a **Search:** box, sorting and pages. Accounts still active are marked **Not deleted yet**; **Also in** names any other safe holding an account with the same username and address, which usually means it has moved there. Tick *Only accounts not yet deleted* to hide the rest.
- **KPI Summary** — the progress ratios, starting from everything discovered (All Accounts vs. Everything Discovered, then In Scope vs. All Accounts, Onboarded vs. In Scope, Managed vs. Onboarded, Compliant vs. Managed; everything discovered is every tracked account plus the AD-discovered and DNA accounts not tracked yet) as counts and percentages, with when the counts were read. **What the counts mean** defines each one: In Scope is every account except those with status Risk Accepted / Excluded or Archived; Archived accounts (set by an archive Progress Rule or by hand, with no Risk Exception) are also counted on their own, and that count opens the list of them; Onboarded and Managed are In Scope accounts at stage 3 or later and stage 4 or later; Compliant is the final stage with status Complete. Each count opens the Accounts list showing those accounts; the list holds only accounts with progress tracking, so an In Scope or All Accounts count can be higher than the list. The same four ratios, plus a summary pie chart, also appear on the Dashboard's Key Progress Indicators card.
- **Trends** — how accounts have moved over time, in four charts: **Accounts by stage** (stacked bars), **% complete** (a line, using the KPI Summary's rule: accounts at the final stage with status Complete, out of the accounts in scope) and **Accounts by risk level** (stacked bars, with a *Not set* series for accounts without a risk level). Filters: **From:** and **To:** (the last 90 days by default; a From after To is refused, and the charts keep the last valid range), **By:** **Day** or **Week** (a week shows the last snapshot taken in that week, not a sum), **Application:** and **Safe:** (an account's current safe and that safe's application). Each chart has a **Show data table** button with the numbers behind it. The export has one row per day or week, with every chart's columns. The data comes from the nightly snapshot, so there is one point per night; an empty chart means no snapshot has been taken in that range yet. The fourth, **Progress against target dates**, is for sponsors: **Planned** (accounts in scope whose target remediation date had come by then), **Completed** (accounts compliant that day) and **Overdue** (past their target date and not compliant). It uses each account's target date as it is today, so a target date changed since then counts as it is now.
- **Safe Access** — each Safe with accounts and its last check against the Safe access policies (Admin > Safe Access Policies): the policy that applied, **Passed** or **Failed** (or **No policy**), **What failed** (a missing or forbidden member, a group without the role or without people in it) and how many of its accounts have had their compliance reviewed. Failing Safes come first; tick *Only failing Safes* to hide the rest (an export then holds only those). With the `ReviewAccountCompliance` permission (Admin and Approver), **Review accounts** marks every account of the Safe not reviewed yet as reviewed.

## Profile & Preferences

**Where**: open the menu with your name at the right of the top nav and choose **Profile & Preferences** (`/profile`).

Shows your display name, mapped role(s), and full permission list. Click **Reload My Rights** to re-check your rights immediately, without waiting for anything to expire — useful right after you know you've been added to a new group. The page says "Rights reloaded." and where your groups came from: read from Active Directory just now (Windows sign-in, when your administrator has set up AD), or from your sign-in, in which case a group change needs you to sign out and back in (of Windows, or of BlueTrack with a single sign-on provider). Also where you pick a display theme (Light, Dark, or High Visibility) and **Rows per page in lists:** for every paged list. If the server doesn't keep a preference, the page says so: it may revert when you sign in again.

**Language** lists the languages BlueTrack has; for now that's English only. Until you pick one, BlueTrack uses your browser's language if it has it, otherwise English. **Use browser default** (the first choice) removes your saved language and goes back to that. Your choice is saved for you, like the theme, so it follows you to other computers.

**Numbers and dates.** Counts, percentages, risk scores and dates on the pages (for example `1,234` or `1.234`, `10/21/2026` or `21.10.2026`) use your browser's language format, unless you pick a language on this page that differs from your browser's. Times are shown in your own time zone. Notification emails and the data feed and pull summaries use the installation's format (Global Application Configuration, **Number and date format**); audit details and CSV/Excel exports keep a fixed format.

## Targets and Access Groups

**Where**: **Targets** and **Access Groups** in the top nav (`/targets`, `/access-groups`) — promoted out of the Admin hub to their own top-level entries, gated by `ManageTargets`/`ManageAccessGroups` respectively.

These two pages manage the Risk Scoring inventory behind every account's computed risk score (see `Design_Risk-Scoring.md` for the full model). Both follow the same shape:

### Targets

A **Target** is any final destination an account's access leads to — a server, database, application, or other endpoint. The list shows Name, Type, Application, Risk Score (always analyst-set, 0-1000, regardless of how the row was created), **Domain** (typed on the target's page, or else read from its FQDN identifier, everything after the first dot, marked *(FQDN)*), **Tags**, **Accounts** (how many accounts are on the target, from their address, the Account → Target Map or a feed; the number opens them on the Accounts list), and every recognized identifier (e.g. `ADGuid=...`, `FQDN=...`) — a Target can carry several. **Search** finds targets whose name or any identifier (hostname, FQDN, IP address, ...) contains what you type, once you pause typing; Select all then selects those. Filter by Type or Application; click a column header to sort (shift-click to add a secondary key). Click a Target's name to edit it, including adding/removing identifier rows; **+ New Target** opens the same form blank.

**Tags.** Targets and access groups can carry tags, such as *DC*, *ESX* or *Prod*, to group them your own way. On a target's or an access group's page, type a tag under **Tags:** and press **Add** or Enter (commas separate several; tags already used anywhere are suggested), and remove one with its **×**. Both lists show a **Tags** column and have a **Tag:** filter. Tags are shared between targets and access groups, ignore case, and don't change any risk score.

**A target's accounts.** A target's page lists its first 50 accounts under **Accounts** (with their address, Safe, stage and status, each opening the account), and **Show all on Accounts** opens the Accounts list showing only that target's accounts ("Showing the accounts on target ..."; **Show every target** removes it). A primary target's accounts include those of the targets linked to it. Deleted accounts aren't counted or listed unless you show them on the Accounts list. Accounts that reach a target only through an access group aren't listed here.

**Linked targets.** A target can be *linked* to another target, its primary (made by **Link** on Target Match Review, below). Anything that reaches a linked target counts as its primary, once, at the primary's risk score. Linked targets are hidden from the list, its counts and Select all; set the **Linked targets:** filter to **Show** to see them, each marked **Linked** (the mark opens its primary). A linked target's own page shows its primary under **Linked Target**, and a primary's page lists its **Linked Targets**. **Unlink** (on either page, after a confirmation) makes the target count at its own risk score again; BlueTrack won't link it again automatically. You can also link two targets yourself: on a target's page, **Link to another target**, search for the primary, choose it and click **Link** (after a confirmation). A target that is linked already, or that has targets linked to it, can't be linked; unlink first. A pair you unlinked can be linked again this way.

Below the table, **Link a Single Account to a Target** creates a direct account-to-target link without going through a group: in **Account Name:** type part of the user name, account name or address, in **Target:** part of the target name or an identifier, choose each from its list, and click **Link**.

**Select targets for bulk actions** adds checkboxes and the selection bar (as on Account Progress): **Bulk edit…** sets Type, Application, Risk Score, Description or Domain (blank: read it from the FQDN) on every selected Target, or adds or removes tags (**Add tags**, **Remove tags**, separated by commas) (tick *Change* for each field to set), and **Delete…** deletes them after you give a reason, recorded in the Audit Log. A Target still used by an access group or account is skipped, not deleted.

**Export CSV** and **Export Excel** above the table download every target the filters match, in the list's sort, in the **Target Inventory** import's columns (one column per identifier type, holding the target's first value of that type), then columns only for reading: the domain shown, Application, Linked to, Accounts, All identifiers and Modified. Change the file and import it back on **Bulk Actions** to update the same targets; the import ignores the reading-only columns.

**Bulk Actions** (its own page, reached via the button above the table) offers two CSV imports: **Target Inventory** and the **Account → Target Map**. Each accepts a file upload and reports success/errors per row rather than failing the whole batch on one bad row; an import that fails as a whole says why. A Target Inventory row that matches an existing Target takes the row's **Risk Score** (accounts that reach the Target are then recalculated), **name**, **type** and, when the row has one, **description** (a blank description leaves the Target's), and adds any identifiers it doesn't have yet; its discovery source stays as it is. The file can also have a **Domain** column (a blank one keeps the Target's domain) and a **Tags** column (tags separated by commas, such as `DC, Prod`; they are added to the Target's tags, never removed). A row with a domain or tag that the Target page wouldn't accept is reported and skipped. A row sent to Target Match Review doesn't get them: set them on the Target afterwards. When an inventory import queues weak matches, the result links to **Target Match Review**. When the import has active Import Mapping Profiles, a **Mapping profile** list appears next to the file picker: leave it at **None** for a file in the template's format, or choose the profile that matches the file.

**Targets from AD discovery.** When a discovery OU on **Admin > Data Sources** is set to find computers, each nightly run makes a Target for every enabled computer under it (Discovery Source *AD discovery*; Server or Desktop by its operating system; the OU's base risk score), or adds the computer's AD GUID, SID, DNS name and host name to the Target it already has. It never changes an existing Target's name, risk score or description, and a computer that is gone from AD leaves its Target in place; delete it yourself if it is no longer wanted.

### Access Groups

An **Access Group** is a privileged-access group in the *managed environment* (e.g. an AD "Server Admins" group) — not this app's own CyberArk Safe-permission groups, and not its own login/role mapping (`Design_Risk-Scoring.md` is explicit about keeping these three concepts separate). The list shows Name, Identifier, Scope (Domain/Local — a Local group also shows which Target it was found on), SOR Type, Base Risk Score (analyst-set) and Computed Risk Score (derived from Base plus every reachable Target, marked "(stale)" if it needs recalculating), SOR Address, and Discovery Source. Filter by Scope or SOR Type; sort the same way as Targets. Click a group's name to edit it; **+ New Access Group** for a blank form. Groups found by **AD discovery** (a discovery OU on **Admin > Data Sources** set to find groups) have the Discovery Source *AD discovery*; a group whose OU no longer finds it shows **(not found in AD since** *date***)**, and its edit page says which OU found it. Such a group is kept, with its links, until you delete it. On a Local group, **Found On Target:** is a search: type at least 2 characters of a target's name or identifier and choose it (leave it empty for none).

Below the form, a group's page lists its **Targets**, its **Tracked accounts** (with each one's Safe) and the **Discovered AD accounts** AD discovery found in it (one that was onboarded links to its account): the first 200 of each, with the total.

**Select access groups for bulk actions** works the same way: **Bulk edit…** adds or removes tags, or sets Scope, Base Risk Score or Description, and **Delete…** needs a reason. Switching a group to Local scope needs the target it was found on, so groups without one are skipped (set it on the group's own page).

**Export CSV** and **Export Excel** download every access group the filters match, in the **Access Group Inventory** import's columns, then columns only for reading (computed risk score, found on target, source of record, discovery source, modified); a changed file imports back onto the same groups.

**Bulk Actions** here covers three CSV imports: the group inventory itself, which Targets each group reaches, and which Accounts belong to each group. The group inventory can have a **Tags** column (tags separated by commas), added to each group's tags. Each offers a **Mapping profile** choice when the import has active profiles, as on Targets.

An Access Group is unique by name, identifier and the Target it was found on, so a local group such as `BUILTIN\Administrators` (the same SID on every server) can be added once per server; adding an exact duplicate shows a message saying it already exists.

The nightly load also creates a Target for every CyberArk account address that no Target has yet: type *Other*, risk score 0 and source *CyberArk ETL*, waiting for an analyst to set a real score. Each account is linked directly to the Targets matching its address (shown as source *AddressDerived*), so once a Target has a real score, the accounts on it pick up that risk; these links follow address changes and deletions on their own.

Deleting either a Target or an Access Group still referenced by a mapping fails with an explanation rather than silently breaking the mapping — every Delete asks for confirmation first, showing the row's key identifying details. If a list can't be loaded, it shows the error and no rows rather than the previous ones.

## Admin Hub

**Where**: **Admin** in the top nav (`/admin`) — a single hub page with a sidebar listing only the sections you hold permission for, in five groups:
- **Access and identity**: Identity Providers, Group → Role Mapping, Roles & Permissions, Credentials & LDAP, API Keys.
- **Data**: Data Sources, Application ↔ Safe Mapping, Platform Mapping, Target Match Review, Import Mapping Profiles, Account Classification, Field Metadata Management.
- **Rules and scoring**: Progress Rules, Blueprint Stages, Safe Access Policies, Risk Score (bands, default scores, the algorithm, every item's base score, DNA findings).
- **Integrations**: Secrets Store Configuration, Notifications, SIEM Forwarding, Power BI.
- **System**: Global Application Configuration, Audit Log Viewer, Deployment.

A group with none of your sections isn't shown. **Admin** appears in the top nav only if you hold at least one section.

### Identity Providers

Manages how people sign in. The list shows Type, Display Name, Enabled, and Order; **+ New Provider** opens a blank form; click a provider's **Display Name** to edit it. Provider Type is WindowsIntegrated, OIDC, SAML, or DevFakeAuth. OIDC gets structured fields (Authority, Client ID, Callback Path, Groups Claim Type); SAML gets its own set (SP/IdP Entity IDs, SSO/SLO destinations, certificate thumbprints — these refer to certificates already installed in the Windows Certificate Store, not a file you upload). A write-only Secret field shows `(already set — leave blank to keep)` once one exists; the stored value is never shown back to you. **Enabling/disabling OIDC or changing its Authority/Client ID/secret needs an app restart to take effect** (the edit page says so) — SAML settings are read fresh on every request, no restart needed. Deleting the only enabled provider, or the one that is the default sign-in method, says so in the confirmation. Setting up a real external IdP (Okta, Entra ID, Ping, Authentik) also requires giving that IdP BlueTrack's own redirect URI/ACS URL/metadata endpoint — see `Claude_Docs/Design_Admin-Deployment-Management.md` for the exact values and how they map onto each vendor's own terminology, not repeated here.

**Sign-in** (below the list) sets the **Default sign-in method**: one of the provider types, or **None (the sign-in page lists the methods)**. A disabled type is marked *(disabled)*. Click **Save**; it applies the next time someone signs in. With a default, people without a session go straight to it (Windows signs in silently; OIDC and SAML go to the identity provider). The section also lists each method's direct address (`/login/windows`, `/login/oidc`, `/login/saml`), which always uses its own method: use it as an identity provider's launch URL or a link you hand out. See "Signing in" above for what users see.

### Group → Role Mapping

Maps a group from a sign-in provider to one of this app's own roles. The list shows Provider, Group, and Role, with Delete per row. A Windows group shows its name (`DOMAIN\Group`) with the stored SID beneath, or the SID with "(name could not be resolved)" if the group was deleted or its domain can't be reached.

**+ Add Mapping** opens a form: pick the **Provider**, then the group and the **Role**, and click **Add**.
- **Windows**: enter the group name (e.g. `BUILTIN\Administrators` or `DOMAIN\GroupName`); it's resolved to its SID when saved.
- **OIDC or SAML**: enter the group name exactly as the identity provider sends it (up to 300 characters). It's matched against the groups claim set on that provider's Identity Providers page, and isn't checked against the identity provider when saved.
- Adding a mapping that already exists shows a message.

The **Lookup / Test Tool** section lets you check a group name and see what it currently grants, without saving anything. Pick the **Provider** (shown when there's more than one), type a **Group name** and click **Resolve**. A Windows group shows the resolved account and its SID; an OIDC or SAML group shows the group claim value. Both show the current role(s) and permission(s).

#### Generating a `db_backupstatus_reader` Grant Script

The Deployment page's SQL Server backup-status check needs a SQL Server account to be a member of a `db_backupstatus_reader` role in `msdb` before it can report anything — a permission this application can never grant itself (see `Admin_OperationsGuide.md` for why). Once you've resolved a Windows group in the Lookup / Test Tool above, a **Generate db_backupstatus_reader Script** button appears below the result.

**Steps**: resolve the target group (above), click **Generate db_backupstatus_reader Script**, and your browser downloads a `.sql` file already targeted at that group. Send it to whoever administers the SQL Server instance — **this application never runs the script itself**; it must be run manually via `sqlcmd` against `msdb`. See `Admin_OperationsGuide.md` for the exact command.

### Roles & Permissions

Manages this app's own roles and which permissions each one bundles. The list shows Role, Description, Notification Email, and a comma-joined list of that role's permissions; Delete is blocked (with an explanation) if the role is still mapped to a group. **+ New Role** opens a blank form, and clicking a role's name opens it for editing: Role Name, Description, Notification Email, and a checklist of every permission in the (fixed, not editable here) permission catalog, each with its own description.

### Application ↔ Safe Mapping

Two sections on one page; the intro lists the four ways an account gets an application (per safe here, a CSV with Bulk Actions, one account on its page, or many with Bulk Edit). **Applications**: Code/Name/Owner and **In use** (how many safes, accounts, targets and exceptions use it); click an application's **Name** to edit it, and **+ New Application** opens a blank form (Code, Name, Description, Owner Name/Email, Technical Contact Name/Email, Notes). The **Owner Email** gets a daily email of the application's Risk Exceptions that are overdue for review when the OverdueRiskExceptions notification is on (Admin > Notifications); leave it blank to leave the owner out. **Delete** (after a confirmation) works only for an application nothing uses; otherwise move or remove what uses it first. **Safes**: each Safe gets a per-row dropdown assigning it to an Application — changing the dropdown saves immediately and says so, there's no separate Save button for this section. **Find a Safe:** searches by name, and **Only Safes with no application** shows the ones still to assign. Both tables show a page at a time, with their own **« Prev** / **Next »**, at your page size: **Rows per page:** under either table (25, 50, 100 or 250) is saved for you and shared with the other paged lists.

**Export CSV** and **Export Excel** above the Applications table download every application in the **Applications** import's columns, then how many Safes, accounts, targets and risk exceptions use each (only for reading); a changed file imports back on **Bulk Actions**.

**Bulk Actions** (next to **+ New Application**) opens a page with three CSV imports. Each has a **Download template** link, a file picker, **Check file** (a preview that reports what would happen and the row errors, changing nothing) and an **Import** button, and reports per-row errors without failing the rest.
- **Applications**: one row per application, matched by ApplicationCode. A new code creates the application; an existing code updates it, and a blank cell leaves that field as it is. A name already used by another application is a row error. The result counts created, updated and unchanged rows.
- **Account → Application Assignments**: one row per account: UserName and Address (both required, matched ignoring case), Application (its code or name; it must already exist) and an optional Source (PrivilegeCloud, SelfHosted or a source system name) for the same username and address in more than one source. Every matching account gets the application as its own, replacing any it had; accounts not in the file are left alone. The result counts accounts assigned, changed and unchanged. A row for an account that has no progress record yet is an error. An administrator can also have a data feed (Admin > Data Sources, import "Account → application assignments") run it on a schedule.
- **Safe → Application Assignments**: one row per safe: SafeName, Application (its code or name; it must already exist) and an optional Source (PrivilegeCloud or SelfHosted). Without a Source, every safe with that name is assigned. An existing assignment is replaced; safes not in the file are left alone. Every change is recorded in the Audit Log, as on the page.

### Secrets Store Configuration

Exactly one backend is active at a time — this is the vault backend used to resolve privileged-account secrets (distinct from the plain named-credential store on the Credentials & LDAP page). The table lists every backend (`WindowsDpapi`, `CyberArkCP`, `CyberArkCCP`, `CyberArkConjur`, `AzureKeyVault`, `AwsSecretsManager`) with backend-specific structured settings fields (e.g. CyberArk CP just needs an App ID; Azure Key Vault needs a Vault URI and an Auth Method, with Tenant ID/Client ID appearing only when that method is Service Principal). A write-only Credential field per row works the same "already set, leave blank to keep" way as everywhere else. Each row's action button reads **Save** if that backend is already active, or **Make Active** to switch to it, after a confirmation (lookups fail until another backend is made active if the new one isn't set up or can't be reached).

**Test Connection**: pick a Safe/Folder/Object and click **Test** — attempts a real retrieval against the currently active backend and reports success (with non-secret metadata: username/address) or failure, but **never shows the retrieved secret itself**. If `WindowsDpapi` is active, a hint reminds you to enter a Credentials page credential's *name* as Object (Safe/Folder are ignored for that backend).

### Field Metadata Management

The governed list of fields the Account Progress edit form actually renders. List columns: Field Name, Display Label, Type, Required, Order. **+ New Field** opens a blank form, and clicking a field's **Field Name** opens it for editing: Field Name, Display Label, Field Type (Text, Date, Dropdown or TextArea), Reference Table (a list to choose from, shown for a Dropdown field), Required, Required Permission (the permission someone also needs to change the field by hand; Source of Record, Actual Completion Date and Risk Level have one on a new install), Display Order.

### Audit Log Viewer

**Seals.** At the top, the page says how many audit events are sealed, when the last one was, and the result of the last check. BlueTrack seals each event within seconds of writing it, linked to the one before, so a change made outside BlueTrack can be found. **Verify** checks every seal now (on a large log this takes a while) and says **Intact**, or **Broken** with a table of each problem: the seal number, the audit event and what happened (the event or its seal was changed, the event was deleted, a seal was deleted). A broken result means someone changed the database directly: compare with your SIEM's copy and the Windows Security log, which record who.

The list is read-only — no add/edit/delete. Filter by **Event Type** (chosen from a list), **Entity**, **By** (type part of a person's name and choose them) and a From/To date range, submitted with the **Filter** button, not automatically as you type; **Clear filters** removes them. The filters, sort and page are kept in the page address. Columns: Occurred At, Event Type, By, Entity, and Detail. **Occurred At** shows your local time; point at it for the stored UTC time. Click the **Occurred At** value on any row to expand an inline panel showing the Reason (if one was recorded) and a Field / Old Value / New Value table for that specific change.

**Exporting.** **Export CSV** and **Export Excel** download every event that matches the filters you last applied with **Filter** (not what you've typed since), in the list's current sort, with the list's five columns. In the file, **Occurred At** is in UTC, to the second, so the column is headed **Occurred At (UTC)**; report exports show dates only. The Reason and field changes aren't in the file. More events than the **Export Max Rows** limit are refused with the count, so narrow the dates or event type first. Each export is itself recorded in the Audit Log as a `ReportExport` event.

### Global Application Configuration

Every admin-wide setting on one form, saved together with a single **Save** button:
- Idle Timeout (minutes), Breadcrumb Position (Top Left/Top Right) and Exception ID Pattern.
- **Number and date format**: the culture (such as `en-US`, `en-GB`, `de-DE`) used for numbers and dates in notification emails and in the data feed and pull summaries; an example shows as you type. The pages always use your own browser's or chosen language's format.
- **Account Progress Lock Timeout (minutes)**: 1 to 720 (12 hours); 30 on a new install. An edit lock with no activity for this long is treated as abandoned (see Account Progress, "Editing an account").
- Audit Retention in days (blank = keep forever) and a "Log read/view events" checkbox.
- **Backup Folder**: where the Deployment page's **Backup App** button and scheduled backups write the database backup file.
- **Scheduled backup time**: a daily backup of the BlueTrack database into the Backup Folder, at this server-local time. Leave blank for none (the default).
- **Keep scheduled backups (days)**: 1 to 3650. After each scheduled backup, older scheduled backup files are deleted; backups made with **Backup App** are never deleted.
- The segregation-of-duties checkbox (below). The Risk Score Algorithm is now on **Admin > Risk Score > Algorithm**; the page links there.
- **Bulk edit limit (accounts)**: 1 to 10000; the most accounts one Account Progress bulk action may change.
- **Export Max Rows**: 1 to 1,000,000 (100,000 on a new install); the most rows one report or Audit Log export (**Export CSV** / **Export Excel**) may hold. When more rows match, the export is refused with the count rather than cut short.
- **API key default lifetime (days)**: 1 to 365 (90 on a new install); how long a new API key lasts. See **Admin > API Keys**.
- **Site URL**: the address people open BlueTrack at (for example `https://bluetrack.company.com`; `https://` only, or `http://` for localhost). The notification emails link to pages under it; leave it blank and they name the pages instead. The installer fills it in when it's blank.

#### Data feeds

Settings for the scheduled feeds on **Admin > Data Sources** (see `Admin_Configuration.md`, "Data Sources"):
- **Nightly run time**: server local time; default 04:00, after the 02:00 Import and Load job.
- **Keep run history (days)**: 1 to 365.
- **Business hours start**, **Business hours end** and **Business days**: **Run now** asks for confirmation inside these hours, since an import changes data people are working with.

#### Decommissioned and ignored safes

Three name patterns, each with a type (**Off**, **Prefix**, **Suffix** or **Regex**) and a value; all ignore case:
- **Safe decommission pattern** — safes being retired, e.g. a `DEL_` prefix or `_DECOM` suffix. Shown on *Safes Flagged for Deletion*; their accounts are marked and listed on *Accounts Flagged for Deletion*.
- **Account decommission pattern** — accounts whose own name marks them for deletion.
- **Ignored safe pattern** — safes left out of the nightly import, e.g. a `ZZ_` prefix. Accounts already imported from such a safe are flagged deleted, labelled **Not imported (ignored safe)** (their history stays).

Use **Test patterns** at the top of the section to see which sample names (one per line) each pattern matches before you save; it uses exactly the same matching as the reports and the import. **Regex** works only when BlueTrack's database is on SQL Server 2025; on earlier versions the option is disabled. Example: `^(DEL|ZZ)_|_DECOM$` matches `DEL_Finance`, `zz_Archive` and `Finance_Decom`.

#### Risk Exception approvals

- **Approvals required for a Risk Exception** (0 to 3, default 1): how many approvals a new exception needs before it is Active. Each comes from a different person with `ApproveExceptions` who didn't request it. At 0 an exception is Active the moment it is created, and only approvers can create one. A change applies to exceptions requested after it; ones already waiting keep the number they were requested with.
- **A rejected Risk Exception can be edited and sent back for approval** (off by default): when off, a rejection is final and the requester asks for a new exception.
- **Remind before a Risk Exception's review date (days)** (30, 7, 1 by default): the requester and approvers are emailed on those days before the review date, at the daily digest time, once the RiskExceptionReminders notification is on. Blank sends none.
- **When a Risk Exception is past its review date**: *Notify only* (the default) keeps it Active and lists it in the Overdue Reviews email. *Reject it after a grace period* rejects it (reason: Expiration) once it has been past its review date for longer than the **Grace period** (7 days by default, 0 to 90). Each account set to Risk Accepted / Excluded with it gets the **Status for its linked accounts** (In Progress by default), and the link is removed. The change is made by 'BlueTrack Risk Exceptions (system)', and it shows in the Audit Log.

#### Enforcing Segregation of Duties on Risk Exception Approval

A checkbox, **"Enforce segregation of duties on Risk Exception approval"**, controls whether the same person who approved a Risk Exception can also be the one who links that exception to an account.

- **Off by default.** Some organizations don't have separate staff available to both approve an exception and later link it to an account — leaving this off (the default) never blocks anyone from doing both.
- **When turned on**: if you approved a given Risk Exception, you personally can no longer be the one who sets an account's status to "Risk Accepted / Excluded" using that exception on the Account Progress edit screen. Attempting to do so shows a validation error explaining why, and nothing is saved — pick a different exception, or have a different person link it.
- With approvals required, *any* of an exception's approvers counts as its approver here. An exception requested from an account's page is linked as its requester, who can't be one of its approvers.
- This only checks the *specific pairing* of approver and linker for one exception — it does not restrict who can approve exceptions or who can edit Account Progress records in general.

**Reviewing past cases (regardless of whether enforcement is on)**: Reports > Risk Exception SoD (requires `ViewRiskExceptionSodReport`) lists every historical case where the same person both approved a Risk Exception and later linked it to an account — whether or not the checkbox above was on at the time. Each row shows the Exception ID, the account, the person, and when the link happened.

### Deployment

Read-only environment/version info, health checks, and SQL Server backup status.
- **Environment**: Environment name, Version, and build timestamp (UTC).
- **Health Checks**: a table of Component / Status / Description — checks SQL Server connectivity, the active Secrets Store backend, and configured identity providers. The **SQL Server** row also gives the database size: the total, the data file and how much of it is used, and the log file and what percentage of it is used (a log that stays nearly full and keeps growing usually means log backups aren't running).
- **SQL Server Backup Status**: a table of Backup Type / Last Backup Finish Date, read from SQL Server's own native backup history — or an alert explaining why it's unavailable (typically a missing `db_backupstatus_reader` grant; see `Admin_OperationsGuide.md`). A **Backup App** button (gated separately by `TriggerBackup`, distinct from just viewing this page) asks you to confirm, then triggers a real on-demand database backup and downloads a zip of the app's own config files; the page names the file it downloaded. **Recent backups** lists recent backups, scheduled or manual: Started (UTC), Type, Outcome, File, Old files deleted, and Note.

### Notifications

SMTP configuration, notification-type role targeting, and recipients, all on one page.
- **SMTP Configuration**: Host, Port, "Enable STARTTLS," Auth Method (None (open relay), Basic (username/password), Microsoft 365 (OAuth2), Google Workspace (OAuth2) or Generic OAuth2 (client credentials); each shows only the fields it needs, and the password, client secret, certificate or key file is a credential chosen from the Credentials & LDAP page — setup per provider in `Admin_SettingsReference_Notifications.md`), From Address/Display Name, and two TLS-relaxation checkboxes ("Ignore CRL issues," "Ignore all SSL errors — use with caution").
- **Notification Types**: a table where each notification type has an **Enabled** checkbox (the newer types, such as NightlyImportFailed, OverdueRiskExceptions, RiskExceptionReminders, WeeklySummary, the API key expiry types and SelfHostedPullFailed, start turned off; RiskExceptionReminders goes to each exception's requester and approvers, not to the recipient list) and an optional Target Role via a per-row dropdown; both save immediately — that role's recipients are resolved from the role's own email plus (if LDAP is configured) every member of its mapped AD groups, *additive* to the flat recipient list below.
- **Schedule**: **Daily digest time:** (the OverdueRiskExceptions digest and the RiskExceptionReminders emails), **Weekly summary day:** and **Weekly summary time:** (the WeeklySummary), in the server's local time; **Save Schedule** saves them.
- **Test Connection**: a **Send Test Email** button sends a real email, using the saved SMTP config, to every active recipient; it is recorded in the Audit Log as a `ConnectionTest` event. It's off while the SMTP form has unsaved changes: save first.
- **Recipients**: Email / Display Name / Active, with Deactivate-or-Activate and Delete per row; **+ Add Recipient** opens its own small form (Email, Display Name).

### Credentials & LDAP

Two independent sections. **Credentials** is a generic named-credential store (distinct from the single active Secrets Store backend above) — list shows Name/Backend/Username/Scope and **Used by** (what uses each credential: SMTP, an LDAP domain, Self-Hosted Direct); **+ New Credential** opens an inline form whose fields depend on the chosen Backend (Windows DPAPI takes Username/Password plus a Machine-vs-User DPAPI Scope choice — a new "User" scope credential starts as Machine scope and upgrades automatically the first time the app itself decrypts it; every other backend takes Safe/Folder/Object, and for CyberArk CP and CCP a blank Folder means Root). Each row has Edit, Delete (off while something uses the credential), **Test** (confirms the credential resolves, inline) and, with `ManageDataSources`, **Use for Self-Hosted Direct** (opens Edit CyberArk sources with it chosen). Opened from **Create a credential** on Edit CyberArk sources, the form offers **Cancel and return to CyberArk sources**, and saving returns there with the new credential chosen.

**LDAP Configuration**: one row per AD domain/forest this app needs to query (recipient resolution, AD Account Discovery) — each independently enabled and bound with its own credential. **+ New Domain** opens a form: Domain Name, Enabled, Domain Controller (blank = default), Search Base, Use SSL, and either "Use trusted connection" (the app pool/local computer account) or a Bind Account Credential picked from the Credentials list above. **Test** binds with the values in the form, saved or not, and shows the name it bound as and the domain controller, or the directory's error; each test is recorded in the Audit Log as a `ConnectionTest` event. A bind account binds as `user@domain` where BlueTrack can build one (see the Settings Reference, "LDAP Configuration").

### Target Match Review

Requires `ManageTargets`. A queue of weak import matches (e.g. an identifier that's only an IP address, which can be reassigned by DHCP/NAT) that weren't merged automatically and need a human decision. Each row shows the **Identifier**, the **Imported Target** (its name and type, Source, Risk Score and any other identifiers from the file), the **Candidate Target** it weakly matched, the **Source File**, and a **Link To** search box. A row queued before the imported details were kept shows *Not stored (queued before this version). Name:* with a box for the new target's name.

Three buttons (none of them changes an existing target's identifiers); only **Ignore** asks for confirmation, since it is remembered. Each says what it did above the list:
- **Link** creates a target from the imported row and links it to the candidate, or to another target you choose in **Link To**: type at least 2 characters of a target's name or of any identifier, then pick from the list (up to 20 matches, each with its type and identifiers). The IP address stays where it is, and the pair counts once, at the risk score of the target it's linked to (see Targets, "Linked targets").
- **New Target** creates a separate target from the imported row, not linked.
- **Ignore** dismisses the row, and later imports skip the same row (same source and name).

Later imports of a row you linked or made a new target from update that target instead of queueing it again; a target you **Unlink** isn't linked again. A match someone else has already resolved is refused with a message.

### Import Mapping Profiles

One named profile per distinct source file shape for the risk-scoring import feeds — not needed at all for this app's own generated CSV templates, only for uploading an existing external export as-is. List shows Feed Type, Name, Active, and a flattened summary of every mapped field. **+ New Profile** opens a blank form, and clicking a profile's **Name** opens it for editing: Feed Type, Profile Name, Active, Description, and a repeatable Fields list (Source Column, Internal Field, Required, Default value, each removable, plus **+ Add Field**).

### Risk Score

The one place for risk settings, in five tabs. **Defaults** sets the starting scores, how much each DNA finding (a hard-coded secret, a privileged one, Pass-the-Hash, non-compliant) adds, and how much each authentication method lowers a CyberArk Application's score. **Algorithm** chooses how an account's score is combined from what it can reach (Dominant Plus Tail or Combined Exposure); a change marks every score to recalculate. **Scores** lists every item that sets a base score, highest first: targets, access groups and the discovery OUs that search, with **Kind:** and **Name:** filters; each name opens the page where it's changed, if you may change it (scores are still changed on those pages). **Findings** lists the findings now, on their target or account. Below the tabs, **Also about risk:** links Reports > Risk Score, Data Sources (the OUs' base scores), Target Match Review and Import Mapping Profiles, as your permissions allow. **Bands** are named ranges over the computed risk score (e.g. Low/Medium/High/Critical) — the resulting band name is what shows up on the Account Progress list and the Risk Score report. List shows Name/Min Score/Max Score/Order. **+ New Band** opens a blank form, and clicking a band's **Name** opens it for editing (Name, Min Score, Max Score, Risk Order); **a new or edited range can't overlap any other existing band** — saving an overlapping range shows a message saying why rather than a generic failure.

### Account Classification

Requires `ManageDiscoveredAccounts`. The settings and rules (AD attribute, name prefix/suffix/pattern, OU, shared employee ID) behind the Account Class and Owner columns on Reports > Discovered Accounts. Off, with no rules, until set up; every change reclassifies all discovered accounts at once and is recorded in the Audit Log. Each setting and rule type is described in the Settings Reference ("Account Classification").

### SIEM Forwarding

Requires `ManageApplicationConfiguration`. Sends every new audit log event to your SIEM's syslog collector as CEF, over TLS or TCP: the collector, how its TLS certificate is trusted, the message settings, which event types are sent and at what severity, the forwarding status, and **Send Test Event**. Details: `Admin_SettingsReference_Notifications.md`, "SIEM Forwarding".

## See also

- `README.md` (this folder) — the index of short, linear, role-based walkthroughs (Admin_Installation/Configuration/DataManagement, User_Viewer/Analyst/Approver/Auditor) that supplement this page's field-by-field reference rather than duplicate it.
- `Admin_OperationsGuide.md` — the DBA/operator-facing side of everything with no UI of its own (rollback backup/restore scripts) or that a DBA has to act on once this app hands it over (the generated `db_backupstatus_reader` script).
- `Claude_Docs/Design_Application-Structure.md` — the authoritative full page inventory and navigation conventions this guide is organized around.
- `Claude_Docs/Design_Risk-Exception-Tracking.md` — the full Risk Exception approval workflow, including the segregation-of-duties check.
- `Claude_Docs/Design_Risk-Scoring.md` / `Design_Risk-Scoring-Import.md` — the data model and algorithm behind Targets, Access Groups, the Risk Score tab/report, and Risk Bands.
- `Claude_Docs/Design_Interface-Extensibility.md` — the field-metadata system behind the Account Progress edit form and Field Metadata Management.
- `Claude_Docs/Design_Credentials-Management.md` — the Credentials & LDAP page's own design rationale.
- `Claude_Docs/Design_Notifications.md` — the Notifications page's own design rationale.
- `Claude_Docs/Design_Admin-Deployment-Management.md` — the Identity Providers/Secrets Store structured-field UI and the Deployment page, including the backup-status check that `db_backupstatus_reader` exists to support.
