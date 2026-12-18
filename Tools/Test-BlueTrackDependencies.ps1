<#
.SYNOPSIS
    Checks BlueTrack's .NET and npm packages for known vulnerabilities and
    available updates (D-394). Every release runs it (New-BlueTrackRelease.ps1).
.DESCRIPTION
    For each .NET project under App/ (dotnet list package --vulnerable and
    --outdated, transitive packages included) and each npm project under App/
    (npm audit, npm outdated, and npm outdated --all for indirect packages
    behind the newest version their range allows), lists:
      - known vulnerabilities, with their severity and advisory;
      - updates within the same major version (usually safe to take);
      - newer major versions (a planned upgrade, not taken automatically).
    It also checks what the package lists don't cover (D-403):
      - this machine's Node.js and .NET SDK and ASP.NET Core runtime, against
        nodejs.org and Microsoft's release metadata. A security release newer
        than the installed version counts as a vulnerability, with the ID
        Node.js-<version>, .NET-<version> or .NET-SDK-<version>;
      - the .NET local tools in dotnet-tools.json and the npm tool pinned in
        New-BlueTrackSbom.ps1 (updates only; no advisory source covers them);
      - the GitHub Actions pinned by commit in .github/workflows (updates only).
    Exits 1 when any vulnerability is found that isn't accepted with
    -AcceptAdvisory, else 0. Updates are reported, never fail the check.
    Needs dotnet, npm and node on PATH and network access to nuget.org, the
    npm registry, nodejs.org, Microsoft's release metadata and api.github.com;
    a source it can't reach is reported as a warning. npm outdated needs the
    project's node_modules (npm ci); without them it reports that and skips
    the update list for that project.
.PARAMETER AcceptAdvisory
    Advisory IDs (e.g. GHSA-xxxx-xxxx-xxxx) to accept for now: listed, but not
    failing the check. For one that has no fix yet; say why in the release PR.
.PARAMETER RequireLatest
    Also fail (exit 2) unless everything is on its latest version (D-404): any
    update within the same major, any newer major not deferred in the
    deferral file, or any source that couldn't be checked. Every release uses
    it (New-BlueTrackRelease.ps1). A vulnerability still exits 1 first.
.PARAMETER DeferralFile
    The updates deliberately not taken (default Tools\dependency-deferrals.json,
    D-404). Each entry has "packages" (names, wildcards allowed), "latest" (the
    versions it covers, e.g. "11.*"), optionally "ecosystem", and the
    "decision" and "reason". A deferred update is listed but never fails the
    check; an entry that matches nothing is reported, so it can be removed.
.PARAMETER PassThru
    Return the findings as objects as well as printing them.
.EXAMPLE
    .\Tools\Test-BlueTrackDependencies.ps1
.EXAMPLE
    .\Tools\Test-BlueTrackDependencies.ps1 -RequireLatest
.EXAMPLE
    .\Tools\Test-BlueTrackDependencies.ps1 -AcceptAdvisory GHSA-abcd-efgh-ijkl
#>
[CmdletBinding()]
param(
    [string[]]$AcceptAdvisory = @(),
    [switch]$RequireLatest,
    [string]$DeferralFile = '',
    [switch]$PassThru
)

# The JSON from dotnet and npm leaves out empty fields (a project with no
# vulnerable packages has no frameworks list), so read it without strict mode,
# even when called from a script that sets it (New-BlueTrackRelease.ps1).
Set-StrictMode -Off
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
# Windows PowerShell 5.1 leaves $PSScriptRoot empty in parameter defaults.
if (-not $DeferralFile) { $DeferralFile = Join-Path $PSScriptRoot 'dependency-deferrals.json' }

function Get-AdvisoryId {
    param([string]$Url)
    if ($Url -match '(GHSA-[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4})') { return $Matches[1] }
    return $Url
}

function Get-MajorVersion {
    param([string]$Version)
    if ($Version -match '^(\d+)') { return [int]$Matches[1] }
    return $null
}

function Invoke-Json {
    <# Runs a command in a folder and parses its JSON output; npm audit and npm outdated exit 1 when they find something. #>
    param([Parameter(Mandatory)] [string]$Folder, [Parameter(Mandatory)] [string]$Command, [Parameter(Mandatory)] [string[]]$Arguments)
    Push-Location $Folder
    try {
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $output = & $Command @Arguments 2>$null
        $ErrorActionPreference = $previous
    } finally {
        Pop-Location
    }
    $text = ($output | Out-String).Trim()
    if (-not $text) { return $null }
    return $text | ConvertFrom-Json
}

function ConvertTo-Version {
    <# The numeric part of a version ("v26.15.1", "10.0.0-rc.1") as [version], or $null. #>
    param([string]$Text)
    if ($Text -match '(\d+\.\d+(\.\d+){0,2})') { return [version]$Matches[1] }
    return $null
}

function Get-WebJson {
    <# GETs a JSON document; when the source can't be read, adds a note and returns $null. #>
    param([Parameter(Mandatory)] [string]$Url, [Parameter(Mandatory)] [string]$What)
    try {
        return Invoke-RestMethod -Uri $Url -UseBasicParsing -TimeoutSec 60 -Headers @{ 'User-Agent' = 'BlueTrack-dependency-check' }
    } catch {
        $notes.Add("${What}: couldn't read $Url ($($_.Exception.Message)), so it was not checked.")
        return $null
    }
}

function Add-Update {
    param([string]$Project, [string]$Ecosystem, [string]$Package, [string]$Current, [string]$Latest, [bool]$Major)
    $updates.Add([pscustomobject]@{ Project = $Project; Ecosystem = $Ecosystem; Package = $Package; Current = $Current; Latest = $Latest; Major = $Major })
}

# Windows PowerShell 5.1 may not offer TLS 1.2 by default.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$vulnerabilities = New-Object System.Collections.Generic.List[object]
$updates = New-Object System.Collections.Generic.List[object]
$notes = New-Object System.Collections.Generic.List[string]

# --- .NET ------------------------------------------------------------------
$projects = Get-ChildItem -Path (Join-Path $repoRoot 'App') -Filter *.csproj -Recurse |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|node_modules)\\' }
foreach ($project in $projects) {
    $name = $project.BaseName
    $vulnerable = Invoke-Json -Folder $repoRoot -Command 'dotnet' -Arguments @('list', $project.FullName, 'package', '--vulnerable', '--include-transitive', '--format', 'json')
    if ($null -eq $vulnerable) { $notes.Add("${name}: dotnet list package --vulnerable gave no output (restore the project first)."); continue }
    foreach ($framework in @($vulnerable.projects | ForEach-Object { $_.frameworks })) {
        foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
            if ($null -eq $package) { continue }
            foreach ($v in @($package.vulnerabilities)) {
                if ($null -eq $v) { continue }
                $vulnerabilities.Add([pscustomobject]@{
                    Project = $name; Ecosystem = 'NuGet'; Package = $package.id; Version = $package.resolvedVersion
                    Severity = $v.severity; Advisory = Get-AdvisoryId $v.advisoryurl; Url = $v.advisoryurl })
            }
        }
    }
    $outdated = Invoke-Json -Folder $repoRoot -Command 'dotnet' -Arguments @('list', $project.FullName, 'package', '--outdated', '--format', 'json')
    foreach ($framework in @($outdated.projects | ForEach-Object { $_.frameworks })) {
        foreach ($package in @($framework.topLevelPackages)) {
            if ($null -eq $package -or -not $package.latestVersion) { continue }
            $updates.Add([pscustomobject]@{
                Project = $name; Ecosystem = 'NuGet'; Package = $package.id; Current = $package.resolvedVersion; Latest = $package.latestVersion
                Major = (Get-MajorVersion $package.latestVersion) -ne (Get-MajorVersion $package.resolvedVersion) })
        }
    }
}

# --- npm -------------------------------------------------------------------
$npmProjects = Get-ChildItem -Path (Join-Path $repoRoot 'App') -Filter package.json -Recurse -Depth 1 |
    Where-Object { $_.FullName -notmatch '\\node_modules\\' }
foreach ($manifest in $npmProjects) {
    $folder = $manifest.DirectoryName
    $name = Split-Path -Leaf $folder
    $audit = Invoke-Json -Folder $folder -Command 'npm' -Arguments @('audit', '--json')
    if ($null -eq $audit -or $null -eq $audit.vulnerabilities) { $notes.Add("${name}: npm audit gave no result (is there a package-lock.json, and can npm reach the registry?)."); }
    else {
        foreach ($entry in $audit.vulnerabilities.PSObject.Properties) {
            $item = $entry.Value
            # Only the advisories themselves, not every package that depends on one.
            foreach ($via in @($item.via)) {
                if ($via -is [string] -or $null -eq $via) { continue }
                $vulnerabilities.Add([pscustomobject]@{
                    Project = $name; Ecosystem = 'npm'; Package = $item.name; Version = $via.range
                    Severity = $via.severity; Advisory = Get-AdvisoryId $via.url; Url = $via.url })
            }
        }
    }
    if (-not (Test-Path (Join-Path $folder 'node_modules'))) { $notes.Add("${name}: no node_modules, so no update list (run npm ci there first)."); continue }
    $outdated = Invoke-Json -Folder $folder -Command 'npm' -Arguments @('outdated', '--json')
    if ($null -ne $outdated) {
        foreach ($entry in $outdated.PSObject.Properties) {
            $item = $entry.Value
            if (-not $item.current) { continue }
            $updates.Add([pscustomobject]@{
                Project = $name; Ecosystem = 'npm'; Package = $entry.Name; Current = $item.current; Latest = $item.latest
                Major = (Get-MajorVersion $item.latest) -ne (Get-MajorVersion $item.current) })
        }
    }
    # Indirect packages behind the newest version their range allows (D-403):
    # npm update takes them. Newer majors of indirect packages are their
    # parents' choice, so they're not listed.
    $packageJson = Get-Content -Raw -Path $manifest.FullName | ConvertFrom-Json
    $directNames = @(@($packageJson.dependencies, $packageJson.devDependencies) |
        Where-Object { $null -ne $_ } | ForEach-Object { $_.PSObject.Properties.Name })
    $everything = Invoke-Json -Folder $folder -Command 'npm' -Arguments @('outdated', '--all', '--json')
    if ($null -ne $everything) {
        $seen = @{}
        foreach ($entry in $everything.PSObject.Properties) {
            if ($directNames -contains $entry.Name) { continue }
            foreach ($item in @($entry.Value)) {
                if ($null -eq $item -or -not $item.current -or $item.current -eq $item.wanted) { continue }
                $key = "$($entry.Name)|$($item.current)|$($item.wanted)"
                if ($seen.ContainsKey($key)) { continue }
                $seen[$key] = $true
                Add-Update -Project $name -Ecosystem 'npm' -Package "$($entry.Name) (indirect; npm update)" -Current $item.current -Latest $item.wanted -Major $false
            }
        }
    }
}

# --- Node.js and .NET on this machine (D-403) --------------------------------
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { $notes.Add('Node.js: node is not on PATH, so it was not checked.') }
else {
    $nodeInstalled = ConvertTo-Version (& node --version)
    $nodeIndex = Get-WebJson -Url 'https://nodejs.org/dist/index.json' -What 'Node.js'
    if ($null -ne $nodeIndex -and $null -ne $nodeInstalled) {
        $nodeReleases = @(foreach ($r in $nodeIndex) {
            [pscustomobject]@{ Version = ConvertTo-Version $r.version; Security = [bool]$r.security; Lts = [bool]$r.lts }
        })
        $sameMajor = @($nodeReleases | Where-Object { $_.Version.Major -eq $nodeInstalled.Major } | Sort-Object Version -Descending)
        $missedSecurity = @($sameMajor | Where-Object { $_.Security -and $_.Version -gt $nodeInstalled })
        if ($missedSecurity.Count -gt 0) {
            $fix = $missedSecurity[0].Version
            $vulnerabilities.Add([pscustomobject]@{
                Project = 'This machine'; Ecosystem = 'Runtime'; Package = 'Node.js'; Version = "$nodeInstalled"
                Severity = "$($missedSecurity.Count) security release(s) since"; Advisory = "Node.js-$fix"; Url = "https://nodejs.org/en/blog/release/v$fix" })
        }
        if ($sameMajor.Count -gt 0 -and $sameMajor[0].Version -gt $nodeInstalled) {
            Add-Update -Project 'This machine' -Ecosystem 'Runtime' -Package 'Node.js' -Current "$nodeInstalled" -Latest "$($sameMajor[0].Version)" -Major $false
        }
        $newestLts = @($nodeReleases | Where-Object { $_.Lts } | Sort-Object Version -Descending) | Select-Object -First 1
        if ($null -ne $newestLts -and $newestLts.Version.Major -gt $nodeInstalled.Major) {
            Add-Update -Project 'This machine' -Ecosystem 'Runtime' -Package 'Node.js (LTS)' -Current "$nodeInstalled" -Latest "$($newestLts.Version)" -Major $true
        }
    }
}

# The .NET channel BlueTrack targets (net10.0 -> 10.0).
$apiProject = Get-Content -Raw -Path (Join-Path $repoRoot 'App/Api/BlueTrack.Api.csproj')
if ($apiProject -notmatch '<TargetFramework>net(\d+\.\d+)') { $notes.Add('.NET: no <TargetFramework> in App/Api/BlueTrack.Api.csproj, so the SDK and runtime were not checked.') }
else {
    $channel = $Matches[1]
    $metadata = Get-WebJson -Url "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json" -What '.NET'
    if ($null -ne $metadata) {
        $dotnetReleases = @(foreach ($r in $metadata.releases) {
            if ($r.'release-version' -match '-') { continue }   # previews and release candidates
            [pscustomobject]@{
                Version = ConvertTo-Version $r.'release-version'; Security = [bool]$r.security; Notes = $r.'release-notes'
                AspNetCore = ConvertTo-Version $r.'aspnetcore-runtime'.version
                Sdks = @(foreach ($s in @($r.sdks)) { if ($null -ne $s -and $s.version -notmatch '-') { ConvertTo-Version $s.version } })
            }
        })
        $dotnetReleases = @($dotnetReleases | Where-Object { $null -ne $_.Version } | Sort-Object Version -Descending)
        $channelVersion = [version]"$channel"
        $inChannel = { param($v) $null -ne $v -and $v.Major -eq $channelVersion.Major -and $v.Minor -eq $channelVersion.Minor }

        # ASP.NET Core runtime: the newest one installed in the channel is what BlueTrack runs on.
        $runtimes = @(& dotnet --list-runtimes 2>$null | Where-Object { $_ -match '^Microsoft\.AspNetCore\.App (\S+)' } |
            ForEach-Object { ConvertTo-Version (($_ -split ' ')[1]) } | Where-Object { & $inChannel $_ } | Sort-Object -Descending)
        if ($runtimes.Count -eq 0) { $notes.Add(".NET: no ASP.NET Core $channel runtime installed here, so the runtime was not checked.") }
        else {
            $runtime = $runtimes[0]
            $missed = @($dotnetReleases | Where-Object { $_.Security -and $null -ne $_.AspNetCore -and $_.AspNetCore -gt $runtime })
            if ($missed.Count -gt 0) {
                $vulnerabilities.Add([pscustomobject]@{
                    Project = 'This machine'; Ecosystem = 'Runtime'; Package = 'ASP.NET Core runtime'; Version = "$runtime"
                    Severity = "$($missed.Count) security release(s) since"; Advisory = ".NET-$($missed[0].Version)"
                    Url = $missed[0].Notes })
            }
            $newestRuntime = @($dotnetReleases | Where-Object { $null -ne $_.AspNetCore } | ForEach-Object { $_.AspNetCore } | Sort-Object -Descending) | Select-Object -First 1
            if ($null -ne $newestRuntime -and $newestRuntime -gt $runtime) {
                Add-Update -Project 'This machine' -Ecosystem 'Runtime' -Package 'ASP.NET Core runtime' -Current "$runtime" -Latest "$newestRuntime" -Major $false
            }
        }

        # SDK: compared within its feature band (10.0.4xx), the band an SDK update stays in.
        $sdks = @(& dotnet --list-sdks 2>$null | ForEach-Object { ConvertTo-Version (($_ -split ' ')[0]) } |
            Where-Object { & $inChannel $_ } | Sort-Object -Descending)
        if ($sdks.Count -eq 0) { $notes.Add(".NET: no $channel SDK installed here, so the SDK was not checked.") }
        else {
            $sdk = $sdks[0]
            $band = [math]::Floor($sdk.Build / 100)
            $bandSdks = { param($release) @($release.Sdks | Where-Object { [math]::Floor($_.Build / 100) -eq $band }) }
            $missed = @($dotnetReleases | Where-Object { $_.Security -and @(& $bandSdks $_ | Where-Object { $_ -gt $sdk }).Count -gt 0 })
            if ($missed.Count -gt 0) {
                $fix = @(& $bandSdks $missed[0] | Sort-Object -Descending)[0]
                $vulnerabilities.Add([pscustomobject]@{
                    Project = 'This machine'; Ecosystem = 'Runtime'; Package = '.NET SDK'; Version = "$sdk"
                    Severity = "$($missed.Count) security release(s) since"; Advisory = ".NET-SDK-$fix"
                    Url = $missed[0].Notes })
            }
            $newestSdk = @($dotnetReleases | ForEach-Object { & $bandSdks $_ } | Sort-Object -Descending) | Select-Object -First 1
            if ($null -ne $newestSdk -and $newestSdk -gt $sdk) {
                Add-Update -Project 'This machine' -Ecosystem 'Runtime' -Package '.NET SDK' -Current "$sdk" -Latest "$newestSdk" -Major $false
            }
        }
    }
}

# --- Tools: dotnet-tools.json and the npm SBOM tool (D-403) ------------------
$toolManifest = Join-Path $repoRoot 'dotnet-tools.json'
if (Test-Path $toolManifest) {
    $tools = (Get-Content -Raw -Path $toolManifest | ConvertFrom-Json).tools
    foreach ($tool in @($tools.PSObject.Properties)) {
        $id = $tool.Name.ToLowerInvariant()
        $index = Get-WebJson -Url "https://api.nuget.org/v3-flatcontainer/$id/index.json" -What "Tool $($tool.Name)"
        if ($null -eq $index) { continue }
        $latest = @($index.versions | Where-Object { $_ -notmatch '-' } | Sort-Object { ConvertTo-Version $_ } -Descending) | Select-Object -First 1
        $current = $tool.Value.version
        if ($latest -and (ConvertTo-Version $latest) -gt (ConvertTo-Version $current)) {
            Add-Update -Project 'Tools' -Ecosystem 'dotnet tool' -Package $tool.Name -Current $current -Latest $latest -Major ((Get-MajorVersion $latest) -ne (Get-MajorVersion $current))
        }
    }
}
$sbomScript = Get-Content -Raw -Path (Join-Path $PSScriptRoot 'New-BlueTrackSbom.ps1')
if ($sbomScript -match "\`$NpmSbomTool\s*=\s*'(?<name>@?[^@']+)@(?<version>[^']+)'") {
    $toolName = $Matches['name']; $current = $Matches['version']
    $latest = Invoke-Json -Folder $repoRoot -Command 'npm' -Arguments @('view', $toolName, 'version', '--json')
    if (-not $latest) { $notes.Add("Tool ${toolName}: npm view gave no version, so it was not checked.") }
    elseif ((ConvertTo-Version $latest) -gt (ConvertTo-Version $current)) {
        Add-Update -Project 'Tools' -Ecosystem 'npm (npx)' -Package $toolName -Current $current -Latest $latest -Major ((Get-MajorVersion $latest) -ne (Get-MajorVersion $current))
    }
}

# --- GitHub Actions pinned by commit (D-403) --------------------------------
$workflows = Get-ChildItem -Path (Join-Path $repoRoot '.github/workflows') -Filter *.yml -ErrorAction SilentlyContinue
$actions = @{}
foreach ($workflow in $workflows) {
    foreach ($m in [regex]::Matches((Get-Content -Raw -Path $workflow.FullName), 'uses:\s*(?<repo>[\w.-]+/[\w.-]+)@(?<sha>[0-9a-f]{40})\s*#\s*(?<tag>v?\d[\w.]*)')) {
        $actions["$($m.Groups['repo'].Value)@$($m.Groups['sha'].Value)"] = $m
    }
}
foreach ($m in $actions.Values) {
    $repo = $m.Groups['repo'].Value; $sha = $m.Groups['sha'].Value; $tag = $m.Groups['tag'].Value
    $releases = Get-WebJson -Url "https://api.github.com/repos/$repo/releases?per_page=100" -What "Action $repo"
    if ($null -eq $releases) { continue }
    $stable = @(foreach ($r in $releases) { if (-not $r.prerelease -and -not $r.draft -and (ConvertTo-Version $r.tag_name)) { $r } }) |
        Sort-Object { ConvertTo-Version $_.tag_name } -Descending
    $stable = @($stable)
    if ($stable.Count -eq 0) { continue }
    $pinnedMajor = Get-MajorVersion ($tag -replace '^v', '')
    $newest = $stable[0].tag_name
    if ((Get-MajorVersion ($newest -replace '^v', '')) -ne $pinnedMajor) {
        Add-Update -Project 'CI' -Ecosystem 'GitHub Action' -Package $repo -Current $tag -Latest $newest -Major $true
    }
    $newestInMajor = @($stable | Where-Object { (Get-MajorVersion ($_.tag_name -replace '^v', '')) -eq $pinnedMajor }) | Select-Object -First 1
    if ($null -ne $newestInMajor) {
        $commit = Get-WebJson -Url "https://api.github.com/repos/$repo/commits/$($newestInMajor.tag_name)" -What "Action $repo"
        if ($null -ne $commit -and $commit.sha -ne $sha) {
            Add-Update -Project 'CI' -Ecosystem 'GitHub Action' -Package $repo -Current "$tag ($($sha.Substring(0, 7)))" -Latest "$($newestInMajor.tag_name) ($($commit.sha.Substring(0, 7)))" -Major $false
        }
    }
}

# --- Report ----------------------------------------------------------------
$unique = @($vulnerabilities | Sort-Object Project, Package, Advisory -Unique)
$failing = @($unique | Where-Object { $AcceptAdvisory -notcontains $_.Advisory })
$accepted = @($unique | Where-Object { $AcceptAdvisory -contains $_.Advisory })

Write-Host ''
Write-Host 'Known vulnerabilities' -ForegroundColor Cyan
if ($unique.Count -eq 0) { Write-Host '  none' }
foreach ($v in $unique) {
    $mark = if ($AcceptAdvisory -contains $v.Advisory) { ' (accepted)' } else { '' }
    # Show the ID -AcceptAdvisory takes when the URL doesn't hold it (Node.js-, .NET- IDs).
    if ($v.Url -notlike "*$($v.Advisory)*") { $mark = " [$($v.Advisory)]$mark" }
    Write-Host ("  {0} {1} {2} {3}: {4} {5}{6}" -f $v.Project, $v.Ecosystem, $v.Package, $v.Version, $v.Severity, $v.Url, $mark)
}
# Deferred updates (D-404): each update is matched against the deferral file.
$deferrals = @()
if (Test-Path $DeferralFile) {
    try { $deferrals = @((Get-Content -Raw -Path $DeferralFile | ConvertFrom-Json).deferrals | Where-Object { $null -ne $_ }) }
    catch { $notes.Add("Deferral file ${DeferralFile}: can't be read ($($_.Exception.Message)), so nothing is deferred.") }
}
$usedDeferrals = @{}
foreach ($u in $updates) {
    $u | Add-Member -NotePropertyName Deferral -NotePropertyValue $null -Force
    for ($i = 0; $i -lt $deferrals.Count; $i++) {
        $d = $deferrals[$i]
        if ($d.ecosystem -and $d.ecosystem -ne $u.Ecosystem) { continue }
        if (-not @(@($d.packages) | Where-Object { $u.Package -like $_ }).Count) { continue }
        if (-not $d.latest -or $u.Latest -notlike $d.latest) { continue }
        $u.Deferral = $d; $usedDeferrals[$i] = $true; break
    }
}
for ($i = 0; $i -lt $deferrals.Count; $i++) {
    if (-not $usedDeferrals.ContainsKey($i)) {
        $notes.Add("Deferral ($($deferrals[$i].decision)) for $(@($deferrals[$i].packages) -join ', ') $($deferrals[$i].latest) matches no update any more: remove it from the deferral file.")
    }
}
# A stale deferral isn't a source that couldn't be checked, so it doesn't fail -RequireLatest.
$staleOnly = @($notes | Where-Object { $_ -like 'Deferral (*' }).Count

function Write-UpdateList {
    param([object[]]$List)
    if ($List.Count -eq 0) { Write-Host '  none' }
    foreach ($u in $List) {
        $mark = if ($u.Deferral) { " (deferred, $($u.Deferral.decision))" } else { '' }
        Write-Host ("  {0} {1} {2}: {3} -> {4}{5}" -f $u.Project, $u.Ecosystem, $u.Package, $u.Current, $u.Latest, $mark)
    }
}
Write-Host ''
Write-Host 'Updates within the same major version' -ForegroundColor Cyan
$minor = @($updates | Where-Object { -not $_.Major } | Sort-Object Project, Package)
Write-UpdateList $minor
Write-Host ''
Write-Host 'Newer major versions (plan these, or defer them in the deferral file)' -ForegroundColor Cyan
$major = @($updates | Where-Object { $_.Major } | Sort-Object Project, Package)
Write-UpdateList $major
foreach ($n in $notes) { Write-Warning $n }
Write-Host ''
$pending = @($updates | Where-Object { -not $_.Deferral })
$unchecked = $notes.Count - $staleOnly
if ($failing.Count -gt 0) {
    Write-Host ("{0} known vulnerabilit{1} not accepted." -f $failing.Count, $(if ($failing.Count -eq 1) { 'y' } else { 'ies' })) -ForegroundColor Red
} else {
    Write-Host ("No unaccepted vulnerabilities ({0} accepted)." -f $accepted.Count) -ForegroundColor Green
}
$deferredCount = @($updates | Where-Object { $_.Deferral }).Count
if ($pending.Count -gt 0 -or $unchecked -gt 0) {
    $colour = if ($RequireLatest) { 'Red' } else { 'Yellow' }
    Write-Host ("Not on the latest: {0} update(s) not taken and not deferred, {1} source(s) not checked ({2} deferred)." -f $pending.Count, $unchecked, $deferredCount) -ForegroundColor $colour
} else {
    Write-Host ("Everything is on its latest version ({0} deferred)." -f $deferredCount) -ForegroundColor Green
}

if ($PassThru) {
    [pscustomobject]@{ Vulnerabilities = $unique; Failing = $failing; Updates = @($updates); Pending = $pending; Notes = @($notes) }
}
if ($failing.Count -gt 0) { exit 1 }
if ($RequireLatest -and ($pending.Count -gt 0 -or $unchecked -gt 0)) { exit 2 }
exit 0
