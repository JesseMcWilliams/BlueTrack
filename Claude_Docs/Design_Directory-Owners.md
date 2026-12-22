# BlueTrack: Owners from the Directory

> **Stage: Design.** How an account's owner and an Application's owner and technical contact are linked to people in the directory (D-436, the feature gaps plan's step 13a), and who is emailed as an owner (D-437, step 13b). Entra ID is not built yet; see "Not built yet" below.

## What the user decided (2026-12-22)

| Question | Answer |
|---|---|
| Which owner fields | The account's Owner, and the Application's Owner and Technical contact. Discovered AD accounts keep their rule-based owner (D-233). |
| Which directories | AD over LDAP now: the domains with **Use for integration** on (Admin > Credentials & LDAP, D-328). Entra ID (Microsoft Graph) is a later step. |
| Matching owner text | Automatic, exact: one person only. Anything else stays text. |
| A person who left | Stays the owner, flagged; gets no owner emails. |
| Owner emails | Configured per notification type; nothing changes on upgrade (D-437, below). |
| Deferred | **My accounts** filter; owner UPN/email columns in exports and imports. |

## Data (script 102)

- `web.directory_person`: one row per directory object, unique on `DirectoryType` (`AD`) + `ExternalId` (the objectSid). It keeps the domain, sAMAccountName, UPN, `mail`, display name, `DirectoryState` (`Active`, `Disabled`, `NotFound`) and `LastReadAt`.
- `fact_account_progress.OwnerPersonKey` and `dim_application.OwnerPersonKey` / `TechnicalPersonKey` point to it. The text columns stay: `OwnerName` (and the Application's names and emails) hold the person's name and email when picked, or what was typed or imported.
- Adding the column to `fact_account_progress` doesn't touch a column `web.SafeScopePolicy` is bound to, so the policy stays (D-429). An account's owner is seen only with its account; Applications aren't scoped.

## The link

| How the owner is set | What happens |
|---|---|
| Picked on the page | `POST /api/directory/people/select` reads the person again from the directory (never trusts the browser) and stores them; the save sends `OwnerPersonKey`, and the text becomes their name (and email, on an Application). |
| Saved with the same text and no key (bulk edit, imports, the exception link, a feed) | The link stays: the UPDATE keeps the key while the trimmed text is unchanged (on an Application, name and email both). |
| New text | The link goes; the owner is **Not linked** until a pass matches it. |

The rule is in the UPDATE itself (`AccountProgressRepository.UpdateAsync`, `ApplicationRepository.UpdateAsync`), so every path that saves an account or Application follows it. The account's audit entry records `OwnerName` and `OwnerPerson` (the UPN) changes.

## Matching and refresh (`App/Api/Owners/`)

- `IPeopleDirectory` / `LdapPeopleDirectory`: the picker's prefix search (display name, sAMAccountName, UPN, `mail`; 20 results) and exact lookups in batches of 50, over System.DirectoryServices like AD discovery (`LdapContextFactory`). A domain that fails is reported, not thrown.
- `OwnerDirectoryService.MatchAsync`: the distinct unlinked texts (an Application contact by its email when it has one), at most 5,000 a pass. A text is linked when exactly one person has it as UPN, `mail`, sAMAccountName, `DOMAIN\sam` (the DNS name or its first label) or display name. If any domain couldn't be read, nothing is linked that pass, since that domain might hold a second match.
- `RefreshAsync`: every linked person is read again by sAMAccountName in their domain and compared by SID. Found: name, UPN and email updated, `Active` or `Disabled`. Missing from a domain that was read: `NotFound`. A domain that couldn't be read leaves its people as they were.
- `OwnerDirectoryBackgroundService` runs these off the request path. `OwnerMatchSignal.RequestMatch()` is raised by an account save with new owner text, an Application save or import, and every data feed run; `RequestRefresh()` by AD Account Discovery's scheduled run when it finishes (refresh, then match). It checks every 30 seconds. A pass that linked someone or found someone gone is audit-logged once (`DirectoryOwnersMatched`, the system user).

## Pages

- `DirectoryOwnerField.vue`: the owner text, a **Find … in the directory** typeahead (`Combobox`), and a line saying where the owner stands (in the directory with their UPN; ⚠ disabled or no longer found; not linked). Typing in the text (or an Application's email) drops the link. A search error is shown, not only announced.
- The account page uses it for the **Owner Name** field; the Application page for Owner and Technical Contact, with their emails.
- Accounts list: **Owner:** under More filters (`ownerState` = `Directory`, `Left`, `NotInDirectory`), and ⚠ after an owner who is disabled or gone.
- `GET /api/directory/people?search=` and `POST .../select` need `EditAccountProgress` or `CurateApplicationMapping`.

## Owner emails (D-437, script 103)

| Setting (Admin > Notifications) | What it does | On upgrade |
|---|---|---|
| **Email account owners**, per type: RemediationOverdue, CpmHealth, OverdueRiskExceptions, RiskExceptionReminders (`dim_notification_type.EmailAccountOwners`) | Each account's owner also gets an email of their own: their overdue accounts; their newly failing accounts; the overdue exceptions scoped to their accounts; the reminders and rejections at expiry of those exceptions. | Off |
| **Email it to:** under Application contacts (`notification_config.ApplicationContactEmails`) | Who OverdueRiskExceptions' Application email (D-334) goes to: the owner, the technical contact, or both. | Owner |

- Only an owner linked to a person who is `Active` and has an email address is emailed (`AccountOwners.PersonJoinSql`); owner text that isn't linked, and people who left, are not. An Application contact linked to a person who isn't `Active` gets no email either; an unlinked contact keeps getting it by its typed email.
- One email per address per day, DedupKey `<base>|accountowner:<hash of the address>`, `Recipients` = the owner, so it is claimed and retried on its own and never posted to webhooks. The type must be on.
- The exception emails cover exceptions scoped to the owner's account, not Application-scoped ones (those go to the Application's contacts). Someone who is both requester and owner gets one reminder, worded for both.

## Not built yet

- **Entra ID** through Microsoft Graph: an app registration and its permissions, checked against Microsoft's documentation when built; a lab tenant is needed to test it.
- **My accounts** and owner columns in exports and imports (deferred by the user, 2026-12-22).
- Not tried against a real domain: the prefix search, `mail`, and the refresh are tested with a fake directory only.
