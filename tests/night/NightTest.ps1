#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Night test of the daily asset snapshots on an installed Zentriq server (docs/modernization/phase3.1-night-test.md).

.DESCRIPTION
  Only for an empty virtual machine: it stops and kills services, restarts Windows and writes wrong data on purpose.
  It refuses a physical computer and a computer that already has Zentriq or PostgreSQL 17.

    check     Looks whether this machine is suitable. Changes nothing.
    install   Installs the test build, adds invented devices. With -Nights n it then runs by itself, as SYSTEM, also after restarts.
    run       One night in the foreground (used on the build machines, which cannot be restarted).
    drive     Used by the scheduled task.
    status    Shows how far the test is and what has failed.
    report    Writes the reports of all nights so far.

.EXAMPLE
  .\NightTest.ps1 install -Setup .\Zentriq-Setup-x64.exe -Nights 5
#>
param(
    [Parameter(Mandatory, Position = 0)] [ValidateSet('check', 'install', 'run', 'drive', 'status', 'report')] [string] $Command,
    [string] $Setup,
    [int] $Nights = 0,
    [int] $Night = 1,
    [ValidateSet('undisturbed', 'restart', 'dbstop', 'failing', 'late', 'missed', 'none', 'soak')] [string] $Scenario = 'undisturbed',
    [switch] $Rehearsal,                      # a time zone whose midnight is soon, so that nobody waits for the real one
    [int] $LateSeconds = 21600,
    [string] $Import, [string] $Export,       # folder with the database of the night before; folder for this one
    [string] $CopyTo                          # folder for copies of the reports, for example a shared folder
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
Add-Type -AssemblyName System.Security
$root = 'C:\ZentriqNightTest'
$marks = "$root\state"; $reports = "$root\reports"; $prints = "$root\prints"
$data = Join-Path $env:ProgramData 'Zentriq'
$base = 'https://localhost/api/v1'
$admin = 'night@test.invalid'
$utf8 = New-Object Text.UTF8Encoding $false
$script:night = $Night

# ---- small helpers ---------------------------------------------------------------------------------------------------------
function Now { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
function Stamp([long] $Epoch) { [DateTimeOffset]::FromUnixTimeSeconds($Epoch).ToOffset([TimeSpan]::FromMinutes(330)).ToString('yyyy-MM-dd HH:mm:ss') }
function Say([string] $Text) { $l = "$(Stamp (Now)) $Text"; Write-Host $l; [IO.File]::AppendAllText("$root\night.log", "$l`r`n", $utf8) }
function Get-Mark([string] $Name) { $f = "$marks\$Name"; if (Test-Path $f) { [IO.File]::ReadAllText($f) } else { $null } }
function Set-Mark([string] $Name, $Value = '1') { [IO.File]::WriteAllText("$marks\$Name", [string]$Value) }
# Passwords are made for the run and kept encrypted for this machine.
function Protect([string] $Name, [string] $Value) { [IO.File]::WriteAllBytes("$marks\$Name.bin", [Security.Cryptography.ProtectedData]::Protect($utf8.GetBytes($Value), $null, 'LocalMachine')) }
function Unprotect([string] $Name) { $utf8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$marks\$Name.bin"), $null, 'LocalMachine')) }
function New-Key { $b = New-Object byte[] 24; $r = [Security.Cryptography.RandomNumberGenerator]::Create(); $r.GetBytes($b); 'Zq-' + [Convert]::ToBase64String($b).Replace('+', 'x').Replace('/', 'y').Replace('=', '') + '-9a' }

function Check([string] $What, $Ok, [string] $Detail = '') {
    $r = if ($Ok) { 'passed' } else { 'FAILED' }
    $line = (@($script:night, (Stamp (Now)), $r, $What, $Detail) | ForEach-Object { ([string]$_) -replace '[\t\r\n|]+', ' ' }) -join "`t"
    [IO.File]::AppendAllText("$root\results.tsv", "$line`r`n", $utf8)
    Say ("{0,-7} {1}  {2}" -f $r, $What, $Detail)
}
function Note([string] $What, [string] $Detail) {
    [IO.File]::AppendAllText("$root\results.tsv", ((@($script:night, (Stamp (Now)), 'note', $What, ($Detail -replace '[\t\r\n|]+', ' ')) -join "`t") + "`r`n"), $utf8)
    Say "note    $What  $Detail"
}
# What this script breaks on purpose: errors in the logs during these times are expected.
function Add-Window([long] $From, [long] $To, [string] $Why) { [IO.File]::AppendAllText("$root\windows.tsv", "$From`t$To`t$Why`r`n", $utf8) }
function Wait-For([scriptblock] $Test, [int] $Seconds, [int] $Every = 3) {
    $end = (Now) + $Seconds
    do { try { if (& $Test) { return $true } } catch { }; Start-Sleep $Every } while ((Now) -lt $end)
    $false
}

# ---- database and API ------------------------------------------------------------------------------------------------------
function PgBin { $k = Get-ItemProperty 'HKLM:\SOFTWARE\PostgreSQL\Installations\*' | Where-Object { $_.Version -like '17*' } | Select-Object -First 1; Join-Path $k.'Base Directory' 'bin' }
function PgService { (Get-Service 'postgresql-x64-17').Name }
function Invoke-Pg([string] $Exe, [string[]] $Arguments) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $env:PGPASSWORD = Unprotect 'db'; $env:PGCLIENTENCODING = 'UTF8'; $env:PGOPTIONS = '-c search_path=zentriq,public -c client_min_messages=warning -c timezone=UTC'
    try { $out = & (Join-Path (PgBin) $Exe) -h 127.0.0.1 -U zq_night @Arguments 2>&1; $code = $LASTEXITCODE }
    finally { $env:PGPASSWORD = $null; $env:PGOPTIONS = $null; $ErrorActionPreference = $old }
    $text = (@($out) | ForEach-Object { [string]$_ }) -join "`n"
    if ($code -ne 0) { throw "$Exe`: $text" }
    $text.Trim()
}
function Sql([string] $Text, [string] $Db = 'zentriq') {
    $f = [IO.Path]::GetTempFileName(); [IO.File]::WriteAllText($f, $Text, $utf8)
    try { Invoke-Pg 'psql.exe' @('-X', '-At', '-q', '-v', 'ON_ERROR_STOP=1', '-d', $Db, '-f', $f) } finally { Remove-Item $f -Force }
}
# What the database answers when somebody tries this. Empty when it was allowed.
function Refusal([string] $Role, [string] $Text) { try { Sql "BEGIN; SET LOCAL ROLE $Role; $Text; ROLLBACK;" | Out-Null; '' } catch { ($_.Exception.Message -split "`n" | Where-Object { $_ -match 'ERROR' } | Select-Object -First 1) -replace '^.*ERROR:\s*', '' } }

function Call([string] $Method, [string] $Path, $Body = $null, [bool] $Again = $true) {
    $in = [IO.Path]::GetTempFileName(); $out = [IO.Path]::GetTempFileName()
    try {
        $a = @('-s', '--ssl-no-revoke', '--max-time', '60', '-b', "$root\jar", '-c', "$root\jar", '-o', $out, '-w', '%{http_code}', '-X', $Method, '-H', 'X-Zentriq-Request: 1')
        if ($null -ne $Body) { [IO.File]::WriteAllText($in, ($Body | ConvertTo-Json -Depth 6), $utf8); $a += @('-H', 'Content-Type: application/json', '--data-binary', "@$in") }
        $code = [int](& curl.exe @a "$base$Path")
        $text = [IO.File]::ReadAllText($out, $utf8)
    } finally { Remove-Item $in, $out -Force -ErrorAction SilentlyContinue }
    if ($code -eq 401 -and $Again) {
        $l = Call POST '/auth/login' @{ email = $admin; password = (Unprotect 'admin') } $false
        if ($l.Code -ne 200) { throw "Sign-in: $($l.Code) $($l.Text)" }
        return Call $Method $Path $Body $false
    }
    $json = $null; if ($text -match '^\s*[\{\[]') { $json = $text | ConvertFrom-Json }
    [pscustomobject]@{ Code = $code; Json = $json; Text = $text }
}
function Wait-Api([int] $Seconds = 240) { Wait-For { (& curl.exe -s --ssl-no-revoke -o NUL -w '%{http_code}' 'https://localhost/health/ready') -eq '200' } $Seconds }
function ServiceProcess([string] $Name) { [int](Get-CimInstance Win32_Service -Filter "Name='$Name'").ProcessId }
function Boot { [DateTimeOffset]::new((Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime(), [TimeSpan]::Zero).ToUnixTimeSeconds() }

# ---- installation ----------------------------------------------------------------------------------------------------------
function Test-Machine {
    $c = Get-CimInstance Win32_ComputerSystem; $o = Get-CimInstance Win32_OperatingSystem; $free = [math]::Round((Get-PSDrive C).Free / 1GB)
    $bad = 0
    $say = { param($ok, $what, $value) Write-Host ("{0,-8} {1}: {2}" -f $(if ($ok) { 'OK' } else { 'PROBLEM' }), $what, $value); if (-not $ok) { Set-Variable bad 1 -Scope 1 } }
    try { Assert-EmptyVirtualMachine; & $say $true 'Empty virtual machine' "$($c.Manufacturer) $($c.Model)" } catch { & $say $false 'Empty virtual machine' $_.Exception.Message }
    & $say ($o.Caption -match 'Server (2022|2025)') 'Windows Server 2022 or 2025' $o.Caption
    & $say ($c.TotalPhysicalMemory -gt 7.5GB) 'Memory, 8 GB' "$([math]::Round($c.TotalPhysicalMemory / 1GB, 1)) GB"
    & $say ($c.NumberOfLogicalProcessors -ge 2) 'Processors, 2 or more' $c.NumberOfLogicalProcessors
    & $say ($free -ge 15) 'Free space on C:, 15 GB or more' "$free GB"
    & $say ((Get-Command curl.exe -ErrorAction SilentlyContinue) -ne $null) 'curl.exe' 'part of Windows'
    $t = (Get-Date).ToUniversalTime().AddMinutes(330); Write-Host "         Time in India according to this machine: $($t.ToString('yyyy-MM-dd HH:mm')). Compare it with your watch."
    if ($bad) { Write-Host 'Not ready.'; exit 1 } else { Write-Host 'Ready for the installation.' }
}

function Assert-EmptyVirtualMachine {
    $c = Get-CimInstance Win32_ComputerSystem
    if ("$($c.Manufacturer) $($c.Model)" -notmatch 'Virtual|VMware|QEMU|KVM|Xen|Parallels|innotek|Standard PC') { throw "This is not a virtual machine ($($c.Manufacturer) $($c.Model)). The night test kills services and restarts Windows; it runs only on an empty virtual machine." }
    if ((Test-Path $data) -or (Get-Service 'Zentriq*' -ErrorAction SilentlyContinue)) { throw 'Zentriq is already on this machine. The night test needs an empty virtual machine.' }
    if (Get-Service 'postgresql-x64-17' -ErrorAction SilentlyContinue) { throw 'PostgreSQL 17 is already on this machine. The night test needs an empty virtual machine.' }
    if (Test-Path $root) { throw "$root exists already. Go back to the clean state of the virtual machine first." }
}

function Install {
    if (-not $Setup) { throw 'Name the installer with -Setup.' }
    $Setup = (Resolve-Path $Setup).Path
    Assert-EmptyVirtualMachine
    New-Item -ItemType Directory -Force $root, $marks, $reports, $prints | Out-Null
    & icacls.exe $root /inheritance:r /grant '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    Say "Machine: $((Get-CimInstance Win32_OperatingSystem).Caption), $([math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)) GB"
    Say "Installer: $((Get-FileHash $Setup -Algorithm SHA256).Hash), file version $((Get-Item $Setup).VersionInfo.FileVersion)"
    # Only Windows is set to India. Zentriq has to find out the reporting time zone by itself.
    & tzutil.exe /s 'India Standard Time'
    if ($Nights) {   # Windows must restart only when the test asks for it
        $k = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU'; New-Item $k -Force | Out-Null; Set-ItemProperty $k NoAutoUpdate 1 -Type DWord
    }
    & powercfg.exe /change standby-timeout-ac 0; & powercfg.exe /change hibernate-timeout-ac 0
    Protect 'admin' (New-Key); Protect 'db' (New-Key)

    $answers = "$root\answers.json"
    @{ postgres = @{ mode = 'bundled'; port = 5432; dataDir = 'C:\ZentriqNightData\postgresql' }; https = @{ port = 443; hostName = 'localhost' }
       admin = @{ organization = 'Night Test'; email = $admin; displayName = 'Night Test'; password = (Unprotect 'admin') } } | ConvertTo-Json -Depth 4 | ForEach-Object { [IO.File]::WriteAllText($answers, $_, $utf8) }
    try {
        $p = Start-Process $Setup -ArgumentList "ZQ_ANSWERFILE=`"$answers`"", 'ZQ_SECTIONS=all', '/quiet', '/norestart', '/log', "`"$root\setup.log`"" -Wait -PassThru
    } finally { Remove-Item $answers -Force }
    if ($p.ExitCode -notin 0, 3010) { throw "The installer ended with $($p.ExitCode), see $root\setup.log" }
    if (-not (Wait-Api)) { throw 'The API does not answer.' }
    Check 'Test build installed, API answers' ((Call GET '/setup/status' $null $false).Json.initialized) "file version $((Get-Item $Setup).VersionInfo.FileVersion)"
    Add-TestLogin
    Check 'Reporting time zone found by the Worker itself' (Wait-For { (Sql 'SELECT zentriq.reporting_time_zone()') -eq 'Asia/Kolkata' } 120) (Sql 'SELECT zentriq.reporting_time_zone()')
    Check 'Database version' ((Sql 'SELECT max(version) FROM zentriq.schema_migrations') -eq '64') (Sql 'SELECT max(version) FROM zentriq.schema_migrations')
}

# A database login of its own for the checks. PostgreSQL accepts this machine without password for the seconds in which it is made.
function Add-TestLogin {
    $hba = 'C:\ZentriqNightData\postgresql\pg_hba.conf'; $before = [IO.File]::ReadAllText($hba)
    $ctl = Join-Path (PgBin) 'pg_ctl.exe'
    [IO.File]::WriteAllText($hba, "host all postgres 127.0.0.1/32 trust`r`n$before", $utf8)
    try {
        & $ctl reload -D 'C:\ZentriqNightData\postgresql' | Out-Null; Start-Sleep 2
        $f = "$root\login.sql"; [IO.File]::WriteAllText($f, "SET password_encryption = 'scram-sha-256'; CREATE ROLE zq_night SUPERUSER LOGIN PASSWORD '$(Unprotect 'db')';", $utf8)
        & (Join-Path (PgBin) 'psql.exe') -X -q -w -v ON_ERROR_STOP=1 -h 127.0.0.1 -U postgres -d postgres -f $f
        if ($LASTEXITCODE -ne 0) { throw 'The database login for the checks could not be made.' }
    } finally {
        Remove-Item "$root\login.sql" -Force -ErrorAction SilentlyContinue
        [IO.File]::WriteAllText($hba, $before, $utf8); & $ctl reload -D 'C:\ZentriqNightData\postgresql' | Out-Null
    }
}

function Add-InventedDevices {
    Sql @'
SET search_path = zentriq, public;
INSERT INTO locations (name) VALUES ('Test North'), ('Test South');
INSERT INTO departments (name) VALUES ('Test Office'), ('Test Works');
INSERT INTO assets (hostname, category, source, os_family, location_id, department_id, last_seen_at)
SELECT 'NIGHT-' || lpad(i::text, 2, '0'), CASE WHEN i % 6 = 0 THEN 'server' ELSE 'endpoint' END, 'manual', CASE WHEN i % 4 = 0 THEN 'linux' ELSE 'windows' END,
       (SELECT id FROM locations WHERE name = CASE WHEN i % 2 = 0 THEN 'Test North' ELSE 'Test South' END), (SELECT id FROM departments WHERE name = CASE WHEN i % 3 = 0 THEN 'Test Office' ELSE 'Test Works' END), now()
  FROM generate_series(1, 10) i;
'@ | Out-Null
    Note 'Invented devices' "$(Sql "SELECT count(*) FROM zentriq.assets WHERE status = 'active'") active"
}

# The database of the night before on a fresh machine. The administrator gets the password of this installation.
function Import-Database([string] $Folder) {
    Stop-Service ZentriqApi, ZentriqWorker -Force
    $hash = Sql "SELECT password_hash FROM zentriq.users WHERE email = '$admin'"
    Sql 'DROP DATABASE zentriq WITH (FORCE)' 'postgres' | Out-Null
    Sql 'CREATE DATABASE zentriq OWNER zentriq_owner' 'postgres' | Out-Null
    Invoke-Pg 'pg_restore.exe' @('-d', 'zentriq', '--exit-on-error', "$Folder\zentriq.dump") | Out-Null
    Sql "UPDATE zentriq.users SET password_hash = '$($hash -replace "'", "''")' WHERE email = '$admin'" | Out-Null
    Copy-Item "$Folder\prints\*" $prints -Force
    if (Test-Path "$Folder\results.tsv") { Copy-Item "$Folder\results.tsv" "$root\results-before.tsv" }
    Start-Service ZentriqApi, ZentriqWorker
    [void](Wait-Api)
    Check 'Database of the night before taken over' ((Call GET '/asset-snapshots/status').Code -eq 200) "$(@(Get-ChildItem $prints).Count) recorded date(s)"
    Test-Unchanged
}

# ---- the plan of a night ---------------------------------------------------------------------------------------------------
# Midnight of the night in the reporting time zone, and the date that ends there.
function Set-Night {
    $z = 'zentriq.reporting_time_zone()'
    Set-Mark 'midnight' (Sql "SELECT extract(epoch FROM ((now() AT TIME ZONE $z)::date + 1)::timestamp AT TIME ZONE $z)::bigint")
    Set-Mark 'day' (Sql "SELECT (now() AT TIME ZONE $z)::date")
}
# Rehearsal: the next full hour becomes midnight. For the missed date, midnight was 13 hours ago.
function Set-RehearsalZone {
    Stop-Service ZentriqWorker -Force
    $hour = if ($Scenario -eq 'missed') { 13 } else { 23 }
    $o = ($hour - [DateTime]::UtcNow.Hour + 36) % 24 - 12
    $zone = if ($o -eq 0) { 'UTC' } elseif ($o -gt 0) { "Etc/GMT-$o" } else { "Etc/GMT+$(-$o)" }
    $first = if ($Scenario -eq 'missed') { 1 } else { 0 }
    Sql "UPDATE zentriq.system_settings SET value = to_jsonb('$zone'::text) WHERE key = 'reporting.time_zone'; UPDATE zentriq.system_settings SET value = to_jsonb(((now() AT TIME ZONE '$zone')::date - $first)::text) WHERE key = 'snapshots.first_day'" | Out-Null
    Sql "UPDATE zentriq.schema_migrations SET applied_at = now() - interval '3 days' WHERE version = 62" | Out-Null   # as if the update had been days ago: movements are known
    if ($Scenario -ne 'missed') { Start-Service ZentriqWorker }
    Note 'Rehearsal' "midnight of $zone instead of the real one"
}

function Steps([string] $Kind, [bool] $LastNight) {
    $s = New-Object Collections.ArrayList
    $add = { param($at, $name, $do) [void]$s.Add([pscustomobject]@{ At = $at; Name = $name; Do = $do }) }
    if ($Kind -notin 'none', 'soak') { & $add -1800 'movements' { Invoke-Movements } }
    switch ($Kind) {
        'undisturbed' { & $add 120 'recorded' { Test-Recorded 600 1 'ORIGINAL' } }
        'restart' {
            & $add -60 'restart' { Add-Window ((Now) - 5) ((Now) + 900) 'Windows restarted'; Set-Mark 'restart-asked' (Now); [IO.File]::AppendAllText("$root\restarts.tsv", "$(Now)`r`n"); Say 'Restarting Windows over midnight'; & shutdown.exe /r /t 0 /f; Start-Sleep 600 }
            & $add 90 'started' { Test-Started }
            & $add 120 'recorded' { Test-Recorded 900 1 'ORIGINAL' }
        }
        'dbstop' {
            & $add -120 'dbstop' { Add-Window ((Now) - 5) ((Now) + 900) 'Database service stopped'; Stop-Service (PgService) -Force; Say 'Database, API and Worker stopped over midnight' }
            & $add 90 'dbstart' { Start-Service (PgService); Start-Service ZentriqApi, ZentriqWorker; Check 'Services started again' (Wait-Api) }
            & $add 120 'recorded' { Test-Recorded 900 1 'ORIGINAL' }
        }
        'failing' {
            & $add -300 'fail on' { Set-Fault "RAISE EXCEPTION 'night test: disk full'" }
            & $add 360 'fail off' { Test-Failing }
            & $add 380 'kill' { Stop-WhileWriting }
            & $add 400 'recorded' { Test-Recorded 900 5 'ORIGINAL' }
        }
        'late' {
            & $add -600 'stop' { Stop-Service ZentriqWorker -Force; Say 'Worker stopped' }
            & $add $LateSeconds 'start' { Check 'Nothing recorded while the Worker was off' ((Sql "SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day = '$(Get-Mark 'day')'") -eq '0'); Start-Service ZentriqWorker }
            & $add ($LateSeconds + 30) 'recorded' { Test-Recorded 600 1 'ORIGINAL' $LateSeconds }
        }
        'missed' {
            & $add -600 'stop' { Stop-Service ZentriqWorker -Force; Say 'Worker stopped' }
            & $add 43800 'start' { Start-Service ZentriqWorker }
            & $add 43830 'missed' { Test-Missed }
        }
    }
    $after = switch ($Kind) { 'late' { $LateSeconds + 700 } 'missed' { 44400 } 'failing' { 1500 } default { 1100 } }
    if ($Kind -notin 'none', 'soak') {
        & $add $after 'recovery' { Test-ServiceRecovery }
        & $add ($after + 60) 'duplicates' { Test-Duplicates }
        & $add ($after + 120) 'protection' { Test-Protection }
        & $add ($after + 180) 'retention' { Test-Retention }
    }
    if ($script:unattended -and -not $Rehearsal -and $Kind -eq 'undisturbed') {
        & $add 43200 'daytime restart' { Add-Window ((Now) - 5) ((Now) + 900) 'Windows restarted'; Set-Mark 'restart-asked' (Now); [IO.File]::AppendAllText("$root\restarts.tsv", "$(Now)`r`n"); & shutdown.exe /r /t 0 /f; Start-Sleep 600 }
        & $add 43300 'started' { Test-Started }
    }
    if ($Kind -eq 'none') { $after = -999999 } elseif ($Kind -eq 'soak') { $after = 17400 }
    $close = [math]::Max($after + 300, $(if ($script:unattended -and -not $Rehearsal) { 46800 } else { -999999 }))
    & $add $close 'close' { Close-Night }
    $s
}

# ---- what happens in a night -----------------------------------------------------------------------------------------------
# One device more, one retired, and from the second time on one brought back: the snapshot has to show exactly this.
function Invoke-Movements {
    if ((Now) -ge [long](Get-Mark 'midnight')) { Note 'Device changes' 'not made, midnight is over'; return }
    $n = 'NIGHT-N' + (Get-Mark 'day').Replace('-', '')
    $a = Call POST '/assets' @{ hostname = $n; category = 'endpoint'; osFamily = 'windows' }
    $old = Sql "SELECT id FROM zentriq.assets WHERE status = 'active' AND hostname ~ '^NIGHT-[0-9]+$' ORDER BY hostname DESC LIMIT 1"
    $back = Sql "SELECT id FROM zentriq.assets WHERE status = 'retired' AND hostname ~ '^NIGHT-[0-9]+$' AND retired_at < now() - interval '1 hour' ORDER BY hostname LIMIT 1"
    $r = Call POST "/lifecycle/assets/$old/stage" @{ stage = 'retired'; reason = 'Night test' }
    $b = 0; if ($back) { $b = (Call POST "/lifecycle/assets/$back/stage" @{ stage = 'in_use'; reason = 'Night test, needed again' }).Code }
    # In a rehearsal all devices are from the same date: a device that came and went on one date is no movement.
    Set-Mark 'moves' $(if ($Rehearsal) { '10 0 0 0' } else { "1 $([int]($b -eq 200)) 1 0" })
    Check 'Device changes before midnight: one new, one retired, one back' ($a.Code -in 200, 201 -and $r.Code -eq 200 -and $b -in 0, 200) "new $($a.Code), retired $($r.Code), back $b"
}

function Run-Of([string] $Day, [string] $Columns) { Sql "SELECT concat_ws(' ', $Columns) FROM zentriq.asset_snapshot_runs r WHERE day = '$Day'" }

function Test-Recorded([int] $Seconds, [int] $Attempts, [string] $Class, [int] $Late = 0) {
    $day = Get-Mark 'day'; $m = [long](Get-Mark 'midnight')
    $ok = Wait-For { (Run-Of $day 'status') -eq 'completed' } $Seconds
    Check "Date $day recorded" $ok (Run-Of $day "status, last_error")
    if (-not $ok) { return }
    $got = Run-Of $day "classification, attempts, time_zone, extract(epoch FROM period_end)::bigint"
    Check 'Original or recovered, attempts, time zone, end of the date' ($got -eq "$Class $Attempts $(Sql 'SELECT zentriq.reporting_time_zone()') $m") $got
    $after = [long](Run-Of $day 'extract(epoch FROM taken_at)::bigint') - $m
    Set-Mark 'taken' $after
    $from = 120; $to = 1800; if ($Late) { $from = $Late; $to = $Late + 600 } elseif ($Attempts -eq 1) { $to = 900 }
    Check 'Time of the recording' ($after -ge $from -and $after -le $to) "$after s after midnight"
    Check 'Recorded once: one job, succeeded' ((Sql "SELECT count(*) || ' ' || min(status) FROM zentriq.jobs WHERE job_type = 'assets.snapshot' AND payload ->> 'day' = '$day'") -eq '1 succeeded')
    $f = Call GET "/asset-snapshots/runs/$day"
    Check 'The API shows it' ($f.Code -eq 200 -and $f.Json.run.status -eq 'completed')
    if ($f.Code -ne 200) { return }
    $x = $f.Json.figures
    $now = Sql "SELECT count(*) FILTER (WHERE status = 'active') || ' ' || count(*) FILTER (WHERE status = 'retired') FROM zentriq.assets"
    Check 'Active and retired devices as in the inventory' ("$($x.activeAssets) $($x.retiredPopulation)" -eq $now) "snapshot $($x.activeAssets) $($x.retiredPopulation), inventory $now"
    if ($f.Json.run.movementsKnown) { $mv = Get-Mark 'moves'; $g = "$($x.newAssets) $($x.reactivatedAssets) $($x.retiredAssets) $($x.removedAssets)"; if ($mv) { Check 'New, back, retired, removed as made' ($g -eq $mv) "snapshot $g, made $mv" } }
    else { Check 'First date: movements are not known, and not shown as zero' ($null -eq $x.newAssets -and $null -eq $x.retiredAssets) }
    # With internet access the CVE data is loaded and evaluated after some minutes. Until then the number is not known, and must not be 0.
    $known = (Run-Of $day 'vuln_checked_at IS NOT NULL') -in 't', 'true'
    Check 'Findings: not known without an evaluation, a number after it' ($known -eq ($null -ne $x.openFindings)) "evaluated: $known, findings: $(if ($null -eq $x.openFindings) { 'not known' } else { $x.openFindings })"
    Save-Print $day
}

function Get-Print([string] $Day) { Sql "SELECT md5((SELECT r::text FROM zentriq.asset_snapshot_runs r WHERE day = '$Day') || (SELECT string_agg(s::text, E'\n' ORDER BY s::text) FROM zentriq.asset_daily_snapshots s WHERE day = '$Day'))" }
function Save-Print([string] $Day) { [IO.File]::WriteAllText("$prints\$Day", (Get-Print $Day)) }
function Test-Unchanged {
    $all = @(Get-ChildItem $prints); $bad = @($all | Where-Object { (Get-Print $_.Name) -ne [IO.File]::ReadAllText($_.FullName) } | ForEach-Object Name)
    Check 'All recorded dates are unchanged' ($bad.Count -eq 0) "$($all.Count) compared$(if ($bad) { ', changed: ' + ($bad -join ', ') })"
    Check 'Dates follow each other without gap or overlap' ((Sql "SELECT count(*) FROM zentriq.asset_snapshot_runs a JOIN zentriq.asset_snapshot_runs b ON b.day = a.day + 1 WHERE b.period_start <> a.period_end") -eq '0')
}

function Set-Fault([string] $Body) {
    Sql "DROP TRIGGER IF EXISTS z_night ON zentriq.asset_daily_snapshots; CREATE OR REPLACE FUNCTION zentriq.z_night() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN $($Body -replace "'", "''"); RETURN NULL; END'; GRANT EXECUTE ON FUNCTION zentriq.z_night() TO zentriq_app; CREATE TRIGGER z_night AFTER INSERT ON zentriq.asset_daily_snapshots FOR EACH STATEMENT EXECUTE FUNCTION zentriq.z_night()" | Out-Null
}
function Clear-Fault { Sql 'DROP TRIGGER IF EXISTS z_night ON zentriq.asset_daily_snapshots; DROP FUNCTION IF EXISTS zentriq.z_night()' | Out-Null }

function Test-Failing {
    $m = [long](Get-Mark 'midnight'); Add-Window $m ((Now) + 1500) 'Recording made to fail, Worker killed while writing'
    $got = Run-Of (Get-Mark 'day') 'status, attempts, last_error'
    Check 'Three attempts failed and are noted, no figures' ($got -eq 'failed 3 night test: disk full' -and (Sql "SELECT count(*) FROM zentriq.asset_daily_snapshots WHERE day = '$(Get-Mark 'day')'") -eq '0') $got
    Set-Fault 'PERFORM pg_sleep(90)'
}
function Stop-WhileWriting {
    $seen = Wait-For { [int](Sql "SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND usename = 'zentriq_app'") -gt 0 } 700 1
    $old = ServiceProcess 'ZentriqWorker'
    if ($seen -and $old) { Stop-Process -Id $old -Force }
    Sql "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND usename = 'zentriq_app'" | Out-Null
    Check 'Worker killed while it was writing' ($seen -and $old) "process $old"
    Check 'Nothing half-finished stays' ((Sql "SELECT count(*) FROM zentriq.asset_daily_snapshots WHERE day = '$(Get-Mark 'day')'") -eq '0') (Run-Of (Get-Mark 'day') 'status, attempts')
    Clear-Fault
    Check 'Windows starts the Worker again' (Wait-For { $p = ServiceProcess 'ZentriqWorker'; $p -and $p -ne $old } 120) "process $(ServiceProcess 'ZentriqWorker')"
}

function Test-Started {
    $asked = [long](Get-Mark 'restart-asked')
    Check 'Windows was restarted' ((Boot) -ge $asked) "asked $(Stamp $asked), started $(Stamp (Boot))"
    $ok = Wait-For { @(Get-Service (PgService), ZentriqApi, ZentriqWorker | Where-Object Status -ne 'Running').Count -eq 0 } 600
    Check 'Database, API and Worker started by themselves' ($ok -and (Wait-Api)) "$((Now) - (Boot)) s after the start of Windows"
}

function Test-ServiceRecovery {
    Add-Window ((Now) - 5) ((Now) + 300) 'Worker and API killed'
    # In the long test the API is killed in the first night only, so that its handles and memory can be watched for days.
    foreach ($n in $(if ($script:unattended -and $script:night -gt 1) { , 'ZentriqWorker' } else { 'ZentriqWorker', 'ZentriqApi' })) {
        $old = ServiceProcess $n; if ($old) { Stop-Process -Id $old -Force }
        $t = Now; $ok = Wait-For { $p = ServiceProcess $n; $p -and $p -ne $old } 180 1
        Check "$n killed: Windows starts it again" ($old -and $ok) "$((Now) - $t) s"
    }
    Check 'The API answers again' (Wait-Api)
}

function Test-Duplicates {
    $before = Sql "SELECT count(*) || ' ' || sum(attempts) FROM zentriq.asset_snapshot_runs"
    $r = Call POST '/asset-snapshots/run'
    Check 'Start by hand: nothing to do' ($r.Code -eq 202 -and @($r.Json.items).Count -eq 0) "$($r.Code)"
    Restart-Service ZentriqWorker -Force; Start-Sleep 100
    Check 'After another start of the Worker: still one record and one job for each date' ((Sql "SELECT count(*) || ' ' || sum(attempts) FROM zentriq.asset_snapshot_runs") -eq $before -and
        (Sql "SELECT count(*) FROM (SELECT 1 FROM zentriq.jobs WHERE job_type = 'assets.snapshot' AND idempotency_key NOT LIKE '%recover%' GROUP BY payload ->> 'day' HAVING count(*) > 1) x") -eq '0') $before
}

function Test-Protection {
    $day = Get-Mark 'day'; $t = 'zentriq.asset_snapshot_runs'; $s = 'zentriq.asset_daily_snapshots'
    $tries = [ordered]@{
        'Application: change a recorded date' = @('zentriq_app', "UPDATE $t SET devices = 999 WHERE day = '$day'"); 'Application: delete it' = @('zentriq_app', "DELETE FROM $t WHERE day = '$day'")
        'Application: change figures' = @('zentriq_app', "UPDATE $s SET devices = 999 WHERE day = '$day'"); 'Application: add figures' = @('zentriq_app', "INSERT INTO $s SELECT * FROM $s WHERE day = '$day' LIMIT 1")
        'Owner of the tables: change a recorded date' = @('zentriq_owner', "UPDATE $t SET devices = 999 WHERE day = '$day'"); 'Owner of the tables: delete figures' = @('zentriq_owner', "DELETE FROM $s WHERE day = '$day'")
        'Application: change the lifecycle history' = @('zentriq_app', "UPDATE zentriq.asset_lifecycle_events SET reason = 'x'"); 'Limited users: read the figures' = @('zentriq_app_scoped', "SELECT * FROM $s")
    }
    $open = @(); foreach ($k in $tries.Keys) { $why = Refusal $tries[$k][0] $tries[$k][1]; if (-not $why) { $open += $k }; Say "  $k`: $why" }
    Check 'Changing and deleting recorded data is refused, 8 attempts' ($open.Count -eq 0) ($open -join ', ')
    $r = Call POST "/asset-snapshots/runs/$day/recover" @{ reason = 'Night test: overwrite it' }
    Check 'A recorded date cannot be recovered over' ($r.Code -eq 409) "$($r.Code)"
}

# Two invented old dates beyond the retention, one of them under a legal hold. The Worker itself cleans up five minutes after its start.
function Test-Retention {
    $old = Sql "SELECT (now() AT TIME ZONE zentriq.reporting_time_zone())::date - 1200 - 2 * $($script:night)"
    $real = Sql 'SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day > current_date - 1000'
    Sql "BEGIN; SET LOCAL session_replication_role = replica; INSERT INTO zentriq.asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count)
         SELECT d, 'completed', 'ORIGINAL', 'UTC', d::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC' + interval '12 hours', now(), now(), 0, 0 FROM (VALUES ('$old'::date), ('$old'::date - 1)) v(d); COMMIT" | Out-Null
    $h = Call POST '/logs/holds' @{ kind = 'legal_hold'; reason = 'Night test: case of an old date'; reference = "NIGHT-$($script:night)"; eventFrom = "${old}T01:00:00Z"; eventTo = "${old}T02:00:00Z" }
    Check 'Legal hold saved' ($h.Code -eq 201) "$($h.Code)"
    $why = Refusal 'zentriq_owner' "DELETE FROM zentriq.asset_snapshot_runs WHERE day = '$old'"
    Check 'A held date cannot be deleted by hand' ($why -match 'under a hold') $why
    Restart-Service ZentriqWorker -Force
    $gone = Wait-For { (Sql "SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day = '$old'::date - 1") -eq '0' } 600 10
    Check 'The Worker deletes the old date, keeps the held one and all current ones' ($gone -and (Sql "SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day = '$old'") -eq '1' -and (Sql 'SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day > current_date - 1000') -eq $real) "$real current"
    Check 'The deletion is in the audit log' ([int](Sql "SELECT count(*) FROM zentriq.audit_events WHERE action = 'snapshot.purged' AND occurred_at > now() - interval '15 minutes'") -ge 1)
}

function Test-Missed {
    $day = Get-Mark 'day'
    Check "Date $day marked as missed" (Wait-For { (Run-Of $day 'status') -eq 'missed' } 300) (Run-Of $day 'status')
    Check 'Audit entry and notification' ((Sql "SELECT (SELECT count(*) FROM zentriq.audit_events WHERE action = 'snapshot.missed' AND target = '$day') || ' ' || (SELECT count(*) > 0 FROM zentriq.notifications WHERE title ILIKE '%snapshot%missed%')") -in '1 true', '1 t')
    Check 'Recovery without a reason is refused' ((Call POST "/asset-snapshots/runs/$day/recover" @{}).Code -in 400, 409)
    Check 'Recovery by the administrator is accepted' ((Call POST "/asset-snapshots/runs/$day/recover" @{ reason = 'Night test: Worker was off' }).Code -eq 202)
    Check 'Recorded and marked as RECOVERED' ((Wait-For { (Run-Of $day 'status') -eq 'completed' } 300) -and (Run-Of $day 'classification') -eq 'RECOVERED') (Run-Of $day 'status, classification')
    Save-Print $day
}

# ---- resources, logs, report -----------------------------------------------------------------------------------------------
function Add-Sample {
    $v = @((Now))
    foreach ($n in 'ZentriqWorker', 'ZentriqApi') { $p = ServiceProcess $n; $q = if ($p) { Get-Process -Id $p -ErrorAction SilentlyContinue }; if ($q) { $v += [math]::Round($q.PrivateMemorySize64 / 1MB); $v += $q.HandleCount; $v += [math]::Round($q.TotalProcessorTime.TotalSeconds, 1) } else { $v += '', '', '' } }
    $v += [math]::Round((Get-Process postgres -ErrorAction SilentlyContinue | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
    $v += (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
    $v += [math]::Round((Get-PSDrive C).Free / 1GB, 1)
    [IO.File]::AppendAllText("$root\samples.tsv", (($v -join "`t") + "`t$($script:night)`t$(ServiceProcess 'ZentriqWorker')`t$(ServiceProcess 'ZentriqApi')`r`n"), $utf8)
}

function Test-Logs {
    $from = [long](Get-Mark 'logs-from'); $to = Now; Set-Mark 'logs-from' $to
    $win = @(); if (Test-Path "$root\windows.tsv") { $win = @(Get-Content "$root\windows.tsv" | ForEach-Object { , ($_ -split "`t") }) }
    $bad = @(); $exp = 0; $warn = @()
    foreach ($f in Get-ChildItem "$data\Logs" -Filter *.log | Where-Object { $_.Name -match '^(api|worker)-' }) {
        $s = New-Object IO.StreamReader ([IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite'))
        while ($null -ne ($l = $s.ReadLine())) {
            if ($l -notmatch '"level":"(Warning|Error|Critical)"') { continue }
            $level = $Matches[1]
            try { $j = $l | ConvertFrom-Json } catch { continue }
            $t = ([DateTimeOffset]([DateTime]::Parse($j.ts).ToUniversalTime())).ToUnixTimeSeconds()
            if ($t -lt $from -or $t -ge $to) { continue }
            $text = "$($f.Name.Split('-')[0]): " + ($j.msg -replace '\s+', ' ').Substring(0, [math]::Min(160, ($j.msg -replace '\s+', ' ').Length))
            if (@($win | Where-Object { $t -ge [long]$_[0] -and $t -le [long]$_[1] }).Count) { $exp++ } elseif ($level -eq 'Warning') { $warn += $text } else { $bad += $text }
        }
        $s.Dispose()
    }
    Check 'No unexpected error in the logs of API and Worker' ($bad.Count -eq 0) "$($bad.Count) unexpected, $exp during the disturbances made on purpose, $($warn.Count) warnings"
    foreach ($g in ($bad | Group-Object)) { Note "Unexpected error, $($g.Count) x" $g.Name }
    foreach ($g in ($warn | Group-Object | Sort-Object Count -Descending | Select-Object -First 8)) { Note "Warning, $($g.Count) x" $g.Name }
    $crash = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7031, 7034; StartTime = [DateTimeOffset]::FromUnixTimeSeconds($from).LocalDateTime } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match 'Zentriq|postgresql' } | Where-Object { $t = ([DateTimeOffset]$_.TimeCreated).ToUnixTimeSeconds(); -not @($win | Where-Object { $t -ge [long]$_[0] -and $t -le [long]$_[1] }).Count })
    Check 'No unexpected end of a service in the Windows event log' ($crash.Count -eq 0) "$($crash.Count)"
    Check 'No failed job' ((Sql "SELECT count(*) FROM zentriq.jobs WHERE job_type = 'assets.snapshot' AND status = 'failed'") -eq '0') (Sql "SELECT COALESCE(string_agg(job_type || ' ' || n, ', '), 'other jobs: none failed') FROM (SELECT job_type, count(*) n FROM zentriq.jobs WHERE status = 'failed' GROUP BY 1) x")
}

# Damage in tables or indexes, sums of the recorded dates, hash chain of the audit log.
function Test-Integrity {
    $a = ''; try { $a = Invoke-Pg 'pg_amcheck.exe' @('-d', 'zentriq', '--install-missing') } catch { $a = $_.Exception.Message }
    Check 'Database: no damage in tables and indexes' ($a -eq '') $a.Substring(0, [math]::Min(300, $a.Length))
    Check 'Database: every recorded date adds up' ((Sql "SELECT count(*) FROM zentriq.asset_snapshot_runs r CROSS JOIN LATERAL (SELECT COALESCE(sum(s.devices), 0) AS n, count(*) AS c FROM zentriq.asset_daily_snapshots s WHERE s.day = r.day) x WHERE r.status = 'completed' AND (x.n <> r.devices OR x.c <> r.row_count)") -eq '0')
    $c = Sql @'
SELECT count(*) || ' ' || count(*) FILTER (WHERE n > 1 AND (prev_hash IS DISTINCT FROM before OR hash IS DISTINCT FROM public.digest(
         coalesce(encode(before, 'hex'), '') || '|' || extract(epoch FROM occurred_at)::text || '|' || coalesce(actor_id::text, '') || '|' || actor_name || '|' || action || '|' || coalesce(target, '') || '|' || outcome || '|' || detail::text, 'sha256')))
  FROM (SELECT *, lag(hash) OVER (ORDER BY id) AS before, row_number() OVER (ORDER BY id) AS n FROM zentriq.audit_events) x
'@
    Check 'Database: audit log complete and unchanged (hash chain)' ($c -match ' 0$') "entries, breaks: $c"
}

function Test-Restarts {
    $from = [long](Get-Mark 'restarts-from'); Set-Mark 'restarts-from' (Now)
    $asked = 0; if (Test-Path "$root\restarts.tsv") { $asked = @(Get-Content "$root\restarts.tsv" | Where-Object { [long]$_ -ge $from }).Count }
    $seen = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'EventLog'; Id = 6005; StartTime = [DateTimeOffset]::FromUnixTimeSeconds($from).LocalDateTime } -ErrorAction SilentlyContinue).Count
    Check 'Windows was restarted only when the test asked for it' ($seen -eq $asked) "asked $asked, seen $seen"
}

# Rule, fixed before the test: the longest time without a restart of the process. The first two hours do not count. The rest is cut
# into four parts; in the last part the middle value may be at most 25 % plus 50 above the first part. Less than 20 hours (Worker)
# or 48 hours (API) give no result.
function Test-Leak {
    $rows = @(Get-Content "$root\samples.tsv" | ForEach-Object { , ($_ -split "`t") } | Where-Object { $_.Count -ge 13 })
    $mid = { param($v) $o = @($v | Sort-Object); $o[[int][math]::Floor($o.Count / 2)] }
    foreach ($w in @(@('Worker', 11, 1, 2, 20), @('API', 12, 4, 5, 48))) {
        $best = @($rows | Where-Object { $_[$w[1]] -ne '0' -and $_[$w[2]] -ne '' } | Group-Object { $_[$w[1]] } | Sort-Object Count -Descending | Select-Object -First 1)
        if (-not $best.Count) { Note "Leak check $($w[0])" 'no samples'; continue }
        $g = @($best[0].Group | Sort-Object { [long]$_[0] }); $hours = [math]::Round(([long]$g[-1][0] - [long]$g[0][0]) / 3600, 1)
        $start = [long]$g[0][0] + 7200; $u = @($g | Where-Object { [long]$_[0] -ge $start }); $q = [int][math]::Floor($u.Count / 4)
        if ($hours -lt $w[4] -or $q -lt 3) { Note "Leak check $($w[0]): no result" "$hours hours without a restart, $($w[4]) needed"; continue }
        foreach ($k in @(@('memory, MB', $w[2]), @('handles', $w[3]))) {
            $first = & $mid @($u[0..($q - 1)] | ForEach-Object { [double]$_[$k[1]] }); $last = & $mid @($u[($u.Count - $q)..($u.Count - 1)] | ForEach-Object { [double]$_[$k[1]] })
            Check "Leak check $($w[0]), $($k[0])" ($last -le $first * 1.25 + 50) "$hours hours: first quarter $first, last quarter $last"
        }
    }
}

function Close-Night {
    Test-Unchanged; Test-Logs; Test-Integrity; Test-Restarts
    if ($script:unattended -and [int](Get-Mark 'night') -ge [int](Get-Mark 'nights')) { Test-Leak }
    Note 'Size of the database' (Sql "SELECT pg_size_pretty(pg_database_size('zentriq'))")
    Write-Report
    if ($script:unattended) {
        $n = [int](Get-Mark 'night') ; Set-Mark 'midnight' ([long](Get-Mark 'midnight') + 86400); Set-Mark 'day' ([DateTime]::ParseExact((Get-Mark 'day'), 'yyyy-MM-dd', $null).AddDays(1).ToString('yyyy-MM-dd')); Set-Mark 'night' ($n + 1)
        if ($n + 1 -gt [int](Get-Mark 'nights')) { Set-Mark 'finished'; Say 'The night test is finished.' }
        Write-Report
    }
}

# The order of 2 January 2027, points A to L. PASS only when the whole test is over, every check passed and none is missing.
function Write-Summary($All) {
    $points = [ordered]@{
        'A. Worker starts automatically' = 'started by themselves|Windows starts (it|the Worker) again'; 'B. Worker after a restart of Windows' = 'Windows was restarted$|started by themselves'
        'C. Daily schedule' = '^Date .* recorded|Time of the recording|marked as missed|Nothing recorded while'; 'D. No duplicates' = 'Recorded once|still one record|Start by hand'
        'E. Time zone Asia/Kolkata' = 'Reporting time zone found|attempts, time zone|without gap or overlap'; 'F. Interrupted jobs' = 'Three attempts failed|killed while it was writing|half-finished|RECOVERED|Nothing recorded while'
        'G. Database integrity' = '^Database: '; 'H. Snapshots cannot be changed' = 'dates are unchanged|recorded data is refused|cannot be recovered over'
        'I. Retention and legal hold' = 'hold saved|held date|deletes the old date|deletion is in the audit'; 'J. Handles and resources' = '^Leak check (Worker|API), '
        'K. Logs, memory, processor, disk' = 'logs of API and Worker|Windows event log'; 'L. No unexpected error in any night' = 'No unexpected|No failed job|only when the test asked|on all the time|^Step '
    }
    $need = @{ 'A. Worker starts automatically' = 7; 'B. Worker after a restart of Windows' = 4; 'F. Interrupted jobs' = 5; 'J. Handles and resources' = 4 }
    $done = [bool](Get-Mark 'finished'); $nights = @($All | ForEach-Object { [int]$_[0] } | Sort-Object -Unique).Count
    $t = "# Night test: summary`r`n`r`n$(if ($done) { "Finished, $nights nights." } else { 'Not finished. OPEN is not a result.' })`r`n`r`n| Point | Result | Passed | Failed |`r`n| --- | --- | --- | --- |`r`n"; $res = @{}
    foreach ($p in $points.Keys) {
        $x = @($All | Where-Object { $_[3] -match $points[$p] -and $_[2] -ne 'note' }); $f = @($x | Where-Object { $_[2] -eq 'FAILED' }).Count; $g = $x.Count - $f
        $min = 5; if ($need.ContainsKey($p)) { $min = $need[$p] }
        $res[$p[0]] = if ($f) { 'FAIL' } elseif ($done -and $nights -ge 5 -and $g -ge $min) { 'PASS' } else { 'OPEN' }
        $t += "| $p | **$($res[$p[0]])** | $g | $f |`r`n"
    }
    $worst = { param($a) if ($a -contains 'FAIL') { 'FAIL' } elseif ($a -contains 'OPEN') { 'OPEN' } else { 'PASS' } }
    $t += "`r`n| Needed before a merge | Result |`r`n| --- | --- |`r`n| Worker restart (A, B, F) | **$(& $worst @($res[[char]'A'], $res[[char]'B'], $res[[char]'F']))** |`r`n| Handles and resources (J) | **$($res[[char]'J'])** |`r`n| All points | **$(& $worst @($res.Values))** |`r`n"
    $fails = @($All | Where-Object { $_[2] -eq 'FAILED' })
    $t += "`r`nFailed checks: $($fails.Count)`r`n"; foreach ($x in $fails) { $t += "- Night $($x[0]), $($x[1]): $($x[3]). $($x[4])`r`n" }
    [IO.File]::WriteAllText("$reports\summary.md", $t, $utf8)
}

function Write-Report {
    $all = @(); foreach ($f in "$root\results-before.tsv", "$root\results.tsv") { if (Test-Path $f) { $all += @(Get-Content $f -Encoding UTF8 | ForEach-Object { , ($_ -split "`t") }) } }
    $sam = @(); if (Test-Path "$root\samples.tsv") { $sam = @(Get-Content "$root\samples.tsv" | ForEach-Object { , ($_ -split "`t") }) }
    foreach ($n in ($all | ForEach-Object { [int]$_[0] } | Sort-Object -Unique)) {
        $r = @($all | Where-Object { [int]$_[0] -eq $n }); $bad = @($r | Where-Object { $_[2] -eq 'FAILED' }).Count; $good = @($r | Where-Object { $_[2] -eq 'passed' }).Count
        $t = "# Night $n`r`n`r`n$good passed, $bad failed. Times: Asia/Kolkata.`r`n`r`n| Time | Check | Result | Value |`r`n| --- | --- | --- | --- |`r`n"
        foreach ($x in $r) { $res = if ($x[2] -eq 'FAILED') { '**FAILED**' } else { $x[2] }; $t += "| $($x[1]) | $($x[3]) | $res | $($x[4]) |`r`n" }
        $s = @($sam | Where-Object { $_[10] -eq "$n" -and $_[1] -ne '' -and $_[4] -ne '' })
        if ($s.Count) {
            $c = { param($i) $v = @($s | ForEach-Object { [double]$_[$i] }); "| $($v[0]) | $(($v | Measure-Object -Minimum).Minimum) | $(($v | Measure-Object -Maximum).Maximum) | $($v[-1]) |" }
            $t += "`r`n| $($s.Count) samples | First | Lowest | Highest | Last |`r`n| --- | --- | --- | --- | --- |`r`n| Worker: memory, MB $(& $c 1)`r`n| Worker: handles $(& $c 2)`r`n| API: memory, MB $(& $c 4)`r`n| API: handles $(& $c 5)`r`n| PostgreSQL: memory, MB $(& $c 7)`r`n| Processor, % $(& $c 8)`r`n| Free disk space, GB $(& $c 9)`r`n"
        }
        [IO.File]::WriteAllText("$reports\night-$n.md", $t, $utf8)
    }
    Write-Summary $all
    $to = if ($CopyTo) { $CopyTo } else { Get-Mark 'copy-to' }
    if ($to) { try { New-Item -ItemType Directory -Force $to | Out-Null; Copy-Item "$reports\*", "$root\night.log", "$root\results.tsv", "$root\samples.tsv" $to -Force } catch { Say "Reports could not be copied to $to`: $($_.Exception.Message)" } }
}

# ---- driver ----------------------------------------------------------------------------------------------------------------
# Every step runs once, in order, as soon as its time has come. Steps that are done are remembered over restarts.
function Invoke-Night([string] $Kind) {
    $m = [long](Get-Mark 'midnight'); $steps = @(Steps $Kind $false); $last = 0; $beat = Now
    Say "Night $($script:night): $Kind, midnight at $(Stamp $m), date $(Get-Mark 'day')"
    foreach ($s in $steps) {
        $key = "done-$($script:night)-$($s.Name)"
        if (Get-Mark $key) { continue }
        while ((Now) -lt $m + $s.At) {
            if ((Now) - $beat -gt 180) { Check 'The machine was on all the time' $false "no sign of life from $(Stamp $beat) to $(Stamp (Now)): paused, sleeping, or its clock was changed" }
            $beat = Now
            if ((Now) - $last -ge 300) { $last = Now; try { Add-Sample } catch { } }
            Start-Sleep ([math]::Max(1, [math]::Min(15, $m + $s.At - (Now))))
        }
        Set-Mark $key
        try { Say "Step $($s.Name)"; & $s.Do } catch { Check "Step $($s.Name)" $false "$($_.Exception.Message) $($_.InvocationInfo.PositionMessage)" }
        $beat = Now
    }
}

$script:unattended = $Command -eq 'drive'
if ($script:unattended -and (Get-Mark 'rehearsal')) { $Rehearsal = [switch]$true }
switch ($Command) {
    'install' {
        Install; Add-InventedDevices; Set-Mark 'logs-from' (Now); Set-Mark 'restarts-from' (Now)
        if ($Nights) {
            if ($Rehearsal) { Set-RehearsalZone; Set-Mark 'rehearsal' }
            Set-Night; Set-Mark 'nights' $Nights; Set-Mark 'night' 1; if ($CopyTo) { Set-Mark 'copy-to' $CopyTo }
            if ([long](Get-Mark 'midnight') - (Now) -lt 2400 -and -not $Rehearsal) { Say 'Less than 40 minutes to midnight: the first night is the next one.'; Set-Mark 'midnight' ([long](Get-Mark 'midnight') + 86400); Set-Mark 'day' (Sql "SELECT '$(Get-Mark 'day')'::date + 1") }
            Copy-Item $PSCommandPath "$root\NightTest.ps1" -Force
            $a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File $root\NightTest.ps1 drive"
            $t = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 1)))
            $o = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            Register-ScheduledTask 'Zentriq night test' -Action $a -Trigger $t -Settings $o -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
            Say "Ready. $Nights night(s), the first at $(Stamp ([long](Get-Mark 'midnight'))). Leave the virtual machine on. Reports: $reports"
        }
    }
    'run' {
        if ($Import) { Import-Database $Import }
        if ($Rehearsal) { Set-RehearsalZone }
        Set-Night
        if ($Scenario -eq 'missed' -and $Rehearsal) { Set-Mark 'midnight' ([long](Get-Mark 'midnight') - 86400); Set-Mark 'day' (Sql "SELECT '$(Get-Mark 'day')'::date - 1") }
        if ($Scenario -eq 'soak') { Set-Mark 'midnight' (Now); Note 'Soak' 'no disturbance, only samples every 5 minutes' }
        Invoke-Night $Scenario
        Write-Report
        if ($Export) {
            New-Item -ItemType Directory -Force $Export | Out-Null
            Invoke-Pg 'pg_dump.exe' @('-Fc', '-d', 'zentriq', '-f', "$Export\zentriq.dump") | Out-Null
            Copy-Item $prints "$Export\prints" -Recurse -Force
            $before = ''; if (Test-Path "$root\results-before.tsv") { $before = [IO.File]::ReadAllText("$root\results-before.tsv") }
            [IO.File]::WriteAllText("$Export\results.tsv", $before + [IO.File]::ReadAllText("$root\results.tsv"), $utf8)
        }
        if (Select-String -Path "$root\results.tsv" -Pattern "`tFAILED`t" -Quiet) { exit 1 }
    }
    'drive' {
        # Night 1 undisturbed, 2 restart over midnight, 3 failures and a killed Worker, 4 off over midnight, 5 off for more than 12 hours.
        $plan = 'undisturbed', 'restart', 'failing', 'late', 'missed'
        [void](Wait-For { (Get-Service (PgService)).Status -eq 'Running' } 600)
        while (-not (Get-Mark 'finished')) {
            $script:night = [int](Get-Mark 'night')
            $k = 'undisturbed'; if ($script:night -le 5) { $k = $plan[$script:night - 1] }
            Remove-Item "$marks\moves" -Force -ErrorAction SilentlyContinue
            Invoke-Night $k
        }
        Unregister-ScheduledTask 'Zentriq night test' -Confirm:$false
    }
    'check' { Test-Machine }
    'status' {
        if (Get-Mark 'finished') { 'The night test is finished.' } else { "Night $(Get-Mark 'night') of $(Get-Mark 'nights'), midnight $(Stamp ([long](Get-Mark 'midnight')))" }
        "Scheduled task: $((Get-ScheduledTask 'Zentriq night test' -ErrorAction SilentlyContinue).State)"
        Get-Service (PgService), ZentriqApi, ZentriqWorker | Format-Table Name, Status -AutoSize | Out-String
        $x = @(Get-Content "$root\results.tsv" -Encoding UTF8); "Checks: $(@($x | Where-Object { $_ -match "`tpassed`t" }).Count) passed, $(@($x | Where-Object { $_ -match "`tFAILED`t" }).Count) failed"
        $x | Where-Object { $_ -match "`tFAILED`t" }; 'Last lines:'; Get-Content "$root\night.log" -Tail 5
    }
    'report' { Write-Report; Say "Reports: $reports" }
}
