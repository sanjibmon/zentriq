# Asks Windows itself: what does DISM answer when an update of Windows Server 2016 is installed on this Windows?
# Same search, same choice and same DISM command as acceptance test T106 and the agent. Only for disposable machines.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for the disposable GitHub machines.' }
$os = Get-CimInstance Win32_OperatingSystem; "$($os.Caption) $($os.Version)"
function Packages { @(dism.exe /Online /English /Get-Packages /Format:Table | Where-Object { $_ -match '^Package_|^Microsoft-' } | ForEach-Object { ($_ -split '\|')[0].Trim() + ' | ' + ($_ -split '\|')[1].Trim() }) }
$page = Invoke-WebRequest 'https://www.catalog.update.microsoft.com/Search.aspx?q=Servicing%20Stack%20Update%20Windows%20Server%202016%20x64' -UseBasicParsing
$html = $page.Content
$ids = @([regex]::Matches($html, 'goToDetails\("([0-9a-fA-F-]{36})"\)') | ForEach-Object { $_.Groups[1].Value.ToLower() } | Select-Object -Unique)
$all = foreach ($c in $ids) {
    $m = [regex]::Match($html, "id=`"$c`_size`"[^>]*>\s*([0-9.,]+)\s*(KB|MB|GB)", 'IgnoreCase')
    $t = [regex]::Match($html, "id=['`"]$c`_link['`"][^>]*>\s*([^<]+?)\s*</a>", 'IgnoreCase')
    [pscustomobject]@{ Id = $c; Mb = $(if ($m.Success) { [double]($m.Groups[1].Value -replace ',', '') * @{ KB = 0.001; MB = 1; GB = 1000 }[$m.Groups[2].Value.ToUpper()] } else { 9999 }); Title = $t.Groups[1].Value }
}
foreach ($u in @($all | Sort-Object Mb | Select-Object -First 2)) {
    "=== $($u.Id), $($u.Mb) MB: $($u.Title)"
    $body = "updateIDs=" + [uri]::EscapeDataString("[{`"size`":0,`"languages`":`"`",`"uidInfo`":`"$($u.Id)`",`"updateID`":`"$($u.Id)`"}]")
    $d = (Invoke-WebRequest 'https://www.catalog.update.microsoft.com/DownloadDialog.aspx' -Method Post -Body $body -ContentType 'application/x-www-form-urlencoded' -UseBasicParsing).Content
    $url = [regex]::Match($d, "https?://[^'`"]+\.(msu|cab)").Value
    if (-not $url) { 'no file'; continue }
    $dir = New-Item -ItemType Directory -Force "$env:RUNNER_TEMP\dism\$($u.Id)"; $file = Join-Path $dir (Split-Path $url -Leaf)
    Invoke-WebRequest $url -OutFile $file; $sig = Get-AuthenticodeSignature $file
    "File $(Split-Path $file -Leaf), signature $($sig.Status)"
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Microsoft') { throw 'not signed by Microsoft' }
    $before = Packages
    $p = Start-Process dism.exe -ArgumentList "/Online /Add-Package /PackagePath:`"$file`" /Quiet /NoRestart" -Wait -PassThru -NoNewWindow
    "Exit code, same command as the agent: {0} (0x{0:X8})" -f $p.ExitCode
    $after = Packages; $diff = @(Compare-Object $before $after)
    "Packages before $($before.Count), after $($after.Count), different $($diff.Count)"; $diff | ForEach-Object { "  $($_.SideIndicator) $($_.InputObject)" }
    '--- the same, with its text'; dism.exe /Online /English /Add-Package /PackagePath:$file /NoRestart | Where-Object { $_.Trim() -and $_ -notmatch '^\[=' }; "Exit code $LASTEXITCODE"
    '--- last lines of dism.log'; Get-Content C:\Windows\Logs\DISM\dism.log -Tail 400 | Select-String 'applicab|not appl|0x800f|Error|Warning' | Select-Object -Last 12 | ForEach-Object { "$_" }
}
exit 0
