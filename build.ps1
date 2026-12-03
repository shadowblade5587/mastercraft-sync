# Builds Mastercraft Sync with the C# compiler that ships with Windows (.NET Framework 4.x): one small exe, nothing to install.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force out | Out-Null
$refs = '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.Core.dll'
$res = '/resource:fonts\Cinzel-Bold.ttf,Cinzel-Bold.ttf', '/resource:fonts\AlegreyaSans-Regular.ttf,AlegreyaSans-Regular.ttf', '/resource:fonts\AlegreyaSans-Bold.ttf,AlegreyaSans-Bold.ttf'
# 1) a first build only to draw the shield icon
& $csc /nologo /target:winexe /optimize+ /out:out\icon-tool.exe @refs @res 'src\*.cs'
if ($LASTEXITCODE) { exit 1 }
$p = Start-Process -FilePath out\icon-tool.exe -ArgumentList '--make-icon', "$PSScriptRoot\out\app.ico" -Wait -PassThru
Remove-Item out\icon-tool.exe
# 2) the real build, with the icon in the exe and in the resources (tray)
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /win32icon:out\app.ico /win32manifest:app.manifest /out:out\MastercraftSync-Setup.exe @refs @res /resource:out\app.ico,app.ico 'src\*.cs'
if ($LASTEXITCODE) { exit 1 }
Get-Item out\* | Select-Object Name, Length
