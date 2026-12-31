# Planning: AD discovery by OU, and a Service account class

> **Stage: Archive.** Built in full as D-385 to D-387. Proposed 2026-12-16 from a customer's requests (`Planning_Backlog.md`, "A customer's requests"). **Approved by the user, 2026-12-16** (decisions at the end). **Step 1 built as D-385** (2026-12-16), **step 2 as D-386** and **step 3 as D-387** (2026-12-17); see the decision register for what was built. All three steps are built. The customer's answers (which OUs, which object types, how many objects) set the scopes on the Data Sources page; they don't change the build.

## The problem

AD Account Discovery (`App/Api/AdDiscovery/AdAccountDiscoveryService.cs`) finds only the **user** members of the AD groups inventoried as Access Groups (nested groups followed). The customer has accounts that are in no such group:

- service accounts kept in an OU such as "ServiceAccounts", used by background processes;
- accounts created so a team can type them into an application, with rights granted inside that application, which BlueTrack can't scan.

Some are created without telling the identity team, and the tool that tells them today goes away in a few months. About a third of their service accounts don't start with `svc_`, so a name rule alone can't find them. Separately: Account Classification can assign only Primary, Secondary or Admin, so there is no way to mark an account as a service account; workstation targets exist only for addresses of CyberArk accounts (47 against over 2,000 workstation accounts); and most of their admin groups sit in one OU but must be added as Access Groups one by one.

## What exists to build on

- Per domain (`web.ldap_config`): connection, credential, Search Base, and **Use as data source** (D-324). The discovery run time and run history (`web.ad_discovery_run`, D-317) are on Admin > Data Sources.
- `web.discovered_account`: one row per (domain, sAMAccountName), with DN, SID, display name, enabled, risk score, first and last seen, a possible existing CyberArk account, review status, and the classification columns (D-233). Discovered Accounts (Reports) lists them.
- Account Classification (D-233): rules of type Attribute, Name and **OU** (matches the DN), in order, assigning a class and finding owners.
- Risk score: from the matched Access Groups (`AccessGroupSet` scoring).
- Notifications (D-109): one shared mechanism that the other alerts already use.

## Proposal, in three steps (one PR each)

### Step 1: users found by OU, and the Service class

1. **Discovery scopes.** A new table `web.ad_discovery_scope`, edited per domain on Admin > Data Sources (AD Discovery section):
   - the OU's distinguished name, **Include** or **Exclude**, whole subtree or this OU only, enabled;
   - a **base risk score** (0-1000) for what is found there, e.g. 600 for "ServiceAccounts";
   - optionally a **class to assign** (e.g. Service), applied before the classification rules, so "everything in this OU is a service account" needs no separate rule.
   - The OU is checked when saved (it must exist and be readable with the domain's credential).
2. **The run.** For each enabled domain, after the group members as today, one paged LDAP search per Include scope: `(&(objectCategory=person)(objectClass=user))`, page size 500, reading only the attributes already read (sAMAccountName, DN, SID, displayName, userAccountControl, UPN, employee ID or number, the allow-listed classification attributes) plus `whenCreated`. Accounts under an Exclude scope are dropped. The results are streamed to the database in batches, not held whole, because the customer's server is short of memory.
3. **One row per account.** An account found by OU and by group is one `web.discovered_account` row. New columns: `FoundBy` (Group, OU or Both), `ScopeKey` (the scope that found it), and `WhenCreated`. Its risk score combines the scope's base score with the group score (decision 3, below).
4. **Service class.** `Service` joins Primary, Secondary and Admin as a class a rule (or a scope) can assign (`AccountClasses.RuleClasses` and `CK_account_classification_rule_AccountClass`). A service account gets no owner from a name rule (its name isn't a person's); an owner can still come from the employee ID rule or be set by hand.
5. **Seeing what's new.** Discovered Accounts gets a **Found by** filter, a **Class** filter including Service, and a **New in the last N days** filter (by `WhenCreated`, default 30). An optional notification, **New account found in a discovery OU**, lists the accounts first seen in the last run, to its recipients, so the identity team hears about accounts created without telling them.
6. **Gone accounts.** An account no longer found keeps its row; its Last seen date stops moving. The list's existing Last seen column shows it; a **Not seen in the last run** filter makes it easy to find.

### Step 2: computers by OU become targets

A scope can also read **computer** objects (`(objectCategory=computer)`). Each computer becomes or updates a Target: identifiers ADGuid, ADSid, Hostname (sAMAccountName without `$`) and FQDN (`dNSHostName`); type Server or Workstation from `operatingSystem` (contains "Server" or not); discovery source "AD discovery". Existing targets are matched by the same identifier rules as the target import (strong identifiers merge; a weak match goes to Target Match Review). This is what gives the 2,000 workstations their targets, and lets the address-derived links (D-193) find them. A computer no longer found is left as it is (targets are inventory; an analyst deletes them).

**Built as (D-386):** a scope has **Find users** and **Find computers**. Disabled computers are skipped. Workstations get the type Desktop (the type list has no Workstation). A match never overwrites the Target's name, score or description (discovery runs nightly; an import row still does, D-316/D-322); it adds missing identifiers and retypes an `Other` Target. A Target with a different ADGuid or ADSid isn't matched by hostname. No weak identifier is read, so nothing reaches Target Match Review.

### Step 3: groups by OU become Access Groups

A scope can also read **group** objects. Each group becomes or updates an Access Group (identifier: its DN, the same form discovery reads; scope from `groupType`; base risk score from the scope; discovery source "AD discovery"), so the admin groups in one OU no longer have to be added one by one, and their members are then discovered as today. A group no longer found is flagged, not deleted, because its target and account mappings and discovered accounts point to it.

**Built as (D-387):** the identifier is the group's **SID**, not its DN (SIDs are the form used here, and survive a move or rename); an existing Access Group is matched by SID, DN or name. Scope: every AD group is a Domain-scope Access Group (Local means a server's own group), with SOR type Domain at the domain. Distribution groups are skipped. A match never overwrites name, score or description. Groups are read before members, so a new group's members are found in the same run. The flag is `AdMissingSince`, shown on Access Groups.

## What this costs

- LDAP: one paged search per scope per run, plus the existing batched attribute reads. No per-object calls.
- Database: a few hundred to a few thousand rows per scope; the same upsert as today.
- Permissions: reading users, computers and groups needs only what the domain's credential has today (by default any authenticated domain user can read them).
- Memory: results streamed in batches of 500.

## Decisions (the user, 2026-12-16)

1. **Scope shape:** Include and Exclude OUs per domain, each with a base risk score and an optional class. As proposed.
2. **Service class:** yes, a fourth class, assignable by rules and by scopes.
3. **Risk score:** "A combination of" the scope's base score and the group score. **Built as:** the scope's base score is one more risk value in the account's set, scored by the configured algorithm (`usp_CalculateRiskScoreForAccessGroupSet`; with Dominant plus tail, the highest value counts in full and each next one at 0.4 times the one before), so an account in a scope and in admin groups scores higher than either alone, capped at 1000. An account found only by OU scores its scope's base score. **Changed by D-406 (the user, 2026-12-18: not one more value in the set):** the account scores the **higher** of its Access Groups' score and the scope's base score; being in both never raises it above either.
4. **New-account notification:** yes, in step 1, off until recipients are set.
5. **Order:** step 1, then step 2, then step 3.

## Questions for the customer (already drafted)

Which OUs to include and exclude; whether computers and groups are wanted as well as users; roughly how many objects those OUs hold.
