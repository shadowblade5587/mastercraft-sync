# Builds and runs the inbox tests (Core.cs + Inbox.cs + tests\InboxTest.cs). Nothing here touches the real settings or WoW folder.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force out | Out-Null
& $csc /nologo /target:exe /platform:anycpu /codepage:65001 /out:out\inbox-test.exe /r:System.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll src\Core.cs src\Inbox.cs tests\InboxTest.cs
if ($LASTEXITCODE) { exit 1 }
& .\out\inbox-test.exe
$code = $LASTEXITCODE
# read-only: does the real WoW Forever count as running right now?
if (Test-Path 'D:\World of Warcraft\_forever_') { & .\out\inbox-test.exe --wow 'D:\World of Warcraft\_forever_'; Get-Process -Name Wow -ErrorAction SilentlyContinue | Select-Object -First 1 Id, Path | Format-List }
Remove-Item out\inbox-test.exe -ErrorAction SilentlyContinue
exit $code
