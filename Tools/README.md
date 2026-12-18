# Tools: checks against a real BlueTrack install

PowerShell scripts that check a running BlueTrack, its sign-in, its directory and its integrations from the command line (D-219), plus the release script (D-226, see [Making a release](#making-a-release-new-bluetrackreleaseps1)). They run on Windows PowerShell 5.1 or PowerShell 7. The checks change nothing (one noted exception) and keep passwords in memory only.

Each prints one line per check, `PASS`, `FAIL`, `WARN` (worth a look) or `INFO` (a fact, or something it can't check), then the totals. The exit code is 1 if any check failed, so a script can be scheduled or used in a pipeline. Counts are shown in the current culture's number format.

| Script | Run it | What it checks |
|---|---|---|
| `Test-BlueTrackHealth.ps1` | On the BlueTrack server, as an Admin | Windows services (IIS, SQL Server, SQL Server Agent, a CI runner if present, and with `gh` a warning when a CI run has been queued over `-CiQueuedMinutes` (10) with none in progress, D-348), the web pages, the version (About), your Windows sign-in, every Deployment page health check, and the nightly SQL Agent jobs' last runs. |
| `Get-BlueTrackResourceUsage.ps1` | On the BlueTrack server, elevated, with VIEW SERVER STATE on SQL Server | Not a check (D-353, D-354): what the BlueTrack worker (w3wp) and SQL Server use of memory and CPU, sampled over `-SampleSeconds` while you run the slow page; where the server's memory is (processes, kernel pools, system cache, the rest) and when it started; the app pool's recycling limits and the API's garbage collector mode; whether IIS keeps the API loaded (start mode, idle time-out, preload, Application Initialization; D-366), whether it starts the API after a recycle (Anonymous Authentication on and Require SSL off for the API's application) and the keep-alive task's last run (D-378) and the pool's IIS events over 7 days; the latest API starts, Self-Hosted Direct pulls and Import and Load job runs; each listed statement's query plan as a `.sqlplan` file in `<OutFile>-plans` (D-373; `-NoPlans` leaves them out); SQL Server's memory and parallelism settings, with a warning when SQL Server is short of memory; how far back its statement statistics reach (a warning under an hour); the database's heaviest statements and the ones returning the most rows. Saved to a file (`-OutFile`) to review and send back; `-NoQueryText` leaves the statements' text out. |
| `Test-BlueTrackSso.ps1` | Anywhere that reaches the site and the IdP, with a test account | SAML and/or OIDC sign-in without a browser, the user's roles, Sign out (SAML Single Logout when set up) and that the session ended. Written for authentik (see below). |
| `Test-BlueTrackLdaps.ps1` | On the host that will bind, before setting up the domain in BlueTrack | DNS, the LDAPS port, the domain controller's certificate (trusted, right name, not expired), a bind made the way BlueTrack makes it, and reading a group. |
| `Test-BlueTrackIntegrations.ps1` | As an Admin | BlueTrack's own Test buttons: the Secrets Store lookup, the CyberArk sources, every data feed; and the break-glass setup (accounts, alert recipients, recent BreakGlassLogon events). |

`Reset-BlueTrackLocalTestDb.ps1` isn't a check: it drops and rebuilds a developer's own test database, `BlueTrackTest_Local` by default (D-240), so local test runs don't collide with CI's `BlueTrackTest`. It refuses any name that doesn't start with `BlueTrackTest_`. It sets the rebuilt database to the SIMPLE recovery model, so its log doesn't grow with every test run (D-401).

`Sql\SafeAccessPolicyCheck.sql` (D-356) is a read-only query to run in the BlueTrack database (SSMS or `sqlcmd -d BlueTrack`): set a Safe's name and it shows why the Safe passes or fails its Safe access policy, member by member and rule by rule, the way the check sees it (the name it compares, the role's permissions a member lacks, the ones it holds outside the role). Send its output back with a Safe access question.

`Test-BlueTrackDependencies.ps1` (D-394) checks every .NET project and npm project under `App\` for known vulnerabilities (`dotnet list package --vulnerable --include-transitive`, `npm audit`) and lists the updates available, within the same major version and newer majors (`--outdated`, `npm outdated`). It also lists indirect npm packages behind the newest version their range allows (`npm outdated --all`; `npm update` takes them), and checks what the package lists don't cover (D-403): this machine's Node.js, .NET SDK and ASP.NET Core runtime against nodejs.org and Microsoft's release metadata (a missed security release counts as a vulnerability, with the ID `Node.js-<version>`, `.NET-<version>` or `.NET-SDK-<version>` shown in brackets), the tools in `dotnet-tools.json`, the npm tool pinned in `New-BlueTrackSbom.ps1`, and the GitHub Actions pinned by commit in `.github/workflows` (updates only). It exits 1 when there's a vulnerability not named in `-AcceptAdvisory`. Updates fail it only with `-RequireLatest` (exit 2: an update not taken and not deferred in `dependency-deferrals.json`, or a source it couldn't reach; D-404); a deferral that matches nothing is a warning, to be removed. Run it any time; every release runs it. It needs network access to nuget.org, the npm registry, nodejs.org, Microsoft's release metadata and api.github.com (a source it can't reach is a warning), and `npm ci` in a project for its update list.

`New-BlueTrackRelease.ps1` makes a release; see [Making a release](#making-a-release-new-bluetrackreleaseps1).

`BlueTrackTools.psm1` holds the shared parts (result lines, an HTTP session that follows redirects itself and keeps its own cookies).

## Examples

```powershell
# On the server, after an install or an update
.\Test-BlueTrackHealth.ps1 -SiteUrl https://bluetrack.company.com

# Memory and CPU: five minutes of samples while the slow page or query runs
.\Get-BlueTrackResourceUsage.ps1 -SampleSeconds 300

# SAML and OIDC with a test account (prompts for the password)
.\Test-BlueTrackSso.ps1 -SiteUrl https://bluetrack.company.com -Credential (Get-Credential)

# The same, with the account's password from the CyberArk Credential Provider
.\Test-BlueTrackSso.ps1 -SiteUrl https://bluetrack.company.com -CpAppId '<app id>' -CpSafe '<safe>' -CpObject '<object>'

# From another domain's server, before adding that domain to BlueTrack
.\Test-BlueTrackLdaps.ps1 -DomainController dc01.example.com -SearchBase 'DC=example,DC=com' -Credential (Get-Credential EXAMPLE\svc-bluetrack-ldap)

# The Test buttons, including one Secrets Store lookup
.\Test-BlueTrackIntegrations.ps1 -SiteUrl https://bluetrack.company.com -SecretSafe '<safe>' -SecretObject '<object>'
```

Every script has full help: `Get-Help .\Test-BlueTrackSso.ps1 -Full`. Add `-Verbose` to `Test-BlueTrackSso.ps1` to see each redirect and sign-in step (secrets in addresses are hidden).

## Limits

- **`Test-BlueTrackSso.ps1` speaks authentik's flow API.** It answers the identification, password, consent and auto-submit steps; an account with MFA or a captcha stops it with the step's name. Another identity provider needs its own version, or a browser.
- **Without a browser, two Single Logout legs can't be checked**: the identity provider's LogoutResponse back to `/api/auth/saml/slo`, and a logout started at the identity provider. Both are front-channel (the browser carries them); the script says so as `INFO`.
- **The sign-ins are real**: they're audited as Logon events, and the account's BlueTrack user is created the first time. Use a test account.
- **A Secrets Store lookup is real too**: BlueTrack records it in the Audit Log as a ConnectionTest event. The secret itself is never shown.
- **An LDAPS bind from a domain controller to itself doesn't answer**; the script gives up after 30 seconds and says so. Run it from another host.
- The API calls use Windows authentication as the account running the script, so it needs the matching permissions; a check it can't make for lack of one is a `WARN`, not a failure.

## SBOMs (`New-BlueTrackSbom.ps1`)

Writes the CycloneDX JSON SBOMs (D-297) to `Sbom\`: `BlueTrack.Api.cdx.json`, `BlueTrack.Migrator.cdx.json` and `BlueTrack.Web.cdx.json`, each listing every package with its version, package URL, licence and hashes. The release tool runs it with the release version; run it by hand after changing packages:
```powershell
.\New-BlueTrackSbom.ps1                  # version from App\Api\BlueTrack.Api.csproj
.\New-BlueTrackSbom.ps1 -Version 1.6.0
```
It needs the .NET SDK and Node.js (npx downloads the pinned npm tool the first time); it runs `dotnet tool restore` for the pinned CycloneDX for .NET tool in `dotnet-tools.json`.

## Making a release (`New-BlueTrackRelease.ps1`)

A release takes two runs, because `main` changes only through a pull request (D-226). Run it in your clone of the repository (not on the server), with git, Python 3 with `python-docx` and, for `-Push`, the GitHub CLI signed in. `-WhatIf` shows what a run would do (it still fetches).

1. **Prepare**, on an up-to-date, clean `main`:
   ```powershell
   .\New-BlueTrackRelease.ps1 -Version 1.1.0 -Push   # add -Date 2026-10-20 to date it other than today
   ```
   It checks that the version is greater than the latest `v*` tag, that neither the tag nor the release branch exists, that the Unreleased section of `User_Docs\Release_Notes.md` lists something, and that no package has a known vulnerability and that everything is on its latest version (`npm ci` in `App\Web` and `App\E2E`, `dotnet restore`, then `Test-BlueTrackDependencies.ps1 -RequireLatest`, above; D-394, D-404). Update a vulnerable package before releasing; if one has no fix yet, name its advisory with `-AcceptAdvisory GHSA-...` and say why in the pull request. Take every update it lists; for one you decide not to take, add an entry to `Tools\dependency-deferrals.json` (the packages, the versions it covers such as `11.*`, the decision and the reason). The pull request lists the deferrals. Then, on a new branch `YYYY-MM-DD-release-v1.1.0`, it sets `<Version>` in `App\Api\BlueTrack.Api.csproj` and the `VERSION` file at the repo root (D-311), renames Unreleased to `## 1.1.0 (date)` (dropping empty subsections), rebuilds `Published_Docs\`, writes the SBOMs in `Sbom\` for 1.1.0 (`New-BlueTrackSbom.ps1`, below), adds a new empty Unreleased section and commits `Release v1.1.0`. `-Push` pushes the branch and opens the pull request; without it, the script prints the commands. If a step fails before the commit, the branch is removed and you're back on `main`.
2. **Merge** the pull request (a merge or a squash).
3. **Tag**, from anywhere in the clone:
   ```powershell
   .\New-BlueTrackRelease.ps1 -Version 1.1.0 -Tag -Push
   ```
   It finds the commit on `origin/main` that set `<Version>` to 1.1.0 and signs the tag `v1.1.0` on it (`git tag -s`; set up a signing key first: `Deploy\README.md`, "Making a signed release"). `-Push` pushes the tag, creates the GitHub release **BlueTrack v1.1.0** with that version's release notes, and checks that GitHub verified the signature, which `Update-BlueTrack.ps1` requires.

Between releases the build stamps the version from git, so About and the Deployment page show where a build came from:

| Built from | Shows |
|---|---|
| The release tag `v1.1.0`, no local changes | `1.1.0` |
| 12 commits after the latest `v*` tag | `1.1.0-dev.12+abc1234`: the csproj `<Version>`, the commit count and the commit |
| A clone without tags (CI's shallow checkout) | `1.1.0-dev+abc1234` |
| Any of those with uncommitted changes to tracked files | `...+abc1234.dirty` |
| No git, or no `.git` folder (the source zip `Update-BlueTrack.ps1` downloads) | `1.1.0` |

Scripts here must pass PSScriptAnalyzer with `Deploy\PSScriptAnalyzerSettings.psd1`, like `Deploy/`.
