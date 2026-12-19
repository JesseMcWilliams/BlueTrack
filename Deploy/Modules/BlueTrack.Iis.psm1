#Requires -Modules WebAdministration
<#
.SYNOPSIS
    Creates the IIS Application Pool, Site, and nested /BlueTrack Application
    BlueTrack needs -- the piece Design_Deployment-Methodology.md flagged as
    not yet built anywhere in the repo. Every step here is idempotent
    (check-then-create); pass -Force to remove and recreate something that
    already exists instead of leaving it alone.
#>

Set-StrictMode -Version Latest

function New-BlueTrackAppPool {
    <#
    .SYNOPSIS
        Creates the site's Application Pool (No Managed Code, AlwaysRunning) --
        ASP.NET Core Module hosts its own runtime. Leaves an existing pool
        alone unless -Force, which recreates it.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Name,
        [switch]$Force
    )

    $existing = Get-Item "IIS:\AppPools\$Name" -ErrorAction SilentlyContinue
    if ($existing -and $Force -and $PSCmdlet.ShouldProcess("IIS:\AppPools\$Name", 'Remove existing Application Pool')) {
        Remove-WebAppPool -Name $Name
        $existing = $null
    }

    if ($existing) {
        Write-Host "Application Pool '$Name' already exists -- leaving it alone (pass -Force to recreate); only its start mode and idle time-out are checked."
    } elseif ($PSCmdlet.ShouldProcess("IIS:\AppPools\$Name", 'Create Application Pool (No Managed Code -- ANCM manages its own runtime)')) {
        New-WebAppPool -Name $Name | Out-Null
        Set-ItemProperty "IIS:\AppPools\$Name" -Name managedRuntimeVersion -Value ''
    }

    # D-332: the API's background services (the nightly Self-Hosted Direct
    # pull, AD discovery, data feeds, notifications) only run while its worker
    # process is up. IIS's default idle time-out (20 minutes) stopped it
    # overnight on a quiet server, so the 01:30 pull never ran (found on the
    # dev host 2026-11-04). Applied on every run, not only at creation, so an
    # existing pool is corrected by an upgrade. preloadEnabled on the
    # /BlueTrack Application (New-BlueTrackSite) loads the API when the pool starts.
    if ($PSCmdlet.ShouldProcess("IIS:\AppPools\$Name", 'Set startMode AlwaysRunning and idle time-out 0 (never)')) {
        $pool = Get-Item "IIS:\AppPools\$Name"
        if ($pool.startMode -ne 'AlwaysRunning') {
            Set-ItemProperty "IIS:\AppPools\$Name" -Name startMode -Value 'AlwaysRunning'
            Write-Host "Application Pool '$Name': start mode set to AlwaysRunning."
        }
        if ($pool.processModel.idleTimeout -ne [TimeSpan]::Zero) {
            Set-ItemProperty "IIS:\AppPools\$Name" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
            Write-Host "Application Pool '$Name': idle time-out turned off (was $($pool.processModel.idleTimeout))."
        }
    }
}

function New-BlueTrackCertificateBinding {
    <#
    .SYNOPSIS
        Resolves the certificate to bind: an existing thumbprint if given, a
        freshly generated self-signed certificate otherwise (loudly warned as
        non-production-appropriate).
    .OUTPUTS
        The certificate thumbprint to bind.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([string])]
    param(
        [string]$CertificateThumbprint,
        [Parameter(Mandatory)] [string]$Hostname,
        [switch]$GenerateSelfSigned
    )

    if ($CertificateThumbprint) {
        $cert = Get-Item "Cert:\LocalMachine\My\$CertificateThumbprint" -ErrorAction SilentlyContinue
        if (-not $cert) {
            throw "No certificate with thumbprint '$CertificateThumbprint' found in Cert:\LocalMachine\My."
        }
        return $CertificateThumbprint
    }

    if (-not $GenerateSelfSigned) {
        throw 'No -CertificateThumbprint supplied and -GenerateSelfSigned was not requested -- cannot configure an HTTPS binding.'
    }

    Write-Warning "Generating a SELF-SIGNED certificate for '$Hostname'. This is only appropriate for Dev/Test -- browsers will show a trust warning, and this must never be used for a real Staging/Production environment."
    if ($PSCmdlet.ShouldProcess($Hostname, 'New-SelfSignedCertificate')) {
        $cert = New-SelfSignedCertificate -DnsName $Hostname -CertStoreLocation Cert:\LocalMachine\My -FriendlyName "BlueTrack self-signed ($Hostname)"
        return $cert.Thumbprint
    }
}

function New-BlueTrackSite {
    <#
    .SYNOPSIS
        Creates the IIS site (physical root = the built SPA), its bindings,
        and the nested /BlueTrack Application pointing at the published API output.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$SiteName,
        [Parameter(Mandatory)] [string]$AppPoolName,
        [Parameter(Mandatory)] [string]$SpaPhysicalPath,
        [Parameter(Mandatory)] [string]$ApiPhysicalPath,
        [Parameter(Mandatory)] [string]$Hostname,
        [int]$HttpPort = 80,
        [int]$HttpsPort = 443,
        [string]$CertificateThumbprint,
        [switch]$Force
    )

    $existingSite = Get-Website -Name $SiteName -ErrorAction SilentlyContinue
    if ($existingSite) {
        if (-not $Force) {
            Write-Host "Site '$SiteName' already exists -- leaving it alone (pass -Force to recreate). Only its folder, the nested /BlueTrack Application and web.config will be (re)checked."
            # D-187: a site created before the pages had their own folder
            # points at the repo's App/Web/dist; move it.
            if ($existingSite.PhysicalPath -ne $SpaPhysicalPath -and $PSCmdlet.ShouldProcess($SiteName, "Point the site at $SpaPhysicalPath (was $($existingSite.PhysicalPath))")) {
                Set-ItemProperty -Path "IIS:\Sites\$SiteName" -Name physicalPath -Value $SpaPhysicalPath
                Write-Host "Site '$SiteName' now serves $SpaPhysicalPath (was $($existingSite.PhysicalPath))."
            }
            # Found 2026-10-13: a new CertificateThumbprint never reached an existing site,
            # so replacing the certificate needed a hand-made netsh/IIS change.
            if ($CertificateThumbprint) {
                $httpsBinding = Get-WebBinding -Name $SiteName -Protocol https -Port $HttpsPort -HostHeader $Hostname
                if (-not $httpsBinding) {
                    if ($PSCmdlet.ShouldProcess($SiteName, "Add the https binding for ${Hostname}:$HttpsPort")) {
                        New-WebBinding -Name $SiteName -Protocol https -Port $HttpsPort -HostHeader $Hostname -SslFlags 1
                        (Get-WebBinding -Name $SiteName -Protocol https -Port $HttpsPort -HostHeader $Hostname).AddSslCertificate($CertificateThumbprint, 'My')
                    }
                } elseif ("$($httpsBinding.certificateHash)" -ne $CertificateThumbprint -and
                          $PSCmdlet.ShouldProcess("${Hostname}:$HttpsPort", "Bind certificate $CertificateThumbprint (was $($httpsBinding.certificateHash))")) {
                    $httpsBinding.RemoveSslCertificate()
                    $httpsBinding.AddSslCertificate($CertificateThumbprint, 'My')
                    Write-Host "Site '$SiteName' now uses certificate $CertificateThumbprint for ${Hostname}:$HttpsPort."
                }
            }
        } else {
            if ($PSCmdlet.ShouldProcess($SiteName, 'Remove existing site')) {
                Remove-Website -Name $SiteName
                $existingSite = $null
            }
        }
    }

    if (-not $existingSite) {
        if ($PSCmdlet.ShouldProcess($SiteName, "Create site at $SpaPhysicalPath")) {
            New-Website -Name $SiteName -PhysicalPath $SpaPhysicalPath -ApplicationPool $AppPoolName `
                -Port $HttpPort -HostHeader $Hostname | Out-Null

            if ($CertificateThumbprint) {
                New-WebBinding -Name $SiteName -Protocol https -Port $HttpsPort -HostHeader $Hostname -SslFlags 1
                $binding = Get-WebBinding -Name $SiteName -Protocol https
                $binding.AddSslCertificate($CertificateThumbprint, 'My')
            }
        }
    }

    # D-163: named "BlueTrack", not "api" -- see the matching comment in
    # Deploy/Templates/site-web.config.template for why. The real external
    # API root ends up being /BlueTrack/api/... (the "api" segment comes
    # from the controllers' own route templates, not from this Application's
    # name), not the /BlueTrack/api/api/... a name of "api" would require.
    $existingApiApp = Get-WebApplication -Site $SiteName -Name 'BlueTrack' -ErrorAction SilentlyContinue
    if ($existingApiApp -and -not $Force) {
        Write-Host "Application '/BlueTrack' under site '$SiteName' already exists -- leaving it alone (pass -Force to recreate)."
    } else {
        if ($existingApiApp -and $PSCmdlet.ShouldProcess("$SiteName/BlueTrack", 'Remove existing Application')) {
            Remove-WebApplication -Site $SiteName -Name 'BlueTrack'
        }
        if ($PSCmdlet.ShouldProcess("$SiteName/BlueTrack", "Create Application at $ApiPhysicalPath")) {
            New-WebApplication -Site $SiteName -Name 'BlueTrack' -PhysicalPath $ApiPhysicalPath -ApplicationPool $AppPoolName | Out-Null
        }
    }
    # D-332: load the API as soon as the pool starts (and after each
    # recycle), not at the first request, so its background services run on a
    # quiet server. Needs IIS Application Initialization (Prereq.IisAppInit).
    # Stored in applicationHost.config, so publish doesn't undo it; set on
    # every run, so an existing Application gets it on upgrade.
    if ($PSCmdlet.ShouldProcess("$SiteName/BlueTrack", 'Set preloadEnabled')) {
        $apiApp = Get-WebApplication -Site $SiteName -Name 'BlueTrack' -ErrorAction SilentlyContinue
        if ($apiApp -and -not $apiApp.preloadEnabled) {
            Set-ItemProperty "IIS:\Sites\$SiteName\BlueTrack" -Name preloadEnabled -Value $true
            Write-Host "Application '/BlueTrack': preload turned on."
        }
    }

    # Note: the /BlueTrack Application's own web.config (ANCM registration)
    # is generated automatically by `dotnet publish` into $ApiPhysicalPath --
    # nothing to author here.

    # D-378: say so when someone has turned Anonymous off or Require SSL on.
    # Either rejects preload's warm-up request, so after a recycle the API
    # stays down until someone opens the site (found at a customer,
    # reproduced on the dev site 2026-12-03 and 2026-12-16). Anonymous is
    # turned back on just below (D-162); Require SSL is left as it is, in case
    # a policy wants it, and the keep-alive task (Iis.KeepAlive) covers it.
    if (Get-Website -Name $SiteName -ErrorAction SilentlyContinue) {
        foreach ($blocker in @(Get-BlueTrackPreloadBlocker -SiteName $SiteName)) {
            $action = if ($blocker.Setting -eq 'Anonymous') {
                'The installer turns it back on now (BlueTrack still requires sign-in, D-162).'
            } else {
                'The installer leaves it on; the keep-alive task (Iis.KeepAlive) starts the API again within 5 minutes of a recycle.'
            }
            Write-Warning "$($blocker.Text). With it, IIS doesn't start the API after a recycle until someone opens the site (D-378). $action"
        }
    }

    # D-162: BlueTrack.Api defers Windows Integrated Auth to IIS's own
    # native handshake when IIS-hosted (AuthenticationExtensions.cs's
    # IsIisHosted()/GetPrimaryAuthenticationScheme()) rather than running
    # its own Negotiate handler, which cannot coexist with IIS/ANCM at
    # all. Both windowsAuthentication AND anonymousAuthentication stay
    # enabled together (not windowsAuthentication alone) so the app's own
    # Cookie/OIDC/SAML/DevFakeAuth-authenticated requests -- which never
    # present Windows credentials -- aren't rejected by IIS before they
    # even reach the app; ASP.NET Core's own [Authorize] enforcement
    # downstream still gates unauthenticated requests exactly as it does
    # for a self-hosted deployment.
    if ($PSCmdlet.ShouldProcess("$SiteName/BlueTrack", 'Enable IIS Windows Authentication (with Anonymous also enabled)')) {
        # These two sections are locked (overrideModeDefault="Deny") on a
        # stock IIS install -- confirmed directly on a real host, where
        # Set-WebConfigurationProperty against either one failed with
        # "This configuration section cannot be used at this path" until
        # unlocked. Unlocking is a one-time, server-wide, idempotent action
        # (safe to repeat every run) that only WIDENS what any site is
        # *allowed* to configure -- it doesn't change any existing site's
        # actual auth behavior on its own.
        & "$env:windir\system32\inetsrv\appcmd.exe" unlock config -section:system.webServer/security/authentication/windowsAuthentication | Out-Host
        & "$env:windir\system32\inetsrv\appcmd.exe" unlock config -section:system.webServer/security/authentication/anonymousAuthentication | Out-Host

        # D-189: written to applicationHost.config (a <location> for
        # "<site>/BlueTrack"), not through IIS:\Sites\...\BlueTrack, which
        # writes the API's own web.config -- a file `dotnet publish` replaces
        # (confirmed 2026-10-09). Since D-172 the app also inherits these
        # from the site root's applicationHost.config setting below, so IIS
        # may not write a separate entry here; either way, nothing that
        # publish replaces holds them.
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location "$SiteName/BlueTrack" -Filter 'system.webServer/security/authentication/windowsAuthentication' -Name enabled -Value $true
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location "$SiteName/BlueTrack" -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name enabled -Value $true
    }

    # D-172, corrected by D-175: the SPA calls /api/... at the SITE ROOT,
    # which D-166's rewrite rule hands to /BlueTrack/api/... inside IIS. On
    # DCACYBSQL01 browser sign-in through /api/... looped (401.1) while
    # /BlueTrack/api/me worked; turning Windows auth on here appeared to fix
    # it, but the loop came back after a redeploy with this still on, and a
    # full iisreset is what cleared it (see Restart-BlueTrackIisService). On
    # this dev host the rewritten path signed in with this setting on or off.
    # Kept as harmless and consistent, with Anonymous still on so the SPA's
    # static files never ask for credentials. Written to
    # applicationHost.config (not the root web.config) because that file is
    # regenerated from Templates/ by Set-BlueTrackSiteWebConfig and wiped by
    # every SPA build.
    if ($PSCmdlet.ShouldProcess($SiteName, 'Enable IIS Windows Authentication at the site root (with Anonymous also enabled)')) {
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $SiteName -Filter 'system.webServer/security/authentication/windowsAuthentication' -Name enabled -Value $true
        Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $SiteName -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name enabled -Value $true
    }
}

function Set-BlueTrackSiteWebConfig {
    <#
    .SYNOPSIS
        Writes the site-root web.config (SPA fallback-to-index.html URL Rewrite
        rule) from Deploy/Templates/site-web.config.template. This is the piece
        Design_Deployment-Methodology.md flagged as not yet built anywhere.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$RepoRoot,
        [Parameter(Mandatory)] [string]$SpaPhysicalPath
    )

    $templatePath = Join-Path $RepoRoot 'Deploy\Templates\site-web.config.template'
    if (-not (Test-Path $templatePath)) {
        throw "Could not find '$templatePath'."
    }

    $destinationPath = Join-Path $SpaPhysicalPath 'web.config'
    if ($PSCmdlet.ShouldProcess($destinationPath, 'Write site-root web.config (SPA URL Rewrite fallback rule)')) {
        Copy-Item -Path $templatePath -Destination $destinationPath -Force
    }
}

function Restart-BlueTrackAppPool {
    <#
    .SYNOPSIS
        Recycles the Application Pool, so a newly published API build loads.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Name
    )

    if ($PSCmdlet.ShouldProcess($Name, 'Recycle Application Pool')) {
        Restart-WebAppPool -Name $Name
    }
}

function Test-BlueTrackSqlServerIsLocal {
    <#
    .SYNOPSIS
        Whether a SQL Server instance name (Server=/Data Source= value) points
        at this machine: localhost, ., (local), this computer's name or FQDN,
        or a name/address that resolves to one of this machine's addresses.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)] [string]$SqlServerInstance
    )

    # Strip a protocol prefix (tcp:, np:, lpc:), an instance name and a port.
    $hostPart = ($SqlServerInstance -replace '^[a-zA-Z]+:', '') -split '[\x5C,]' | Select-Object -First 1
    $hostPart = $hostPart.Trim()
    if ($hostPart -in '.', '(local)', 'localhost', '127.0.0.1', '::1', '') { return $true }

    $computer = Get-CimInstance Win32_ComputerSystem
    $localNames = @($env:COMPUTERNAME)
    if ($computer.PartOfDomain) { $localNames += "$($env:COMPUTERNAME).$($computer.Domain)" }
    if ($hostPart -in $localNames) { return $true }

    try {
        $localAddresses = @([System.Net.Dns]::GetHostAddresses($env:COMPUTERNAME) | ForEach-Object { $_.ToString() })
        $targetAddresses = @([System.Net.Dns]::GetHostAddresses($hostPart) | ForEach-Object { $_.ToString() })
        return [bool]($targetAddresses | Where-Object { $_ -in $localAddresses -or $_ -in '127.0.0.1', '::1' })
    } catch {
        # Unresolvable here: treat as remote and let the grant or the
        # smoke test's 18456 diagnosis show otherwise.
        return $false
    }
}

function Get-BlueTrackAppPoolSqlLogin {
    <#
    .SYNOPSIS
        The Windows account an Application Pool actually presents to SQL
        Server under Windows Integrated Security (D-171).
    .DESCRIPTION
        A custom identity (a gMSA or service account) arrives as itself.
        Otherwise it depends on where SQL Server runs:
          - Same machine as IIS: the pool's own local identity --
            IIS APPPOOL\<pool> for ApplicationPoolIdentity. Confirmed live on
            two hosts (Server 2019 and 2022) from the SID on SQL Server's
            18456 events. SQL Server's message text names the computer
            account (DOMAIN\HOSTNAME$) instead, but a login for that is never
            matched (D-170 granted it and still failed). NetworkService,
            LocalSystem and LocalService follow the same rule (their own
            NT AUTHORITY account); untested.
          - Another machine: the computer account, DOMAIN\HOSTNAME$ --
            standard Windows behavior for these identities on the network,
            not yet tested on a BlueTrack host.
    .OUTPUTS
        [string] the login name, e.g. IIS APPPOOL\BlueTrack-AppPool.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string]$AppPoolName,
        [Parameter(Mandatory)] [string]$SqlServerInstance
    )

    $processModel = Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel -ErrorAction SilentlyContinue
    if (-not $processModel) {
        throw "Application Pool '$AppPoolName' not found -- run the Iis.AppPool step first."
    }
    if ($processModel.identityType -eq 'SpecificUser') {
        return $processModel.userName
    }

    if (Test-BlueTrackSqlServerIsLocal -SqlServerInstance $SqlServerInstance) {
        switch ($processModel.identityType) {
            'ApplicationPoolIdentity' { return "IIS APPPOOL\$AppPoolName" }
            'NetworkService' { return 'NT AUTHORITY\NETWORK SERVICE' }
            'LocalSystem' { return 'NT AUTHORITY\SYSTEM' }
            'LocalService' { return 'NT AUTHORITY\LOCAL SERVICE' }
        }
    }

    if ($processModel.identityType -eq 'LocalService') {
        throw "Application Pool '$AppPoolName' runs as LocalService, which has no network identity and cannot use Windows authentication to a SQL Server on another machine. Use ApplicationPoolIdentity or a dedicated account."
    }
    if (-not (Get-CimInstance Win32_ComputerSystem).PartOfDomain) {
        throw "This server isn't domain-joined, so there's no DOMAIN\$($env:COMPUTERNAME)`$ computer account for a remote SQL Server to accept. Use a SQL login (-UseWindowsAuth `$false) or pass -AppPoolSqlLogin."
    }
    # Resolved via its SID, so the domain part is the machine's own NetBIOS
    # domain, not the (possibly different) installing user's.
    $account = New-Object System.Security.Principal.NTAccount("$($env:COMPUTERNAME)`$")
    $sid = $account.Translate([System.Security.Principal.SecurityIdentifier])
    return $sid.Translate([System.Security.Principal.NTAccount]).Value
}

function Restart-BlueTrackIisService {
    <#
    .SYNOPSIS
        Full IIS restart (iisreset) after the IIS steps (D-175).
    .DESCRIPTION
        On DCACYBSQL01, after a redeploy changed IIS configuration and
        recycled the app pool, browser sign-in through the rewritten /api/...
        path looped (401.1) until a full iisreset -- an app pool recycle
        wasn't enough. This dev host showed the same kind of failure on the
        first request after an IIS configuration change. Stops EVERY site on
        the server briefly, which is why the step is opt-in.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()

    if ($PSCmdlet.ShouldProcess('IIS (all sites on this server)', 'iisreset /restart')) {
        & "$env:windir\System32\iisreset.exe" /restart | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "iisreset failed (exit code $LASTEXITCODE)."
        }
    }
}

function Restart-BlueTrackSite {
    <#
    .SYNOPSIS
        Stops and starts the BlueTrack site, so IIS registers its URLs and
        their Windows sign-in settings with HTTP.sys again (D-188).
    .DESCRIPTION
        2026-10-09 on the dev host: after a redeploy, sign-in through the
        rewritten /api/... path looped (401.1, Win32 85) and a full iisreset
        did NOT clear it, but a change to the site's configuration did
        (enabling Failed Request Tracing). iisreset restarts W3SVC and WAS but
        not HTTP.sys, which holds the kernel-mode authentication settings;
        stopping a site removes its URLs from HTTP.sys and starting it adds
        them back with the current settings. Only this site stops, for a
        moment. The likely cause, not a confirmed one.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$SiteName
    )

    if (-not (Get-Website -Name $SiteName -ErrorAction SilentlyContinue)) {
        throw "Site '$SiteName' doesn't exist -- run the Iis.Site step first."
    }
    if ($PSCmdlet.ShouldProcess($SiteName, 'Stop and start the site (re-registers its URLs and sign-in settings)')) {
        Stop-Website -Name $SiteName
        Start-Sleep -Seconds 2
        Start-Website -Name $SiteName
        $state = (Get-Website -Name $SiteName).State
        if ($state -ne 'Started') {
            throw "Site '$SiteName' didn't start again (state: $state)."
        }
        Write-Host "Site '$SiteName' restarted."
    }
}

function Get-BlueTrackPreloadBlocker {
    <#
    .SYNOPSIS
        Lists the IIS settings on the /BlueTrack application that stop preload
        loading the API after a recycle (D-378): Anonymous Authentication off,
        or Require SSL on. Read-only.
    .DESCRIPTION
        Preload's warm-up request is anonymous and not over SSL, so either
        setting rejects it before it reaches the API, and the API stays down
        until someone opens the site. Reproduced on the dev site (2026-12-03,
        2026-12-16); the reason is inferred, not found in Microsoft's
        documentation. Reads the values in effect for "<site>/BlueTrack",
        including any inherited from the site or the server.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [string]$SiteName)

    $location = "$SiteName/BlueTrack"
    $anonymous = (Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $location `
            -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name enabled).Value
    if (-not [bool]$anonymous) {
        [pscustomobject]@{ Setting = 'Anonymous'; Text = "Anonymous Authentication is off on $location" }
    }
    # IIS returns sslFlags as 0 when none is set, otherwise as names ("Ssl,SslNegotiateCert"); Ssl is 8.
    $sslFlags = (Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $location `
            -Filter 'system.webServer/security/access' -Name sslFlags).Value
    $requireSsl = if ($sslFlags -is [int]) { ($sslFlags -band 8) -ne 0 } else { @("$sslFlags" -split ',' | ForEach-Object { $_.Trim() }) -contains 'Ssl' }
    if ($requireSsl) {
        [pscustomobject]@{ Setting = 'RequireSsl'; Text = "Require SSL is on for $location (SSL Settings: $sslFlags)" }
    }
}

function Get-BlueTrackTaskLastRun {
    <#
    .SYNOPSIS
        A scheduled task's last run time and result, from the Task Scheduler
        COM API (D-417).
    .DESCRIPTION
        Get-ScheduledTaskInfo gave wrong times on the dev host (Windows Server
        2019, build 17763; 2026-12-18): the seconds were the minutes (22:45:45
        for a run the Task Scheduler history logged at 22:45:01). Compared
        with the time just before registering, a run could look like it hadn't
        happened. The COM API's times matched the history.
    .OUTPUTS
        An object with LastRunTime (local time; 1899-12-30 if it never ran)
        and LastTaskResult.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string]$TaskPath,
        [Parameter(Mandatory)] [string]$TaskName
    )
    $service = New-Object -ComObject 'Schedule.Service'
    $service.Connect()
    $folder = $TaskPath.TrimEnd('\')
    if (-not $folder) { $folder = '\' }
    $task = $service.GetFolder($folder).GetTask($TaskName)
    [pscustomobject]@{ LastRunTime = $task.LastRunTime; LastTaskResult = $task.LastTaskResult }
}

function Register-BlueTrackKeepAliveTask {
    <#
    .SYNOPSIS
        Registers the keep-alive scheduled task (D-378): every 5 minutes, as
        SYSTEM, one request to the API with Windows sign-in, so an IIS recycle
        can't leave the API (and the nightly pull) down until someone opens
        the site. Then runs it once and reports whether that request worked.
    .DESCRIPTION
        Preload starts the API after a recycle only while Anonymous
        Authentication is on and Require SSL is off (Get-BlueTrackPreloadBlocker).
        This request uses HTTPS and Windows sign-in, so it gets through either
        setting: on the dev site, with Anonymous off and then with Require SSL
        on, an anonymous request got a 401 and the API stayed down, but this
        request, run as SYSTEM, started it (2026-12-16). On a server that isn't
        a domain controller, SYSTEM signs in as the computer account; Windows'
        loopback check or a missing SPN for the host name could refuse that,
        so the first run is checked and a failure is a warning, not an error.
        Replaces an existing task of the same name (it keeps no state).
        A request to a running API costs one sign-in and a small reply.
    .OUTPUTS
        A hashtable for the installer's step: Status and Message.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([hashtable])]
    param(
        [Parameter(Mandatory)] [string]$SiteName,
        [Parameter(Mandatory)] [string]$Hostname,
        [int]$HttpsPort = 443,
        [ValidateRange(1, 60)] [int]$IntervalMinutes = 5
    )

    $taskPath = '\BlueTrack\'
    $taskName = "$SiteName-KeepAlive"
    $url = "https://$($Hostname):$HttpsPort/BlueTrack/api/me"
    # No double quotes inside: Task Scheduler passes this as one quoted argument.
    # Exit 1 on any failure, so the task's Last Run Result shows it.
    $command = "`$ProgressPreference = 'SilentlyContinue'; " +
    "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; " +
    "try { Invoke-WebRequest -Uri '$url' -UseBasicParsing -UseDefaultCredentials -TimeoutSec 90 | Out-Null; exit 0 } catch { exit 1 }"

    if (-not $PSCmdlet.ShouldProcess("$taskPath$taskName", "Register a task that requests $url every $IntervalMinutes minutes as SYSTEM")) {
        return @{ Status = 'Completed'; Message = "Would register $taskPath$taskName (WhatIf)" }
    }
    # D-399: noted before registering. Registering can itself start a run at once
    # (seen 2026-12-18), and while that run is going, Start-ScheduledTask below is
    # ignored (MultipleInstances IgnoreNew); any run that ends after this time counts.
    # LastRunTime has whole seconds, hence the second's margin.
    $since = (Get-Date).AddSeconds(-1)
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -Command `"$command`""
    # No repetition duration: it repeats indefinitely, and carries on after a restart.
    $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount
    $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 3)
    Register-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force `
        -Description "BlueTrack (D-378): requests $url with Windows sign-in every $IntervalMinutes minutes, so IIS starts the API again after a recycle. Last Run Result 0 = the request worked; 1 = it failed." | Out-Null
    Write-Host "Scheduled task '$taskPath$taskName' registered: every $IntervalMinutes minutes, as SYSTEM, $url."

    # Run it once now and wait for the result.
    Start-ScheduledTask -TaskPath $taskPath -TaskName $taskName
    $deadline = (Get-Date).AddSeconds(120)
    do {
        Start-Sleep -Seconds 3
        $info = Get-BlueTrackTaskLastRun -TaskPath $taskPath -TaskName $taskName
        $state = (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName).State
    } while (($state -eq 'Running' -or $info.LastRunTime -lt $since) -and (Get-Date) -lt $deadline)

    if ($state -ne 'Running' -and $info.LastRunTime -ge $since -and $info.LastTaskResult -eq 0) {
        return @{ Status = 'Completed'; Message = "Registered; its first request worked ($url)" }
    }
    $result = if ($state -eq 'Running') { 'still running after 2 minutes' }
              elseif ($info.LastRunTime -lt $since) { 'it did not run within 2 minutes' }
              else { "Last Run Result $($info.LastTaskResult)" }
    Write-Warning ("The keep-alive task's first request didn't work ($result). Until it does, a recycle can leave the API down until someone opens the site. " +
        "Check from this server: Invoke-WebRequest -Uri '$url' -UseBasicParsing -UseDefaultCredentials. " +
        'A 401 usually means Windows refused the sign-in to this server''s own host name (the loopback check, or no HTTP SPN for the host name); ' +
        'a certificate error means this server doesn''t trust the site''s certificate. See Deploy/README.md, "Keeping the API loaded".')
    return @{ Status = 'Completed'; Message = "Registered, but its first request didn't work ($result) -- see the warning above" }
}

Export-ModuleMember -Function Get-BlueTrackPreloadBlocker, Register-BlueTrackKeepAliveTask, Restart-BlueTrackSite,New-BlueTrackAppPool, New-BlueTrackCertificateBinding, New-BlueTrackSite, Set-BlueTrackSiteWebConfig, Restart-BlueTrackAppPool, Get-BlueTrackAppPoolSqlLogin, Test-BlueTrackSqlServerIsLocal, Restart-BlueTrackIisService
