# Builds Mastercraft Sync:
#   out\MastercraftSync.exe        the app (C# compiler that ships with Windows, .NET Framework 4.x)
#   out\MastercraftSync-Setup.exe  the installer (Inno Setup 6.3 or newer, installer\setup.iss), which also installs
#                                  the fonts (fonts\*.ttf) next to the app
#   .\build.ps1             both
#   .\build.ps1 -AppOnly    only the app (CI: the app is signed before it goes into the installer)
#   .\build.ps1 -SetupOnly  only the installer, around the out\MastercraftSync.exe that is already there
# The version comes from one place: Version in src\Core.cs. The build stops if the other places differ.
# Code signing (optional): set MC_SIGN_CMD to a signing command line with a bare $f where the file goes
# (the build adds the quotes), for example
#   signtool sign /fd sha256 /tr http://timestamp.example /td sha256 /f cert.pfx /p ... $f
# Then the app, the setup and its uninstaller are all signed. Without it everything is built unsigned.
param([switch]$AppOnly, [switch]$SetupOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force out | Out-Null

# one version for everything
$ver = [regex]::Match((Get-Content src\Core.cs -Raw), 'public static string Version = "([0-9]+\.[0-9]+\.[0-9]+)"').Groups[1].Value
if (-not $ver) { throw "Version not found in src\Core.cs" }
$prog = Get-Content src\Program.cs -Raw
$man = Get-Content app.manifest -Raw
if ($prog -notmatch [regex]::Escape("AssemblyVersion(""$ver.0"")") -or $prog -notmatch [regex]::Escape("AssemblyInformationalVersion(""$ver"")") -or $man -notmatch [regex]::Escape("version=""$ver.0""")) {
    throw "Version $ver of src\Core.cs differs from src\Program.cs or app.manifest"
}

$sign = $env:MC_SIGN_CMD
function Sign-File($path) {
    if (-not $sign) { return }
    $cmd = $sign.Replace('$f', '"' + (Resolve-Path $path).Path + '"')
    $p = Start-Process -FilePath $env:ComSpec -ArgumentList '/c', $cmd -Wait -PassThru -NoNewWindow
    if ($p.ExitCode) { throw "Signing $path failed" }
}

if (-not $SetupOnly) {
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    Remove-Item out\MastercraftSync.exe -ErrorAction SilentlyContinue
    $refs = '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Core.dll'

    # 1) a developer build only to draw the shield icon (never shipped)
    & $csc /nologo /target:winexe /optimize+ /define:DEVTOOLS /out:out\icon-tool.exe @refs 'src\*.cs'
    if ($LASTEXITCODE) { exit 1 }
    Start-Process -FilePath out\icon-tool.exe -ArgumentList '--make-icon', "$PSScriptRoot\out\app.ico" -Wait | Out-Null
    Remove-Item out\icon-tool.exe

    # 2) the app: the icon in the exe and in its resources (tray); no other embedded files
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu /win32icon:out\app.ico /win32manifest:app.manifest /out:out\MastercraftSync.exe @refs /resource:out\app.ico,app.ico 'src\*.cs'
    if ($LASTEXITCODE) { exit 1 }
    Sign-File out\MastercraftSync.exe
}

if (-not $AppOnly) {
    if (-not (Test-Path out\MastercraftSync.exe)) { throw "out\MastercraftSync.exe is missing" }
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found" }
    Remove-Item out\MastercraftSync-Setup.exe -ErrorAction SilentlyContinue
    $isArgs = @('/Q', "/DAppVer=$ver")
    # Inno puts the file name, already in quotes, where $f is
    if ($sign) { $isArgs += '/DSIGN'; $isArgs += ('/Smcsign=' + $sign) }
    & $iscc @isArgs installer\setup.iss
    if ($LASTEXITCODE) { exit 1 }
}

Get-Item out\MastercraftSync.exe, out\MastercraftSync-Setup.exe -ErrorAction SilentlyContinue | ForEach-Object {
    [pscustomobject]@{ Name = $_.Name; Version = $_.VersionInfo.ProductVersion; Length = $_.Length; SHA256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
}
