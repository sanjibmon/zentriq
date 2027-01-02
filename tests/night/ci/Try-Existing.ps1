#Requires -Version 5.1
<#
  CI only, on a disposable machine. A server with the last published release and much invented data:
  survey, backup, check with the key from outside, update to the test build, then the backup on an emptied machine, then the night test kit.
#>
param([Parameter(Mandatory)] [string] $Release, [Parameter(Mandatory)] [string] $Setup, [int] $Devices = 5000)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot; $kit = Split-Path $here; $w = "$env:RUNNER_TEMP\existing"; $outside = "$env:RUNNER_TEMP\outside"
New-Item -ItemType Directory -Force $w, $outside | Out-Null
$ctl = 'C:\Program Files\Zentriq\tools\zentriqctl.exe'; $pgData = 'C:\OldData\postgresql'; $bin = 'C:\Program Files\PostgreSQL\17\bin'
$script:fail = @()
function Key { $b = New-Object byte[] 18; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); 'Zq-' + [Convert]::ToBase64String($b).Replace('+', 'x').Replace('/', 'y') + '-9a' }
function Title($t) { Write-Host "`n=== $t" }
function Ok($what, $ok, $detail = '') { Write-Host ("RESULT {0} {1}  {2}" -f $(if ($ok) { 'passed' } else { 'FAILED' }), $what, $detail); if (-not $ok) { $script:fail += $what } }
function Setup($exe, $extra) { $t = Get-Date; $p = Start-Process $exe -ArgumentList (@('/quiet', '/norestart') + $extra) -Wait -PassThru; if ($p.ExitCode -notin 0, 3010) { throw "setup $($p.ExitCode)" }; [math]::Round(((Get-Date) - $t).TotalMinutes, 1) }
function Ctl([string[]] $a) { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; $o = @(& $ctl @a 2>&1 | ForEach-Object { [string]$_ }); $script:code = $LASTEXITCODE; $ErrorActionPreference = $old; $o }
function Install-Release($pw) {
    @{ postgres = @{ mode = 'bundled'; port = 5432; dataDir = $pgData }; https = @{ port = 443; hostName = 'localhost' }; admin = @{ organization = 'Old'; email = 'old@test.invalid'; displayName = 'Old'; password = $pw } } | ConvertTo-Json -Depth 4 | Set-Content "$w\a.json" -Encoding Ascii
    Setup "$w\Zentriq-Setup-x64.exe" @("ZQ_ANSWERFILE=`"$w\a.json`"", 'ZQ_SECTIONS=all') | Out-Null; Remove-Item "$w\a.json"; Start-Sleep 45
    # A login for the checks; this disposable server accepts the machine itself.
    $h = "$pgData\pg_hba.conf"; [IO.File]::WriteAllText($h, "host all postgres 127.0.0.1/32 trust`r`n" + [IO.File]::ReadAllText($h)); & "$bin\pg_ctl.exe" reload -D $pgData | Out-Null; Start-Sleep 2
}
function Sql([string[]] $a) { $env:PGCLIENTENCODING = 'UTF8'; $env:PGOPTIONS = '-c timezone=UTC -c client_min_messages=warning'; $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; $o = @(& "$bin\psql.exe" -X -At -q -w -v ON_ERROR_STOP=1 -h 127.0.0.1 -U postgres -d zentriq @a 2>&1 | ForEach-Object { [string]$_ }); $c = $LASTEXITCODE; $ErrorActionPreference = $old; if ($c) { throw ($o -join "`n") }; $o }
function Services($on) { $s = 'ZentriqApi', 'ZentriqWorker'; if ($on) { Start-Service $s } else { Stop-Service $s -Force } }
function Prints { $r = @{}; foreach ($l in Sql @('-f', "$w\prints.sql")) { $p = $l -split '\|'; if ($p.Count -eq 3) { $r[$p[0]] = $p } }; $r }
# Tables that a running server changes by itself.
$moving = '^(schema_migrations|jobs|job_.*|audit_events|notifications|worker_.*|system_settings|installation_history|install_state|backup_.*|user_sessions|sessions|login_.*|users|license_.*|usage_.*|kpi_.*|trial|vuln_feed_status|int_detector_state|data_protection_keys)$'
function Compare-Prints($what, $a, $b) {
    $diff = @($a.Keys | Sort-Object | Where-Object { -not $b.ContainsKey($_) -or $b[$_][1] -ne $a[$_][1] -or $b[$_][2] -ne $a[$_][2] })
    foreach ($d in $diff) { Write-Host "  different: $d, rows $($a[$d][1]) -> $(if ($b.ContainsKey($d)) { $b[$d][1] } else { 'missing' })" }
    $bad = @($diff | Where-Object { $_ -notmatch $moving }); $rows = ($a.Values | ForEach-Object { [long]$_[1] } | Measure-Object -Sum).Sum
    Ok $what ($bad.Count -eq 0) "$($a.Count) tables, $rows rows, $($diff.Count) differ, $($bad.Count) of them unexpected $($bad -join ', ')"
}
function Login($pw) { $f = "$w\l.json"; [IO.File]::WriteAllText($f, (@{ email = 'old@test.invalid'; password = $pw } | ConvertTo-Json)); $c = & curl.exe -s --ssl-no-revoke -o NUL -w '%{http_code}' -X POST -H 'X-Zentriq-Request: 1' -H 'Content-Type: application/json' --data-binary "@$f" https://localhost/api/v1/auth/login; Remove-Item $f; $c }

Title "$((Get-CimInstance Win32_OperatingSystem).Caption): release $Release with $Devices invented devices"
& gh release download $Release -R $env:GITHUB_REPOSITORY -p Zentriq-Setup-x64.exe -D $w; if ($LASTEXITCODE) { throw 'download' }
$pw = Key; Install-Release $pw
Services $false; Sql @('-v', "n=$Devices", '-f', "$here\synthetic.sql") | Out-Null
[IO.File]::WriteAllLines("$w\prints.sql", [string[]](Sql @('-f', "$here\fingerprint.sql"))); Services $true; Start-Sleep 30
Ok 'Release with invented data works' ((Ctl @('status')) -and $script:code -eq 0) "$(Sql @('-c', 'SELECT count(*) FROM zentriq.assets')) devices, $(Sql @('-c', "SELECT pg_size_pretty(pg_database_size('zentriq'))"))"

Title 'Survey'
$n = (Get-ChildItem C:\ProgramData\Zentriq -Recurse -File | Where-Object FullName -notmatch '\\Logs\\').Count
& "$kit\Survey.ps1"
Ok 'The survey changes no file of Zentriq' ((Get-ChildItem C:\ProgramData\Zentriq -Recurse -File | Where-Object FullName -notmatch '\\Logs\\').Count -eq $n)
$no = $false; try { & "$kit\Clear-Copy.ps1" -DeleteEverything } catch { $no = $true; Write-Host $_.Exception.Message }
Ok 'The clean-up refuses the original' ($no -and (Get-Service ZentriqApi -ErrorAction SilentlyContinue))

Title 'Backup, checked with the key from outside'
Services $false; $before = Prints; Services $true; Start-Sleep 5
$log = @(Ctl @('backup', '--label', 'before-night-test')); Ok 'Backup' ($script:code -eq 0)
$z = (Get-ChildItem C:\ProgramData\Zentriq\Backups -Filter *before-night-test*.zbak | Select-Object -Last 1).FullName
Copy-Item $z "$outside\backup.zbak"; Copy-Item C:\ProgramData\Zentriq\Secrets\backup-recovery-key.txt "$outside\key.txt"
$log += Ctl @('backup-verify', "$outside\backup.zbak", '--recovery-key', "$outside\key.txt", '--deep'); $log | Select-Object -Last 9 | Write-Host
Ok 'Deep check with the key from outside' ($script:code -eq 0)

Title 'Update to the test build'
$minutes = Setup $Setup @(); Start-Sleep 45; Services $false; $after = Prints
Compare-Prints "Update in $minutes minutes: the data is unchanged" $before $after
Services $true; Start-Sleep 45; $s = Ctl @('status'); $s | Write-Host; Ok 'Status after the update' ($script:code -eq 0)
Ok 'Sign-in after the update' ((Login $pw) -eq '200')
Ctl @('restore', "$outside\backup.zbak", '--recovery-key', "$outside\key.txt", '--yes') | Out-Null; $c = $script:code
$s = Ctl @('status'); Ok 'Old backup over the updated database: refused, and the server still works (known, TD-1)' ($c -ne 0 -and $script:code -eq 0) "restore ended with $c"

Title 'The backup on an emptied machine, with the published release'
function Pretend-Copy { $j = Get-Content C:\ZentriqSurvey\survey.json -Raw | ConvertFrom-Json; $j.original = [guid]::NewGuid().ToString(); $j | ConvertTo-Json -Depth 4 | Set-Content C:\ZentriqSurvey\survey.json }
Pretend-Copy; & "$kit\Clear-Copy.ps1" -DeleteEverything | Out-Null
Ok 'Emptied' (-not (Test-Path C:\ProgramData\Zentriq) -and -not (Test-Path $pgData))
Install-Release (Key)
$log += Ctl @('restore', "$outside\backup.zbak", '--recovery-key', "$outside\key.txt", '--yes'); $log | Select-Object -Last 5 | Write-Host; Ok 'Restore with the key from outside' ($script:code -eq 0)
Start-Sleep 45; Ctl @('status') | Out-Null; Ok 'Status after the restore' ($script:code -eq 0)
Ok 'Sign-in with the account from the backup' ((Login $pw) -eq '200')
Services $false; Compare-Prints 'Restored data is the same as before the backup' $before (Prints); Services $true

Title 'No password or key in output and logs'
$secret = @([IO.File]::ReadAllLines("$outside\key.txt") | Where-Object { $_ -match '^Key:\s*(\S+)' } | ForEach-Object { $Matches[1] }) + $pw
$found = @($log | Where-Object { $l = $_; @($secret | Where-Object { $l.Contains($_) }).Count })
foreach ($f in @(Get-ChildItem C:\ProgramData\Zentriq\Logs, C:\ZentriqSurvey -Recurse -File -ErrorAction SilentlyContinue)) { $x = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite'); $t = (New-Object IO.StreamReader $x).ReadToEnd(); $x.Dispose(); foreach ($k in $secret) { if ($t.Contains($k)) { $found += $f.Name } } }
Ok 'Recovery key and password appear nowhere' ($secret.Count -eq 2 -and $found.Count -eq 0) "$($secret.Count) looked for, found in $($found.Count)"

Title 'The night test kit on the emptied machine'
& "$kit\Clear-Copy.ps1" -DeleteEverything | Out-Null
powershell -NoProfile -ExecutionPolicy Bypass -File "$kit\NightTest.ps1" check; Ok 'The kit accepts the machine' ($LASTEXITCODE -eq 0)
& "$kit\NightTest.ps1" install -Setup $Setup
Ok 'The kit installs the test build' (-not (Select-String C:\ZentriqNightTest\results.tsv -Pattern "`tFAILED`t" -Quiet))
Write-Host "`nFailed: $($script:fail.Count) $($script:fail -join '; ')"
if ($script:fail) { exit 1 }
