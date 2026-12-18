<#
.SYNOPSIS
    Checks BlueTrack's .NET and npm packages for known vulnerabilities and
    available updates (D-394). Every release runs it (New-BlueTrackRelease.ps1).
.DESCRIPTION
    For each .NET project under App/ (dotnet list package --vulnerable and
    --outdated, transitive packages included) and each npm project under App/
    (npm audit and npm outdated), lists:
      - known vulnerabilities, with their severity and advisory;
      - updates within the same major version (usually safe to take);
      - newer major versions (a planned upgrade, not taken automatically).
    Exits 1 when any vulnerability is found that isn't accepted with
    -AcceptAdvisory, else 0. Updates are reported, never fail the check.
    Needs dotnet and npm on PATH and network access to nuget.org and the npm
    registry. npm outdated needs the project's node_modules (npm ci); without
    them it reports that and skips the update list for that project.
.PARAMETER AcceptAdvisory
    Advisory IDs (e.g. GHSA-xxxx-xxxx-xxxx) to accept for now: listed, but not
    failing the check. For one that has no fix yet; say why in the release PR.
.PARAMETER PassThru
    Return the findings as objects as well as printing them.
.EXAMPLE
    .\Tools\Test-BlueTrackDependencies.ps1
.EXAMPLE
    .\Tools\Test-BlueTrackDependencies.ps1 -AcceptAdvisory GHSA-abcd-efgh-ijkl
#>
[CmdletBinding()]
param(
    [string[]]$AcceptAdvisory = @(),
    [switch]$PassThru
)

# The JSON from dotnet and npm leaves out empty fields (a project with no
# vulnerable packages has no frameworks list), so read it without strict mode,
# even when called from a script that sets it (New-BlueTrackRelease.ps1).
Set-StrictMode -Off
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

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
    Write-Host ("  {0} {1} {2} {3}: {4} {5}{6}" -f $v.Project, $v.Ecosystem, $v.Package, $v.Version, $v.Severity, $v.Url, $mark)
}
Write-Host ''
Write-Host 'Updates within the same major version' -ForegroundColor Cyan
$minor = @($updates | Where-Object { -not $_.Major } | Sort-Object Project, Package)
if ($minor.Count -eq 0) { Write-Host '  none' }
foreach ($u in $minor) { Write-Host ("  {0} {1} {2}: {3} -> {4}" -f $u.Project, $u.Ecosystem, $u.Package, $u.Current, $u.Latest) }
Write-Host ''
Write-Host 'Newer major versions (plan these)' -ForegroundColor Cyan
$major = @($updates | Where-Object { $_.Major } | Sort-Object Project, Package)
if ($major.Count -eq 0) { Write-Host '  none' }
foreach ($u in $major) { Write-Host ("  {0} {1} {2}: {3} -> {4}" -f $u.Project, $u.Ecosystem, $u.Package, $u.Current, $u.Latest) }
foreach ($n in $notes) { Write-Warning $n }
Write-Host ''
if ($failing.Count -gt 0) {
    Write-Host ("{0} known vulnerabilit{1} not accepted." -f $failing.Count, $(if ($failing.Count -eq 1) { 'y' } else { 'ies' })) -ForegroundColor Red
} else {
    Write-Host ("No unaccepted vulnerabilities ({0} accepted)." -f $accepted.Count) -ForegroundColor Green
}

if ($PassThru) {
    [pscustomobject]@{ Vulnerabilities = $unique; Failing = $failing; Updates = @($updates); Notes = @($notes) }
}
if ($failing.Count -gt 0) { exit 1 }
exit 0
