#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Checklist before the night test, for a machine on which Zentriq is already installed. It only reads.

.DESCRIPTION
  Writes survey.md and survey.json to C:\ZentriqSurvey and changes nothing else. The reports contain the computer name, addresses and
  versions, but no passwords, no keys and no data of the inventory. survey.json also marks this machine as the original:
  Clear-Copy.ps1 refuses to run on it.
#>
param([string] $To = 'C:\ZentriqSurvey')
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$rows = New-Object Collections.ArrayList
function Line([string] $Area, [string] $What, [string] $Value, [string] $State = 'info') {
    [void]$rows.Add([pscustomobject]@{ Area = $Area; What = $What; Value = ($Value -replace '[\r\n|]+', ' ').Trim(); State = $State })
    Write-Host ("{0,-9} {1}: {2}" -f $State.ToUpper(), $What, $Value)
}
function State($Ok) { if ($Ok) { 'ok' } else { 'look' } }
function Try-Read([string] $Area, [string] $What, [scriptblock] $Do) { try { & $Do } catch { Line $Area $What "could not be read: $($_.Exception.Message)" 'look' } }

$os = Get-CimInstance Win32_OperatingSystem; $pc = Get-CimInstance Win32_ComputerSystem; $uuid = (Get-CimInstance Win32_ComputerSystemProduct).UUID
$reg = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'

# 1 Windows
Line 'Windows' 'Edition' $os.Caption (State ($os.Caption -match 'Server (2022|2025)'))
Line 'Windows' 'Version and build' "$($os.Version), $($reg.CurrentBuildNumber).$($reg.UBR)" (State ([int]$reg.CurrentBuildNumber -ge 14393))
Line 'Windows' 'Computer' "$($pc.Name), $(if ($pc.PartOfDomain) { "domain $($pc.Domain)" } else { 'no domain' })"
Line 'Windows' 'Machine' "$($pc.Manufacturer) $($pc.Model), ID $uuid" (State ("$($pc.Manufacturer) $($pc.Model)" -match 'Virtual|VMware|innotek|QEMU|KVM|Xen'))
Try-Read 'Windows' 'Activation' {
    $l = Get-CimInstance SoftwareLicensingProduct -Filter "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL" | Select-Object -First 1
    $name = @{ 0 = 'not licensed'; 1 = 'activated'; 2 = 'first grace period'; 3 = 'second grace period'; 4 = 'not genuine'; 5 = 'notification'; 6 = 'extended grace period' }[[int]$l.LicenseStatus]
    $days = [math]::Floor($l.GracePeriodRemaining / 1440)
    Line 'Windows' 'Activation' "$name$(if ($l.GracePeriodRemaining) { ", $days days left" })$(if ($os.Caption -match 'Evaluation') { '. Evaluation: when it has expired, Windows shuts down every hour' })" (State ($l.LicenseStatus -eq 1 -and (-not $l.GracePeriodRemaining -or $days -ge 14)))
}
Line 'Windows' 'Running since' $os.LastBootUpTime.ToString('yyyy-MM-dd HH:mm')
$pending = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
Line 'Windows' 'Restart needed by updates' $(if ($pending) { 'yes: restart before the snapshot' } else { 'no' }) (State (-not $pending))
Line 'Windows' 'Date and time zone' "$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')), $((Get-TimeZone).Id). Compare with your watch"

# 2 Memory and disk
Line 'Hardware' 'Memory' "$([math]::Round($pc.TotalPhysicalMemory / 1GB, 1)) GB, free $([math]::Round($os.FreePhysicalMemory / 1MB, 1)) GB" (State ($pc.TotalPhysicalMemory -gt 7.5GB))
Line 'Hardware' 'Processors' $pc.NumberOfLogicalProcessors (State ($pc.NumberOfLogicalProcessors -ge 2))
foreach ($d in Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3') { Line 'Hardware' "Disk $($d.DeviceID)" "$([math]::Round($d.Size / 1GB)) GB, free $([math]::Round($d.FreeSpace / 1GB)) GB" (State ($d.DeviceID -ne 'C:' -or $d.FreeSpace -gt 15GB)) }

# 3 Zentriq and its database
$z = Get-ItemProperty 'HKLM:\SOFTWARE\Zentriq\Console' -ErrorAction SilentlyContinue
$data = Join-Path $env:ProgramData 'Zentriq'; if ($z -and $z.DataDirectory) { $data = $z.DataDirectory.TrimEnd('\') }
$schema = 0; $backups = @()
if (-not $z) { Line 'Zentriq' 'Installation' 'no Zentriq server found in the registry' 'look' }
else {
    Line 'Zentriq' 'Version' "$($z.Version), sections $($z.Sections)" 'ok'
    Line 'Zentriq' 'Folders' "program $($z.InstallDirectory), data $data"
    Try-Read 'Zentriq' 'State' {
        $ctl = Join-Path $z.InstallDirectory 'tools\zentriqctl.exe'
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; $out = @(& $ctl status 2>&1 | ForEach-Object { [string]$_ }); $ErrorActionPreference = $old
        foreach ($l in $out) {
            if ($l -match '^(OK|FAIL)\s+(.+?)\s{2,}(.*)$') { $ok = $Matches[1] -eq 'OK'; $n = $Matches[2]; $v = $Matches[3]; if ($n -eq 'configuration') { continue }
                if ($n -eq 'database schema' -and $v -match 'version (\d+)') { $script:schema = [int]$Matches[1] }
                Line 'Zentriq' $n $v (State $ok) }
        }
    }
    Try-Read 'Database' 'Settings' {
        $c = [IO.File]::ReadAllText("$data\Config\zentriq.json") | ConvertFrom-Json
        $pg = @(Get-ItemProperty 'HKLM:\SOFTWARE\PostgreSQL\Installations\*' -ErrorAction SilentlyContinue)
        foreach ($i in $pg) {
            $dir = $i.'Data Directory'; $size = '?'; if (Test-Path $dir) { $size = [math]::Round((Get-ChildItem $dir -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum / 1MB) }
            Line 'Database' 'PostgreSQL' "$($i.Version), service $($i.'Service ID'), data $dir, $size MB"
        }
        if (-not $pg) { Line 'Database' 'PostgreSQL' 'not installed on this machine: the database is on another server' 'look' }
    }
    $backups = @(Get-ChildItem "$data\Backups" -Filter *.zbak -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
    if ($backups) { Line 'Database' 'Newest backup on this server' "$($backups[0].Name), $([math]::Round($backups[0].Length / 1MB)) MB, $($backups[0].LastWriteTime.ToString('yyyy-MM-dd HH:mm')); $($backups.Count) in all" (State ($backups[0].LastWriteTime -gt (Get-Date).AddDays(-2))) }
    else { Line 'Database' 'Newest backup on this server' 'none' 'look' }
}

# 4 Services
foreach ($s in Get-CimInstance Win32_Service | Where-Object { $_.Name -match '^Zentriq|^postgresql|^VBoxService$|^VMTools$|^MeshAgent|Zentriq' } | Sort-Object Name) {
    $since = ''; if ($s.ProcessId) { $p = Get-Process -Id $s.ProcessId -ErrorAction SilentlyContinue; if ($p) { $since = ", since $($p.StartTime.ToString('yyyy-MM-dd HH:mm')), $([math]::Round($p.PrivateMemorySize64 / 1MB)) MB, $($p.HandleCount) handles" } }
    Line 'Services' $s.Name "$($s.State), start $($s.StartMode)$since" (State ($s.State -eq 'Running' -or $s.StartMode -ne 'Auto'))
}
$agent = [bool](Get-Service ZentriqAgent -ErrorAction SilentlyContinue)
Line 'Services' 'Zentriq Agent on this machine' $(if ($agent) { 'yes: on the copy it must be removed with an uninstall code first' } else { 'no' }) (State (-not $agent))
Try-Read 'Services' 'Unexpected service ends, 7 days' {
    $e = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7031, 7034; StartTime = (Get-Date).AddDays(-7) } -ErrorAction SilentlyContinue | Where-Object { $_.Message -match 'Zentriq|postgresql' })
    Line 'Services' 'Unexpected service ends, 7 days' $e.Count (State ($e.Count -eq 0))
}

# 5 Power, network
Try-Read 'Power' 'Sleep in this machine' {
    $q = (& powercfg.exe /query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE) -join ' '; $hex = @([regex]::Matches($q, '0x[0-9a-f]{8}') | ForEach-Object Value)
    $sec = if ($hex.Count -ge 2) { [Convert]::ToInt32($hex[-2], 16) } else { -1 }
    Line 'Power' 'Sleep in this machine' $(if ($sec -eq 0) { 'never' } elseif ($sec -gt 0) { "after $($sec / 60) minutes" } else { 'unknown' }) (State ($sec -eq 0))
}
Line 'Power' 'The host computer' 'cannot be seen from here. Check by hand: sleep never, updates paused' 'look'
foreach ($n in Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=TRUE') { Line 'Network' $n.Description (($n.IPAddress | Where-Object { $_ -notmatch ':' }) -join ', ') }

# 6 Fits the test build?
if ($z) {
    $v = [version]$z.Version
    Line 'Test build' 'Version' "installed $v, test build 1.1.1.65001" (State ($v -lt [version]'1.1.1.65001'))
    Line 'Test build' 'Database' "installed $schema, test build 64. An update would add $(64 - $schema) migration(s); it cannot be taken back without snapshot or backup" (State ($schema -gt 0 -and $schema -le 64))
}

New-Item -ItemType Directory -Force $To | Out-Null
$t = "# Survey before the night test`r`n`r`n$((Get-Date).ToString('yyyy-MM-dd HH:mm')), read only. *look* means: read this line before going on.`r`n"
foreach ($g in $rows | Group-Object Area) { $t += "`r`n## $($g.Name)`r`n`r`n| | | |`r`n| --- | --- | --- |`r`n"; foreach ($r in $g.Group) { $t += "| $($r.What) | $($r.Value) | $(if ($r.State -eq 'look') { '**look**' } else { $r.State }) |`r`n" } }
[IO.File]::WriteAllText("$To\survey.md", $t, $utf8)
[IO.File]::WriteAllText("$To\survey.json", ([pscustomobject]@{ original = $uuid; computer = $pc.Name; at = (Get-Date).ToString('o'); zentriq = $(if ($z) { $z.Version } else { '' }); schema = $schema; lines = $rows } | ConvertTo-Json -Depth 4), $utf8)
Write-Host "`r`nNothing was changed. Report: $To\survey.md. Lines to look at: $(@($rows | Where-Object State -eq 'look').Count)"
