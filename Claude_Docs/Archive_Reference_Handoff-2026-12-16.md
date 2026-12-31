# BlueTrack: Handoff, 2026-12-16

> **Stage: Reference (point-in-time snapshot).** Written on 2026-12-16 for whoever picks the project up next (a person or another Claude session). Supersedes `Archive_Reference_Handoff-2026-12-09.md`, which, with the earlier `Archive_Reference_Handoff-*.md` files, stays the record of what came before.

## 1. Where things stand

- **Released: v1.5.5** (2026-11-18). Release numbers go up by 0.0.1 only. **1.5.6 is on hold** by the user's choice ("No release yet"); it would carry D-375 to D-384.
- **`main`** is at `8a89930` (PR #327) plus this handoff's PR. CI green.
- **Dev site** runs `1.5.5-dev.29+8a89930` (deployed 2026-12-16, checked: export columns, Targets search, address links, exception filters; one sign-in key kept across the deploy). "Include CyberArk's built-in Safes" is **off** there.
- **Decision register:** last **D-384**; next **D-385**. **Database scripts:** last `82`; next `83`. Manual scripts: last `10`.
- **No open branches or PRs** other than this handoff's.

## 2. What the 2026-12-16 session delivered

| PR | Piece | Decisions |
|---|---|---|
| #319 | An IIS recycle can no longer leave the API down: the installer's `Iis.KeepAlive` step registers a SYSTEM task that requests `/BlueTrack/api/me` every 5 minutes, and warns when Anonymous is off or Require SSL is on (they stop preload starting the API). Proven on the dev site. | D-378 |
| #320 | "Include CyberArk's built-in Safes" (D-327) could never be saved on; `CyberArkSourceValidation.Normalize` now keeps it, and a reflection test fails if Normalize drops any setting. D-327 and the CP/CCP Reason (D-309) proven on the dev site. | D-379 |
| #321 | A PVWA 3xx names where it redirected (scheme, host, path; no query); failed CPM activity and Application authentication calls are retried once, serially. Not provable on the lab (no load balancer). | D-380 |
| #322, #323 | The API's Data Protection keys are in `web.data_protection_key` (script 82), DPAPI LocalMachine, so a restart no longer signs everyone out. Proven: a SAML sign-in survived an app pool recycle. | D-381 |
| #324 | The Accounts export has CPM Status and Managed by the CPM (read only; the import ignores them). A customer's 2026-12-16 requests went into the backlog. | D-382 |
| #325 | Targets has a Search box (name or any identifier; also used by select-all); the Account Progress address links to its target for users with `ManageTargets`. Also the new working rule in `CLAUDE.md` (section 5). | D-383 |
| #326 | Risk Exceptions shows Active by default, with All; "Expired (past review date)" finds Active exceptions past their review date (nothing sets the Expired status except the import). | D-384 |
| #327 | Design for AD discovery by OU and a Service class: `Archive_Planning_AD-Discovery-By-OU.md`. **Approved** (decisions recorded in the doc by this handoff's PR). | (D-385 next) |

## 3. Next: build step 1 of AD discovery by OU (D-385)

Read `Claude_Docs/Archive_Planning_AD-Discovery-By-OU.md` first; its "Decisions" section is the user's. Step 1 is users found by OU plus the Service class. One PR, then steps 2 (computers to targets) and 3 (groups to Access Groups), each its own PR and D-n.

Where step 1 touches the code:

- **Script `83`:** `web.ad_discovery_scope` (LdapConfigKey, DistinguishedName, IsExclude, IncludeSubtree, IsEnabled, BaseRiskScore 0-1000, AssignClass NULL or a class); `web.discovered_account` gets `FoundBy` (Group, OU, Both), `ScopeKey`, `WhenCreated`; `CK_account_classification_rule_AccountClass` (script 25) gets `'Service'`; a `web.dim_notification_type` row for the new-account notification, disabled (pattern: scripts 71 and 77). Rebuild the local test DB after adding it: `Tools/Reset-BlueTrackLocalTestDb.ps1`.
- **Directory:** `App/Api/AdDiscovery/AdDirectory.cs`: `IAdDirectorySession` gets a paged search of users under a DN (subtree or one level), reading the attributes `FindUsers` already reads plus `whenCreated`; `LdapAdDirectory` implements it with a paged `DirectorySearcher` (page size 500). `App/Api.Tests/Integration/FakeAdDirectory.cs` needs the same, for the tests.
- **Run:** `AdAccountDiscoveryService.ProcessDomainAsync`: after the group members, each Include scope's users, minus those under an Exclude scope, merged into the same per-sAMAccountName set (`FoundBy`, `ScopeKey`); stream the store in batches (the customer's server is short of memory).
- **Risk (decision 3):** the scope's base score is one more risk value in the account's set, scored by `usp_CalculateRiskScoreForAccessGroupSet` (Database/06; it dispatches on the configured algorithm). That procedure takes only Access Group keys today, so it needs an extra-value input (or a sibling procedure). **Confirm this reading with the user** when step 1 is shown.
- **Class:** `AccountClassifier.cs` (`AccountClasses.RuleClasses` gets Service); a scope's AssignClass applies before the rules (`AccountClassificationService.ReclassifyAsync`); a Service account gets no owner from a name rule.
- **UI:** `App/Web/src/views/admin/AdDiscoverySection.vue` (on Data Sources): per-domain scope list with add, edit, check (the DN must exist and be readable); `reports/DiscoveredAccounts.vue`: Found by, Class (with Service), New in the last N days (by WhenCreated, default 30), Not seen in the last run; the classification rule editor offers Service.
- **Notification:** a new `INotificationCheck` ("New account found in a discovery OU": accounts first seen in the last run), pattern `App/Api/Notifications/ApiKeyExpiringCheck.cs`; off until recipients are set.
- **Tests:** `AdAccountDiscoveryMultiDomainTests`, `AccountClassificationDiscoveryTests`, `DiscoveredAccountRepositoryTests`; web `AdDiscoverySection.test.js`, `DiscoveredAccounts.test.js`, `AccountClassification.test.js`.
- **Docs:** decision register, release notes, User Guide (Discovered Accounts), `User_Docs/Admin_SettingsReference_Data.md` (Data Sources) and `Admin_SettingsReference_Notifications.md`, user-docs backlog, and the backlog entry.

## 4. Open items

The backlog (`Planning_Backlog.md`) has the full list; "A customer's requests (2026-12-16)" has theirs, checked against the code.

1. **Questions for the customer, drafted in the session, not sent** (the user sends them): their BlueTrack version; an example Safe for the Safe Access Policy that doesn't show compliant, and whether every matching policy should apply (today: first match); what "unlink from Application" means (Safe, account or target); what a Bulk Onboarding Template import should do; for discovery by OU, which OUs, which object types, roughly how many objects.
2. **Still not sent from the 2026-12-09 handoff:** asking the customer to read Anonymous Authentication and SSL Settings on the `/BlueTrack` application. D-378's keep-alive task covers it whatever they find.
3. **After 1.5.6 reaches the customer:** whether the "CPM activity not read (302)" warnings stop, and where any left say PVWA redirected (D-380); their worker memory with D-376 (`-SampleSeconds 600`).
4. **The customer's other requests** (backlog): Targets list each target's accounts, a Domain field, tags; Vault group drill-down showing the granting AD group; one place for risk settings; a page of what each source discovered; the CyberArk Applications report drill-down and risk score; pending accounts (check the PVWA docs first); searchable help; Progress Rules operator change clearing the value.
5. "Built, but never proven" and the environment items (SMTP, SIEM, second PVWA, remote DC), as before.

## 5. Conventions that are easy to get wrong

All are in `CLAUDE.md` or the docs it links. The lists in the archived handoffs still apply.

- **New working rule (the user, 2026-12-16, in `CLAUDE.md`):** after each coding step, without asking: commit, run the full tests, push, open a PR into `main`, merge it once CI passes (`gh pr checks N --watch`, then `gh pr merge N --merge`), and move on. Fix failing tests or CI first, or stop and report. **Still ask** before deploying, a release, or a message to a customer.
- **Line endings:** the working copy is CRLF (`core.autocrlf=true`), and git stores LF. **Don't use `sed -i` here:** Git Bash's sed rewrote files to LF (twice this session). Edit with Python that reads bytes and writes CRLF back, or the Edit tool.
- **Parallel branches** that each add a decision row, a release-note line and a user-docs-backlog row conflict at the same anchors. Merge one, then merge `main` into the next and keep both sides in number order.
- **SQL constants:** a `const string` holding `{OtherConst}` is not interpolated; use `$"""..."""` (constant interpolated strings work when every hole is a const string).
- **Write requests to the live API** need `X-Requested-With: XMLHttpRequest` (the CSRF guard, D-197). The Targets API needs `ManageTargets`, even to read.
- **Dev site settings:** note any setting before changing it and put it back. Public repository: no customer or lab data in tracked files.

## 6. How to work here (commands)

| Task | Command |
|---|---|
| API tests | `dotnet test App/Api.Tests` (one class: `--filter "FullyQualifiedName~Name"`) against `BlueTrackTest_Local`; rebuild it with `powershell -File Tools/Reset-BlueTrackLocalTestDb.ps1` after a new or changed script. |
| Web tests | `npx vitest run` in `App/Web` (one file: `npx vitest run src/views/X.test.js`). E2E: `npx playwright test` in `App/E2E` (not while CI runs). |
| Deploy to the dev site (ask first) | From the main checkout on an up-to-date, clean `main`: `powershell -NoProfile -ExecutionPolicy Bypass -File Deploy/Install-BlueTrack.ps1 -ConfigFile Deploy/State/answers.BlueTrack.json`. |
| Resource usage | `powershell -File Tools/Get-BlueTrackResourceUsage.ps1 -SampleSeconds 300` (read-only; `Tools/README.md`). |
| Release (ask first) | `Tools/New-BlueTrackRelease.ps1 -Version X.Y.Z -Push`, merge the PR after CI, then `-Version X.Y.Z -Tag -Push`. |

## 7. Where to look

- Rules and folder map: `CLAUDE.md`. Architecture: `Claude_Docs/Design_Architecture.md`.
- Keep-alive (D-378): `Deploy/Modules/BlueTrack.Iis.psm1` (`Register-BlueTrackKeepAliveTask`, `Get-BlueTrackPreloadBlocker`), `Deploy/README.md`, `Tools/Get-BlueTrackResourceUsage.ps1`.
- Data Protection keys (D-381): `App/Api/Auth/SqlXmlRepository.cs`, `Database/82_BlueTrack_DataProtectionKeys.sql`, `DataProtectionKeyStoreTests`.
- PVWA redirects and retries (D-380): `App/Api/CyberArkDirect/PvwaClient.cs` (`SendAsync`, `RedirectTarget`, `ReadCpmActivityAsync`).
- Targets search and address link (D-383): `TargetRepository.cs`, `TargetsController.cs`, `Targets.vue`, `AccountProgressRepository.cs`, `AccountProgressList.vue`.
- Exception filter (D-384): `RiskExceptionRepository.cs` (`StatusConditionSql`), `RiskExceptionsList.vue`.
