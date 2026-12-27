# Signs one file and gives the signature a time stamp. build.ps1 uses it for the app, and Inno Setup calls it for the
# uninstaller and the setup. It needs nothing but Windows. MC_SIGN_THUMBPRINT names the certificate (see build.ps1);
# this script never sees a key or a password. With MC_SIGN_LOG (a file) it adds one line there for every signed file.
param([Parameter(Mandatory = $true)][string]$Path)
$ErrorActionPreference = 'Stop'
try {
    $thumb = $env:MC_SIGN_THUMBPRINT
    if ($thumb -notmatch '^[0-9A-Fa-f]{40}$') { throw 'MC_SIGN_THUMBPRINT must be the 40 character thumbprint of the certificate' }
    $cert = Get-Item "Cert:\CurrentUser\My\$thumb"
    $file = (Resolve-Path -LiteralPath $Path).ProviderPath
    # the server of the time stamp may be busy for a moment
    for ($try = 1; ; $try++) {
        $why = ''
        try {
            $null = Set-AuthenticodeSignature -LiteralPath $file -Certificate $cert -HashAlgorithm SHA256 -IncludeChain NotRoot -TimestampServer 'http://time.certum.pl'
            # read again from the file: that is what counts
            $s = Get-AuthenticodeSignature -LiteralPath $file
            if (-not $s.SignerCertificate -or $s.SignerCertificate.Thumbprint -ne $thumb) { $why = 'it has no signature of this certificate' }
            elseif (-not $s.TimeStamperCertificate) { $why = 'it has no time stamp' }
        } catch { $why = "$_" }
        if (-not $why) { break }
        if ($try -ge 3) { throw "Signing $file failed: $why" }
        Start-Sleep -Seconds 3
    }
    if ($env:MC_SIGN_LOG) {
        $i = Get-Item -LiteralPath $file
        $line = '{0:yyyy-MM-dd HH:mm:ss} | {1} | version {2} | {3} bytes | SHA-256 {4} | {5}, time stamp by {6}' -f (Get-Date), $i.Name, "$($i.VersionInfo.ProductVersion)".Trim(), $i.Length, (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash, $s.Status, $s.TimeStamperCertificate.GetNameInfo('SimpleName', $false)
        [IO.File]::AppendAllText($env:MC_SIGN_LOG, $line + "`r`n")
    }
    Write-Host "signed: $file"
    exit 0
}
catch { Write-Host "$_"; exit 1 }
