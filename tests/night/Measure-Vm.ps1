#Requires -Version 5.1
<#
.SYNOPSIS
  For the HOST computer: real size of a VMware virtual machine, space needed for a copy, and proof that the original was not changed.

.DESCRIPTION
  It only reads the folder of the virtual machine. The report goes to your Documents folder. No administrator rights needed.

    .\Measure-Vm.ps1                                   Lists the virtual machines that VMware Workstation knows
    .\Measure-Vm.ps1 -Vmx 'E:\VMs\Server\Server.vmx'   Measures this one (also while it is running)
    .\Measure-Vm.ps1 -Vmx ... -Save before.txt         With it switched off: notes size, time and checksum of every file
    .\Measure-Vm.ps1 -Vmx ... -Compare before.txt      Compares a folder with these notes: the original after copying, or the copy
#>
param([string] $Vmx, [string] $TargetDrive = 'E', [string] $Save, [string] $Compare, [string] $Inventory = "$env:APPDATA\VMware\inventory.vmls")
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
function Gb([double] $Bytes) { [math]::Round($Bytes / 1GB, 1) }

if (-not $Vmx) {
    if (-not (Test-Path $Inventory)) { throw 'The list of VMware Workstation was not found. Name the file with -Vmx. In VMware: select the VM, the path is shown under Virtual Machine Details, Configuration file.' }
    Write-Host 'Virtual machines known to VMware Workstation:'
    Get-Content $Inventory | ForEach-Object { if ($_ -match '\.config\s*=\s*"(.+\.vmx)"') { $f = $Matches[1]; Write-Host "  $f$(if (-not (Test-Path $f)) { '   (file not found)' })" } }
    Write-Host "`r`nNow run: .\Measure-Vm.ps1 -Vmx '<one of these paths>'"; return
}
$Vmx = (Resolve-Path $Vmx).Path; $dir = (Split-Path $Vmx).TrimEnd('\')
$files = @(Get-ChildItem $dir -Recurse -File -Force | Where-Object { $_.Extension -ne '.lck' -and $_.DirectoryName -notlike '*.lck' } | Sort-Object FullName)
$running = @(Get-ChildItem $dir -Recurse -Force | Where-Object { $_.Name -like '*.lck' }).Count -gt 0

function Notes { foreach ($f in $files) { Write-Host "  $($f.Name), $(Gb $f.Length) GB"; "$($f.FullName.Substring($dir.Length + 1))`t$($f.Length)`t$($f.LastWriteTimeUtc.ToString('o'))`t$((Get-FileHash $f.FullName -Algorithm SHA256).Hash)" } }
if ($Save) {
    if ($running) { throw 'The virtual machine is running or open in VMware Workstation. Shut it down and close its tab first.' }
    Write-Host 'Reading every file. This takes some minutes.'
    [IO.File]::WriteAllLines([IO.Path]::GetFullPath((Join-Path (Get-Location).Path $Save)), [string[]]@(Notes), $utf8); Write-Host "Saved: $Save, $($files.Count) files"; return
}
if ($Compare) {
    if ($running) { throw 'The virtual machine is running or open in VMware Workstation.' }
    Write-Host 'Reading every file. This takes some minutes.'
    $a = @{}; foreach ($l in Get-Content $Compare -Encoding UTF8) { $p = $l -split "`t"; $a[$p[0]] = $p }
    $b = @{}; foreach ($l in @(Notes)) { $p = $l -split "`t"; $b[$p[0]] = $p }
    $diff = @(); $time = 0
    foreach ($k in @($a.Keys) + @($b.Keys) | Sort-Object -Unique) {
        if (-not $b.ContainsKey($k)) { $diff += "missing: $k" } elseif (-not $a.ContainsKey($k)) { $diff += "new: $k" }
        elseif ($a[$k][3] -ne $b[$k][3]) { $diff += "different content: $k" } elseif ($a[$k][2] -ne $b[$k][2]) { $time++ }
    }
    if ($diff) { $diff | ForEach-Object { Write-Host "  $_" }; Write-Host "NOT EQUAL: $($diff.Count) difference(s)"; exit 1 }
    Write-Host "EQUAL: $($b.Count) files, same content$(if ($time) { ", $time with another time" } else { ' and time' })"; return
}

# ---- report ----------------------------------------------------------------------------------------------------------------
$conf = [IO.File]::ReadAllLines($Vmx)
function Conf([string] $Key) { foreach ($l in $conf) { if ($l -match ('^\s*' + [regex]::Escape($Key) + '\s*=\s*"(.*)"')) { return $Matches[1] } }; '' }
$kinds = [ordered]@{ 'Virtual disks' = '^(?!.*-\d{6}(-[sf]\d+)?\.vmdk$).*\.vmdk$'; 'Snapshot disks' = '-\d{6}(-[sf]\d+)?\.vmdk$'; 'Snapshot state and memory' = '\.(vmsn|vmsd)$|Snapshot\d+\.vmem$'; 'Memory of the running or suspended VM' = '(?<!Snapshot\d+)\.(vmem|vmss)$' }
$sum = [ordered]@{}; $rest = $files
foreach ($k in $kinds.Keys) { $m = @($rest | Where-Object { $_.Name -match $kinds[$k] }); $sum[$k] = ($m | Measure-Object Length -Sum).Sum; $names = @($m | ForEach-Object FullName); $rest = @($rest | Where-Object { $names -notcontains $_.FullName }) }
$sum['Other files'] = ($rest | Measure-Object Length -Sum).Sum
$total = [double](($files | Measure-Object Length -Sum).Sum); $copy = $total - [double]$sum['Memory of the running or suspended VM']
$snaps = 0; $vmsd = @($files | Where-Object Extension -eq '.vmsd' | Select-Object -First 1); if ($vmsd) { foreach ($l in [IO.File]::ReadAllLines($vmsd[0].FullName)) { if ($l -match 'snapshot\.numSnapshots\s*=\s*"(\d+)"') { $snaps = [int]$Matches[1] } } }
# A disk outside the folder would be shared between original and copy. That must never happen.
$out = @($conf | Where-Object { $_ -match '\.(vmdk|iso|flp|nvram)"' -and $_ -match '"([A-Za-z]:|\\\\|/)' } | ForEach-Object { $_.Trim() })
foreach ($f in $files | Where-Object { $_.Extension -eq '.vmdk' -and $_.Length -lt 64KB }) { $out += @([IO.File]::ReadAllLines($f.FullName) | Where-Object { $_ -match '^(parentFileNameHint|RW |RDONLY ).*"([A-Za-z]:|\\\\|/)' } | ForEach-Object { "$($f.Name): $($_.Trim())" }) }
$bad = @($out | Where-Object { $_ -match '\.vmdk"' }); $iso = @($out | Where-Object { $_ -notmatch '\.vmdk"' })
$d = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$($TargetDrive.TrimEnd(':')):'"; $ram = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory
$own = $dir.Substring(0, 1) -eq $TargetDrive.Substring(0, 1); $need = $copy / 1GB + 40; $free = if ($d) { $d.FreeSpace / 1GB } else { 0 }

$t = @("Virtual machine: $(Conf 'displayName')", "Folder: $dir", "State: $(if ($running) { 'running, or open in VMware Workstation' } elseif (@($files | Where-Object Extension -eq '.vmss')) { 'SUSPENDED: start it and shut it down before copying' } else { 'switched off' })", '')
foreach ($k in $sum.Keys) { $t += "{0,-40} {1,8} GB" -f $k, (Gb ([double]$sum[$k])) }
$t += "{0,-40} {1,8} GB" -f 'Whole folder', (Gb $total)
$t += @('', "Snapshots: $snaps", "Memory of the VM: $(Conf 'memsize') MB, host $(Gb $ram) GB", "Encrypted: $(if ((Conf 'encryption.keySafe') -or (Conf 'vtpm.present') -eq 'TRUE') { 'YES: tell us before copying' } else { 'no' })",
    "Machine ID on copying: $(if ((Conf 'uuid.action')) { "fixed to '$(Conf 'uuid.action')': tell us before copying" } else { 'VMware asks, answer: I copied it' })",
    "Network: $((($conf | Where-Object { $_ -match '^ethernet\d+\.connectionType' }) -replace '.*"(.*)".*', '$1') -join ', ')",
    "Disks outside the folder: $(if ($bad) { 'YES: DO NOT COPY, tell us' } else { 'none' })")
$t += $bad; if ($iso) { $t += 'Image files outside the folder (harmless):'; $t += $iso }
$t += @('', "Space on $($TargetDrive): for the test", ("{0,-40} {1,8} GB" -f 'Copy of the folder', (Gb $copy)), ("{0,-40} {1,8} GB" -f 'Growth of the copy, with its snapshot', 15), ("{0,-40} {1,8} GB" -f 'Memory file of the copy', 8),
    ("{0,-40} {1,8} GB" -f 'Backup', 2), ("{0,-40} {1,8} GB" -f 'Reserve', 15), ("{0,-40} {1,8} GB" -f 'Needed', ([math]::Ceiling($need))), ("{0,-40} {1,8} GB" -f 'Free now', ([math]::Floor($free))),
    "Result: $(if ($free -ge $need) { "ENOUGH, $([math]::Floor($free - $need)) GB more than needed" } else { "NOT ENOUGH, $([math]::Ceiling($need - $free)) GB missing" })$(if ($own) { ". The original is on the same drive and can still grow" })")
$file = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'zentriq-vm-size.txt'
$t | ForEach-Object { Write-Host $_ }; [IO.File]::WriteAllLines($file, [string[]]$t, $utf8); Write-Host "`r`nNothing was changed. Report: $file"
