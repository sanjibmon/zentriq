# Zentriq: is an update really installed on this computer? Changes nothing.
# Start PowerShell as administrator on the computer that Zentriq shows as updated, then for example:
#   .\Check-Updates.ps1 KB5143580, KB5137282
# Without numbers it only lists what Windows has installed.
param([string[]] $Kb = @())
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$os = Get-CimInstance Win32_OperatingSystem
"${env:COMPUTERNAME}: $($os.Caption), build $($cv.CurrentBuildNumber).$($cv.UBR), last start $($os.LastBootUpTime)"
# Two independent lists: what Windows has installed, and the history of Windows Update.
$fix = @(Get-CimInstance Win32_QuickFixEngineering)
$history = @()
try {
    $s = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher(); $n = $s.GetTotalHistoryCount()
    if ($n -gt 0) { $history = @($s.QueryHistory(0, $n) | Where-Object { $_.Operation -eq 1 -and $_.ResultCode -in 2, 3 }) }
} catch { 'The history of Windows Update cannot be read.' }
''
'Installed according to Windows:'
$fix | Sort-Object { $_.InstalledOn } -Descending | ForEach-Object { "  $($_.HotFixID)  $($_.Description)  $(if ($_.InstalledOn) { $_.InstalledOn.ToString('yyyy-MM-dd') })" }
if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') { ''; 'A restart is pending. Updates waiting for it are not finished yet.' }
foreach ($k in @($Kb | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { $_ })) {
    $id = 'KB' + ($k -replace '(?i)^kb', '')
    $a = @($fix | Where-Object HotFixID -eq $id).Count -gt 0
    $b = @($history | Where-Object { $_.Title -match "$id\b" }).Count -gt 0
    ''
    if ($a) { "${id}: INSTALLED" }
    elseif ($b) { "${id}: Windows Update installed it once; Windows does not list it now. Probably replaced by a newer update." }
    else { "${id}: NOT FOUND. Not installed, or replaced by a newer update. Compare the build number above with the one in Microsoft's article for $id." }
}
