# Builds Mastercraft Sync:
#   out\MastercraftSync.exe        the app (the C# compiler that ships with Windows, .NET Framework 4.x)
#   out\MastercraftSync-Setup.exe  the installer (Inno Setup 6.7.3, installer\setup.iss), which also installs
#                                  the fonts (fonts\*.ttf) next to the app
#   .\build.ps1             both
#   .\build.ps1 -AppOnly    only the app
#   .\build.ps1 -SetupOnly  only the installer, around the out\MastercraftSync.exe that is already there
# The version comes from one place: Version in src\Core.cs. The build stops if the other places differ.
# Code signing (optional): set MC_SIGN_THUMBPRINT to the SHA-1 thumbprint of a code signing certificate that Windows can
# use right now (for a certificate in the cloud: log in to its desktop app first). This script never sees a key or a
# password. The app, the setup and its uninstaller are then signed and time-stamped. Without it all is built unsigned.
param([switch]$AppOnly, [switch]$SetupOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force out | Out-Null
$app = 'out\MastercraftSync.exe'; $setup = 'out\MastercraftSync-Setup.exe'
# first of all: when the build stops, no file of an earlier one is left that could be taken for the new one
Remove-Item $setup -ErrorAction SilentlyContinue
if (-not $SetupOnly) { Remove-Item $app -ErrorAction SilentlyContinue }

# one version for everything
$ver = [regex]::Match((Get-Content src\Core.cs -Raw), 'public static string Version = "([0-9]+\.[0-9]+\.[0-9]+)"').Groups[1].Value
if (-not $ver) { throw "Version not found in src\Core.cs" }
$prog = Get-Content src\Program.cs -Raw
$man = Get-Content app.manifest -Raw
$py = Get-Content linux\mastercraft-sync.py -Raw
if ($prog -notmatch [regex]::Escape("AssemblyVersion(""$ver.0"")") -or $prog -notmatch [regex]::Escape("AssemblyFileVersion(""$ver.0"")") -or $prog -notmatch [regex]::Escape("AssemblyInformationalVersion(""$ver"")") -or $man -notmatch [regex]::Escape("version=""$ver.0""") -or $py -notmatch [regex]::Escape("VERSION = ""$ver""")) {
    throw "Version $ver of src\Core.cs differs from src\Program.cs, app.manifest or linux\mastercraft-sync.py"
}

$thumb = $env:MC_SIGN_THUMBPRINT
if ($thumb) {
    if ($thumb -notmatch '^[0-9A-Fa-f]{40}$') { throw 'MC_SIGN_THUMBPRINT must be the 40 character thumbprint of the certificate' }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $signtool) { throw 'signtool.exe not found (Windows SDK, "Signing Tools for Desktop Apps")' }
    # /td must come after /tr, else the time stamp is SHA-1
    $signArgs = 'sign', '/sha1', $thumb, '/fd', 'sha256', '/tr', 'http://time.certum.pl', '/td', 'sha256', '/d', 'Mastercraft Sync'
}
function Sign-File($path) {
    if (-not $thumb) { return }
    & $signtool @signArgs (Resolve-Path $path).Path
    if ($LASTEXITCODE) { throw "Signing $path failed" }
}

if (-not $SetupOnly) {
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $refs = '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Core.dll'
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu /highentropyva+ /subsystemversion:6.00 /win32icon:app.ico /win32manifest:app.manifest /out:$app @refs 'src\*.cs'
    if ($LASTEXITCODE) { exit 1 }
    Sign-File $app
}

if (-not $AppOnly) {
    if (-not (Test-Path $app)) { throw "$app is missing" }
    $v = (Get-Item $app).VersionInfo
    if ($v.FileVersion -ne "$ver.0" -or $v.ProductVersion -ne $ver) { throw "$app is version $($v.ProductVersion), but the source is $ver" }
    if ($SetupOnly -and (Get-AuthenticodeSignature $app).Status -ne 'Valid') { Sign-File $app }
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found. The releases are built with 6.7.3; version 7 does not work here" }
    $isArgs = @('/Q', "/DAppVer=$ver")
    # Inno puts a quote where $q is and the file name, already in quotes, where $f is. No real quote may be in this
    # argument: Windows PowerShell passes it on wrongly and ISCC stops.
    if ($thumb) {
        $q = $signArgs | ForEach-Object { if ($_ -match '\s') { '$q' + $_ + '$q' } else { $_ } }
        $isArgs += '/DSIGN', ('/Smcsign=$q' + $signtool + '$q ' + ($q -join ' ') + ' $f')
    }
    & $iscc @isArgs installer\setup.iss
    if ($LASTEXITCODE) { exit 1 }
}

if ($thumb) {
    foreach ($f in $app, $setup) {
        if (-not (Test-Path $f)) { continue }
        & $signtool verify /pa /tw $f
        if ($LASTEXITCODE) { throw "The signature or the time stamp of $f is not valid" }
    }
}

Get-Item $app, $setup -ErrorAction SilentlyContinue | ForEach-Object {
    [pscustomobject]@{ Name = $_.Name; Version = $_.VersionInfo.ProductVersion.Trim(); Length = $_.Length; SHA256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
}
