#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Removes Zentriq, its database and ALL its data from a COPY of a virtual machine, so that the night test starts empty.

.DESCRIPTION
  Uninstalling Zentriq keeps database, backups and keys on purpose. The night test needs a separate, empty database.
  The script refuses to run on the original: Survey.ps1 wrote the ID of the original machine to C:\ZentriqSurvey\survey.json, and a
  copy has another one (VMware: answer "I copied it"). Without this file, or with the same ID, nothing is done.

.EXAMPLE
  .\Clear-Copy.ps1                     Shows what would be removed
  .\Clear-Copy.ps1 -DeleteEverything   Removes it
#>
param([switch] $DeleteEverything, [string] $Survey = 'C:\ZentriqSurvey\survey.json')
$ErrorActionPreference = 'Stop'
$pc = Get-CimInstance Win32_ComputerSystem; $uuid = (Get-CimInstance Win32_ComputerSystemProduct).UUID
if ("$($pc.Manufacturer) $($pc.Model)" -notmatch 'Virtual|VMware|innotek|QEMU|KVM|Xen') { throw 'This is not a virtual machine. Nothing was done.' }
if (-not (Test-Path $Survey)) { throw "$Survey is missing. Run Survey.ps1 on the original before you copy it. Nothing was done." }
$o = [IO.File]::ReadAllText($Survey) | ConvertFrom-Json
if (-not $o.original -or -not $uuid) { throw 'The machine ID is unknown. Nothing was done.' }
if ($o.original -eq $uuid) { throw "THIS IS THE ORIGINAL (ID $uuid). Nothing was done. This script is only for the copy." }
Write-Host "Original: $($o.original)`r`nThis copy: $uuid"

$z = Get-ItemProperty 'HKLM:\SOFTWARE\Zentriq\Console' -ErrorAction SilentlyContinue
$data = @(Join-Path $env:ProgramData 'Zentriq'); if ($z -and $z.DataDirectory) { $data += $z.DataDirectory.TrimEnd('\') }
if (Get-Service ZentriqAgent -ErrorAction SilentlyContinue) { throw 'The Zentriq Agent is on this copy. Create an uninstall code in the console of this copy (Agents > Uninstall code), remove the agent in Apps and features, and run this script again. Nothing was done.' }
$setup = @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSObject.Properties['BundleCachePath'] -and $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like 'Zentriq*' })
$pg = @(Get-ItemProperty 'HKLM:\SOFTWARE\PostgreSQL\Installations\*' -ErrorAction SilentlyContinue | Where-Object { $_.Version -like '17*' })
$paths = @($data + @($pg | ForEach-Object { $_.'Data Directory' }) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique)
# Never a drive, and never a folder of Windows.
foreach ($p in $paths) { $f = [IO.Path]::GetFullPath($p).TrimEnd('\'); if ($f.Length -lt 8 -or $f -match '^[A-Za-z]:\\(Windows|Users|ProgramData|Program Files( \(x86\))?)$') { throw "Unexpected folder $f. Nothing was done." } }

Write-Host 'To be removed from this copy:'
$setup | ForEach-Object { Write-Host "  Program     $($_.DisplayName) $($_.DisplayVersion)" }
$pg | ForEach-Object { Write-Host "  PostgreSQL  $($_.Version), with every database in it" }
$paths | ForEach-Object { Write-Host "  Folder      $_" }
if (-not $DeleteEverything) { Write-Host 'Nothing was done. Run again with -DeleteEverything.'; return }

foreach ($s in $setup) { $p = Start-Process $s.BundleCachePath -ArgumentList '/uninstall', '/quiet', '/norestart' -Wait -PassThru; if ($p.ExitCode -notin 0, 3010) { throw "Uninstalling Zentriq ended with $($p.ExitCode)." } }
foreach ($i in $pg) {
    $svc = Get-Service $i.'Service ID' -ErrorAction SilentlyContinue; if ($svc) { Stop-Service $svc -Force }
    $un = Join-Path $i.'Base Directory' 'uninstall-postgresql.exe'; if (Test-Path $un) { Start-Process $un -ArgumentList '--mode', 'unattended' -Wait }
    $end = (Get-Date).AddMinutes(3); while ((Get-Service $i.'Service ID' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $end) { Start-Sleep 3 }
    if (Get-Service $i.'Service ID' -ErrorAction SilentlyContinue) { & sc.exe delete $i.'Service ID' | Out-Null }
    Remove-Item "HKLM:\SOFTWARE\PostgreSQL\Installations\$($i.PSChildName)" -Recurse -Force -ErrorAction SilentlyContinue
}
foreach ($p in $paths) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }
Remove-Item 'HKLM:\SOFTWARE\Zentriq' -Recurse -Force -ErrorAction SilentlyContinue
$left = @(Get-Service 'Zentriq*', 'postgresql-x64-17' -ErrorAction SilentlyContinue | ForEach-Object Name) + @($paths | Where-Object { Test-Path $_ })
if ($left) { throw "Still there: $($left -join ', '). Restart the copy and run the script again." }
Write-Host 'This copy is empty. Restart it now, then go on with TestBuild.ps1 and NightTest.ps1 check.'
