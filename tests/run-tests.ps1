# Builds and runs the app tests (Core.cs + Inbox.cs + tests\*.cs). Nothing here touches the real settings or WoW folder.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force out | Out-Null
& $csc /nologo /target:exe /platform:anycpu /codepage:65001 /out:out\inbox-test.exe /r:System.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll src\Core.cs src\Inbox.cs tests\InboxTest.cs tests\CoreTest.cs
if ($LASTEXITCODE) { exit 1 }
# a stand-in for the game: a program that only waits
[IO.File]::WriteAllText("$PWD\out\wow-stub.cs", 'static class W { static void Main() { System.Threading.Thread.Sleep(120000); } }')
& $csc /nologo /target:winexe /out:out\wow-stub.exe out\wow-stub.cs
if ($LASTEXITCODE) { exit 1 }
# the three parts do not need each other: they run at the same time
$runs = foreach ($part in 'inbox', 'core', 'flow') {
    $p = Start-Process .\out\inbox-test.exe -ArgumentList '--part', $part -NoNewWindow -PassThru -RedirectStandardOutput "out\test-$part.txt"
    $null = $p.Handle # keeps the exit code readable
    [pscustomobject]@{ Name = $part; Proc = $p }
}
$code = 0
foreach ($r in $runs) {
    $r.Proc.WaitForExit()
    Get-Content "out\test-$($r.Name).txt"; Remove-Item "out\test-$($r.Name).txt"
    if ($r.Proc.ExitCode -ne 0) { $code = 1 }
}
Remove-Item out\inbox-test.exe, out\wow-stub.exe, out\wow-stub.cs -ErrorAction SilentlyContinue
exit $code
