<#
.SYNOPSIS
  Encrypts and opens the unpublished test installer. The repository is public, so a build artifact could be downloaded by anybody;
  without the key, which is not in the repository, it is useless.

.EXAMPLE
  .\TestBuild.ps1 open -File .\Zentriq-Setup-x64.exe.enc -Key .\test-build-key.xml
#>
param([Parameter(Mandatory, Position = 0)] [ValidateSet('protect', 'open')] [string] $Command, [Parameter(Mandatory)] [string] $File, [Parameter(Mandatory)] [string] $Key)
$ErrorActionPreference = 'Stop'
$File = (Resolve-Path $File).Path
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
$rsa.FromXmlString([IO.File]::ReadAllText((Resolve-Path $Key).Path))
$aes = [Security.Cryptography.Aes]::Create(); $aes.KeySize = 256

if ($Command -eq 'protect') {
    $aes.GenerateKey(); $aes.GenerateIV()
    # Key, start value and checksum of the installer, readable only with the private key.
    $sum = Get-FileHash $File -Algorithm SHA256
    $bytes = New-Object byte[] 32; for ($i = 0; $i -lt 32; $i++) { $bytes[$i] = [Convert]::ToByte($sum.Hash.Substring(2 * $i, 2), 16) }
    $head = $rsa.Encrypt([byte[]]($aes.Key + $aes.IV + $bytes), $true)
    $in = [IO.File]::OpenRead($File); $out = [IO.File]::Create("$File.enc")
    try {
        $out.Write($head, 0, $head.Length)
        $c = New-Object Security.Cryptography.CryptoStream $out, $aes.CreateEncryptor(), 'Write'
        $in.CopyTo($c, 1MB); $c.Dispose()
    } finally { $in.Dispose(); $out.Dispose() }
    Write-Host "SHA-256 of the installer: $($sum.Hash)"
} else {
    $target = $File -replace '\.enc$', ''; if ($target -eq $File) { throw 'The file name must end with .enc.' }
    $in = [IO.File]::OpenRead($File); $out = [IO.File]::Create($target)
    try {
        $head = New-Object byte[] ($rsa.KeySize / 8); [void]$in.Read($head, 0, $head.Length)
        $plain = $rsa.Decrypt($head, $true)
        $aes.Key = [byte[]]$plain[0..31]; $aes.IV = [byte[]]$plain[32..47]
        $c = New-Object Security.Cryptography.CryptoStream $in, $aes.CreateDecryptor(), 'Read'
        $c.CopyTo($out, 1MB); $c.Dispose()
    } finally { $in.Dispose(); $out.Dispose() }
    $want = ([BitConverter]::ToString([byte[]]$plain[48..79])) -replace '-', ''
    if ((Get-FileHash $target -Algorithm SHA256).Hash -ne $want) { Remove-Item $target; throw 'The installer is damaged or was changed. It has been deleted.' }
    Write-Host "Opened and checked: $target"
}
