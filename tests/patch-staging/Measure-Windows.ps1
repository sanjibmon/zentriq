# Asks Windows itself how it answers when update files are installed: one that does not fit, one that fits, the same again.
# No Zentriq involved. Only for the disposable GitHub machines. Basis of the rules in PatchStaging.cs.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for the disposable GitHub machines.' }
$os = Get-CimInstance Win32_OperatingSystem; $build = [int]$os.BuildNumber; "$($os.Caption) $($os.Version)"
$work = New-Item -ItemType Directory -Force "$env:RUNNER_TEMP\upd"
function Packages { @(dism.exe /Online /English /Get-Packages /Format:Table | Where-Object { $_ -match '^\S+~\S+ *\|' } | ForEach-Object { $p = $_ -split '\|'; "$($p[0].Trim()) | $($p[1].Trim())" }) }
function Cbs { @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages' | ForEach-Object { "$($_.PSChildName) $($_.GetValue('CurrentState'))" }) }
function Catalog([string] $Query, [string] $Title, [string] $Not) {
    $html = (Invoke-WebRequest "https://www.catalog.update.microsoft.com/Search.aspx?q=$([uri]::EscapeDataString($Query))" -UseBasicParsing).Content
    [regex]::Matches($html, "id=['`"]([0-9a-f-]{36})_link['`"][^>]*>\s*([^<]+?)\s*</a>", 'IgnoreCase') | ForEach-Object { [pscustomobject]@{ Id = $_.Groups[1].Value; Title = [Net.WebUtility]::HtmlDecode($_.Groups[2].Value) } } |
        Where-Object { $_.Title -match $Title -and (-not $Not -or $_.Title -notmatch $Not) } | Sort-Object Title -Descending
}
function Get-Files($u) {
    $body = "updateIDs=" + [uri]::EscapeDataString("[{`"size`":0,`"languages`":`"`",`"uidInfo`":`"$($u.Id)`",`"updateID`":`"$($u.Id)`"}]")
    $d = (Invoke-WebRequest 'https://www.catalog.update.microsoft.com/DownloadDialog.aspx' -Method Post -Body $body -ContentType 'application/x-www-form-urlencoded' -UseBasicParsing).Content
    $dir = New-Item -ItemType Directory -Force "$work\$($u.Id)"
    foreach ($url in ([regex]::Matches($d, "https?://[^'`"]+\.(msu|cab)") | ForEach-Object Value | Select-Object -Unique)) {
        $f = Join-Path $dir (Split-Path $url -Leaf); Invoke-WebRequest $url -OutFile $f
        $sig = Get-AuthenticodeSignature $f; if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Microsoft') { throw "$f is not signed by Microsoft" }
        Write-Host "  $(Split-Path $f -Leaf) $([math]::Round((Get-Item $f).Length / 1MB, 1)) MB"; $f
    }
}
function Try-It([string] $What, [string] $Exe, [string] $Arguments, [string] $Log) {
    $b = Packages; $c = Cbs; $t = Get-Date
    $p = Start-Process $Exe -ArgumentList $Arguments -Wait -PassThru -WindowStyle Hidden
    $a = Packages; $d = @(Compare-Object $b $a); $dc = @(Compare-Object $c (Cbs))
    "--- ${What}: exit {0} (0x{0:X8}), {1:n0} s, packages changed {2}, registry changed {3}" -f $p.ExitCode, ((Get-Date) - $t).TotalSeconds, $d.Count, $dc.Count
    $d | Select-Object -First 6 | ForEach-Object { "    $($_.SideIndicator) $($_.InputObject)" }
    if ($Log -and (Test-Path $Log)) { Select-String $Log -Pattern '0x800f|not applicable|already installed|CurrentState|does not support' | Select-Object -Last 5 | ForEach-Object { '    log: ' + $_.Line.Substring(0, [math]::Min(230, $_.Line.Length)) } }
}
function Both([string] $Name, [string[]] $Files) {
    $i = 0
    foreach ($round in 'first', 'again') {
        $i++; $target = if ($Files.Count -gt 1) { Split-Path $Files[0] } else { $Files[0] }; $log = "$work\$([guid]::NewGuid()).log"
        if ($build -lt 26100) { foreach ($f in $Files) { Try-It "$Name, wusa, $round" 'wusa.exe' "`"$f`" /quiet /norestart" } }
        else { Try-It "$Name, DISM, $round" 'dism.exe' "/Online /English /Add-Package /PackagePath:`"$target`" /Quiet /NoRestart /LogPath:`"$log`"" $log }
    }
}
"=== does not fit: update of Windows Server 2016"
$u = Catalog 'Servicing Stack Update Windows Server 2016 x64' 'Server 2016.*x64' | Select-Object -First 1; $u.Title
Both 'does not fit' @(Get-Files $u)
if ($build -ge 26100) { Try-It 'does not fit, wusa' 'wusa.exe' "`"$((Get-ChildItem "$work\$($u.Id)" -Filter *.msu)[0].FullName)`" /quiet /norestart" }
"=== fits: .NET Framework"
$ver = if ($build -lt 26100) { '21H2' } else { '24H2' }
$list = @(Catalog "Cumulative Update .NET Framework Microsoft server operating system version $ver x64" "^\d{4}-\d\d Cumulative Update for .NET Framework.*server operating system.*$ver.*x64" 'Preview|ARM64')
$list | Select-Object -First 5 | ForEach-Object { "  listed: $($_.Title)" }
if ($list.Count) { $u = $list[0]; "chosen: $($u.Title)"; Both '.NET newest' @(Get-Files $u) }
if ($list.Count -gt 1) { $u = $list[-1]; "older: $($u.Title)"; Both '.NET older' @(Get-Files $u) }
"=== fits: the monthly update of Windows"
$list = @(Catalog "Cumulative Update Microsoft server operating system version $ver x64" "^\d{4}-\d\d.*(Cumulative|Security) Update for Microsoft server operating system.*$ver.*x64" 'Preview|ARM64|\.NET|Dynamic|Hotpatch')
$list | Select-Object -First 3 | ForEach-Object { "  listed: $($_.Title)" }
"installed: 10.0.$build.$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR)"
if ($list.Count) {
    $u = $list[0]; "chosen: $($u.Title)"; $files = @(Get-Files $u)
    foreach ($round in 'first', 'again') { foreach ($f in $files) { Try-It "monthly, $(Split-Path $f -Leaf), wusa, $round" 'wusa.exe' "`"$f`" /quiet /norestart" } }
}
exit 0
