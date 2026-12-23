# End-to-end test of the installer: install, update, "Start with Windows", another folder, uninstall.
# It builds the app and installer\setup.iss from this source under ANOTHER identity (name, exe, AppId, signal names,
# settings folder, site address on 127.0.0.1), so a real Mastercraft Sync on this PC is never touched.
# Everything lives in a temp folder and is removed at the end. Needs Inno Setup 6, like build.ps1.
# Should an antivirus stop one of these new and unsigned test files, the test ends with "CRASH" and the reason. Leave it on.
#   .\tests\installer-test.ps1            run all
#   .\tests\installer-test.ps1 -Part 1    only the installs and updates (-Part 2: the rest); both can run at the same time
#   .\tests\installer-test.ps1 -Keep      keep the temp folder (logs of every setup run)
param([switch]$Keep, [int]$Part = 0)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding($true)
# the same names in every run, others for each part, so that the parts can run at the same time
$root = Join-Path ([IO.Path]::GetTempPath()) "mcs-setup-test-$Part"
$name = "MCS Test App $Part"; $exe = "MCSTestApp$Part"; $appId = "0D0D0D0D-1111-4222-8333-00000000000$Part"
$script:pass = 0; $script:fail = 0
# (on GitHub also as a note of the run, which everybody can read; the log needs an account there)
function Say-Fail([string]$what) { $script:fail++; Write-Host "  $what" -ForegroundColor Red; if ($env:GITHUB_ACTIONS) { Write-Host "::error::$what" } }
function Ok([bool]$c, [string]$what) { if ($c) { $script:pass++ } else { Say-Fail "FAIL: $what" } }

# ---- a tiny site on 127.0.0.1: answers {"ok":true} and remembers what was asked
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Net; using System.Net.Sockets; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public class McsMockSite {
    readonly TcpListener _l; public readonly int Port; public readonly List<string> Seen = new List<string>();
    public McsMockSite() { _l = new TcpListener(IPAddress.Loopback, 0); _l.Start(); Port = ((IPEndPoint)_l.LocalEndpoint).Port; new Thread(Loop) { IsBackground = true }.Start(); }
    void Loop() {
        while (true) {
            TcpClient c; try { c = _l.AcceptTcpClient(); } catch { return; }
            try { using (c) { var ns = c.GetStream(); var sb = new StringBuilder(); int b;
                while ((b = ns.ReadByte()) >= 0) { sb.Append((char)b); if (sb.Length > 3 && sb.ToString(sb.Length - 4, 4) == "\r\n\r\n") break; }
                lock (Seen) Seen.Add(sb.ToString());
                byte[] body = Encoding.ASCII.GetBytes("{\"ok\":true}");
                byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                ns.Write(head, 0, head.Length); ns.Write(body, 0, body.Length); ns.Flush(); } } catch { }
        }
    }
    public int Count(string path) { int n = 0; lock (Seen) foreach (string s in Seen) if (s.IndexOf(path, StringComparison.Ordinal) >= 0) n++; return n; }
    public void Stop() { _l.Stop(); }
}
public static class McsRights {
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int len);
    // the same question as Elevated in setup.iss
    public static bool Elevated() { IntPtr t; int kind, len; return OpenProcessToken(GetCurrentProcess(), 8, out t) && GetTokenInformation(t, 18, out kind, 4, out len) && kind == 2; }
}
'@
$first = $false; $only = New-Object Threading.Mutex($true, "Local\$exe.Test", [ref]$first)
if (-not $first) { throw 'this test is running already' }
$site = New-Object McsMockSite
# A setup that was started with "Run as administrator" never starts the app itself (SyncWasRunning in setup.iss).
$admin = [McsRights]::Elevated()

# ---- where things go
$startup = Join-Path ([Environment]::GetFolderPath('Startup', 'Create')) "$name.lnk"   # ('Create': a new user may not have the folder yet)
$menu = Join-Path ([Environment]::GetFolderPath('Programs', 'Create')) "$name.lnk"
$cfg = Join-Path ([Environment]::GetFolderPath('ApplicationData')) $name
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$oldKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$exe"
$newKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$appId}_is1"
$A = Join-Path $root 'App A'; $B = Join-Path $root 'App B Ünïcode'
$script:n = 0
# only the program itself: -Wait of Start-Process would also wait for the app that a setup starts
function Run-It([string]$file, [string[]]$arg) {
    $p = Start-Process $file -ArgumentList $arg -PassThru; $null = $p.Handle
    if (-not $p.WaitForExit(60000)) { & taskkill.exe /PID $p.Id /T /F | Out-Null; throw "$file does not end" }
    $p.ExitCode
}
function Setup-Run([string]$dir, [string[]]$more = @(), [string]$file = $setup) {
    $script:n++
    $a = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$root\setup-$($script:n).log`"") + $more
    if ($dir) { $a += "/DIR=`"$dir`"" }
    Run-It $file $a
}
# true once the file or folder is gone. (Not with Test-Path: for something that is just being deleted it ends with "Access is denied".)
function Gone([string]$p) {
    for ($i = 0; $i -lt 100; $i++) { if (-not ([IO.File]::Exists($p) -or [IO.Directory]::Exists($p))) { return $true }; Start-Sleep -Milliseconds 100 }
    $false
}
function Uninstall-Run([string]$dir) {
    $script:n++
    $rc = Run-It (Join-Path $dir 'unins000.exe') '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$root\uninstall-$($script:n).log`""
    # the uninstaller continues in a copy of itself: wait until it is through
    $null = Gone (Join-Path $dir 'unins000.exe')
    $rc
}
# "Removed all? No" in its log: the player would have read that something could not be removed
function Removed-All {
    for ($i = 0; $i -lt 100; $i++) {
        try { $s = [IO.File]::ReadAllText("$root\uninstall-$($script:n).log"); if ($s -match 'Log closed') { return ($s -match 'Removed all\? Yes') } } catch { }
        Start-Sleep -Milliseconds 100
    }
    $false
}
# the app is up once its single-instance signal exists
function Wait-App { for ($i = 0; $i -lt 100; $i++) { $m = $null; if ([Threading.Mutex]::TryOpenExisting("Local\$exe.Instance", [ref]$m)) { $m.Dispose(); Start-Sleep -Milliseconds 300; return }; Start-Sleep -Milliseconds 100 } }
# Shell.Application reads every letter of a path (WScript.Shell only those of the PC's old code page)
function Target([string]$lnk) { if (Test-Path $lnk) { $l = (New-Object -ComObject Shell.Application).Namespace((Split-Path $lnk)).ParseName((Split-Path $lnk -Leaf)).GetLink; "$($l.Path)|$($l.Arguments)" } else { '' } }
function Close-App { $e = $null; if ([Threading.EventWaitHandle]::TryOpenExisting("Local\$exe.Quit", [ref]$e)) { [void]$e.Set(); $e.Dispose() }; for ($i = 0; $i -lt 100 -and (App-Runs); $i++) { Start-Sleep -Milliseconds 100 } }
function App-Runs { $m = $null; if ([Threading.Mutex]::TryOpenExisting("Local\$exe.Instance", [ref]$m)) { $m.Dispose(); $true } else { $false } }
function Has-RunValue { $null -ne (Get-ItemProperty $run -Name $name -ErrorAction SilentlyContinue) }
function Write-Settings {
    # a linked PC: the token sealed for this Windows user, like the app does it
    Add-Type -AssemblyName System.Security
    $ent = [Text.Encoding]::UTF8.GetBytes("$name device token")
    $tok = [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('test-token'), $ent, 'CurrentUser'))
    New-Item -ItemType Directory -Force $cfg | Out-Null
    [IO.File]::WriteAllText((Join-Path $cfg 'settings.json'), "{`"Device`":`"0123456789abcdef0123456789abcdef`",`"Token`":`"$tok`",`"Accounts`":{}}", (New-Object Text.UTF8Encoding($false)))
}
function Clean-Up {
    Get-Process $exe -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" } | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item $startup, $menu -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty $run -Name $name -ErrorAction SilentlyContinue
    Remove-Item $oldKey, $newKey, $cfg -Recurse -Force -ErrorAction SilentlyContinue
}

try {
    Clean-Up; if (Test-Path $root) { Remove-Item $root -Recurse -Force }   # what a run that was broken off left behind
    # ---- the same source under the other identity
    New-Item -ItemType Directory -Force $root | Out-Null
    $copy = Join-Path $root 'src-copy'
    New-Item -ItemType Directory -Force $copy | Out-Null
    foreach ($d in 'src', 'installer', 'fonts', 'linux') { Copy-Item (Join-Path $repo $d) (Join-Path $copy $d) -Recurse }
    foreach ($f in 'build.ps1', 'app.manifest', 'app.ico', 'LICENSE') { Copy-Item (Join-Path $repo $f) $copy }
    function Set-Identity([string]$text) {
        $text.Replace('7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77', $appId).Replace('MastercraftSync', $exe).Replace('Mastercraft Sync', $name).
              Replace('Mastercraft.Sync', 'MCS.TestApp').Replace('https://getmastercraft.com', "http://127.0.0.1:$($site.Port)")
    }
    Get-ChildItem $copy -Recurse -File -Include *.cs, *.iss, *.ps1, *.manifest, *.txt | Where-Object { $_.Name -ne 'OFL.txt' } | ForEach-Object {
        [IO.File]::WriteAllText($_.FullName, (Set-Identity ([IO.File]::ReadAllText($_.FullName))), $utf8)
    }
    # the test app never looks for a real WoW folder
    $core = Join-Path $copy 'src\Core.cs'
    $t = [IO.File]::ReadAllText($core); $find = 'public static string Find()'
    if ($t.IndexOf($find) -lt 0) { throw 'WowFinder.Find not found' }
    [IO.File]::WriteAllText($core, $t.Replace($find, 'public static string Find() { return null; } static string FindReal()'), $utf8)
    foreach ($f in (Join-Path $copy 'installer\setup.iss'), (Join-Path $copy 'src\Program.cs')) {
        if ([IO.File]::ReadAllText($f) -match 'MastercraftSync|Mastercraft Sync|7CC8FC7E') { throw "the real identity is still in $f" }
    }
    $setup = Join-Path $copy "out\$exe-Setup.exe"
    function Build-Copy([string]$what, [string[]]$more = @()) {
        $sign = $env:MC_SIGN_THUMBPRINT; $env:MC_SIGN_THUMBPRINT = ''   # the test copy is never signed
        try { $log = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $copy 'build.ps1') @more | Out-String } finally { $env:MC_SIGN_THUMBPRINT = $sign }
        if (-not (Test-Path $setup)) { Write-Host $log; throw "$what failed" }
    }
    Build-Copy 'the test build'
    if ($Part -ne 1) {
        # and a setup like that of 1.3.4, whose uninstall log holds a hidden "--forget" (test 12)
        $new = Join-Path $root 'new'; New-Item -ItemType Directory $new | Out-Null; Move-Item $setup $new
        $iss = Join-Path $copy 'installer\setup.iss'
        $t = [IO.File]::ReadAllText($iss); $now = 'Filename: "{app}\replaces-an-entry-of-1.3.4"; Flags: skipifdoesntexist; RunOnceId: "McForget"'
        if ($t.IndexOf($now) -lt 0) { throw 'the entry that replaces the one of 1.3.4 was not found' }
        [IO.File]::WriteAllText($iss, $t.Replace($now, "Filename: `"{app}\$exe.exe`"; Parameters: `"--forget`"; Flags: runhidden waituntilterminated; RunOnceId: `"McForget`"").Replace('{#AppVer}', '1.3.4'), $utf8)
        Build-Copy 'the build of the 1.3.4 setup' '-SetupOnly'
        $setup134 = $setup; $setup = Join-Path $new "$exe-Setup.exe"
    }

    if ($Part -ne 2) {
        Write-Host '1. a new install'
        Ok ((Setup-Run $A) -eq 0) 'setup ends with 0'
        Ok (Test-Path "$A\$exe.exe") 'the app is there'
        Ok ((Test-Path "$A\fonts\Cinzel-Bold.ttf") -and (Test-Path "$A\LICENSE.txt")) 'fonts and licence are there'
        Ok ((Target $menu) -eq "$A\$exe.exe|") 'Start menu entry'
        Ok (-not (Test-Path $startup)) 'no Startup shortcut unless it was ticked'
        Ok (-not (Has-RunValue)) 'no Run value'
        Ok (Test-Path $newKey) 'one Apps entry'
        Ok (-not (Test-Path $cfg)) 'no settings folder made by the setup'

        Write-Host '2. an update keeps "Start with Windows" on'
        Copy-Item $menu $startup                       # what the switch in the app does
        Write-Settings
        $app = Start-Process "$A\$exe.exe" -ArgumentList '--tray' -PassThru; Wait-App
        Ok (-not $app.HasExited) 'the app runs'
        Ok ((Setup-Run '') -eq 0) 'setup ends with 0'
        Ok ($app.HasExited) 'the running app was closed'
        if ($admin) { Start-Sleep 2 } else { Wait-App }
        Ok ((App-Runs) -ne $admin) 'and started again after the silent update (as administrator: not started)'
        Close-App
        Ok ((Target $startup) -eq "$A\$exe.exe|--tray") "Startup shortcut kept, with the right target (is: $(Target $startup))"
        Ok (Test-Path "$cfg\settings.json") 'settings and link kept'

        Write-Host '3. an update keeps "Start with Windows" off'
        Remove-Item $startup -ErrorAction SilentlyContinue
        Ok ((Setup-Run '') -eq 0) 'setup ends with 0'
        Ok (Gone $startup) 'still off'
        Start-Sleep -Milliseconds 500
        Ok (-not (App-Runs)) 'an app that did not run is not started'

        Write-Host '4. the command line decides when it says so'
        Ok ((Setup-Run '' @('/TASKS="startup"')) -eq 0) 'setup ends with 0'
        Ok (Test-Path $startup) '/TASKS="startup" turns it on'
        Ok ((Setup-Run '' @('/TASKS=""')) -eq 0) 'setup ends with 0'
        Ok (Gone $startup) '/TASKS="" turns it off'

        Write-Host '5. an update from 1.3.1 to 1.3.3: old Run value and old Apps entry'
        if (-not (Test-Path $run)) { New-Item $run -Force | Out-Null }   # a new Windows user does not have this key yet
        New-ItemProperty $run -Name $name -Value "`"$A\$exe.exe`" --tray" -Force | Out-Null
        New-Item $oldKey -Force | Out-Null
        Ok ((Setup-Run '') -eq 0) 'setup ends with 0'
        Ok ((Target $startup) -eq "$A\$exe.exe|--tray") 'the old Run value becomes the Startup shortcut'
        Ok (-not (Has-RunValue)) 'the old Run value is gone'
        Ok (-not (Test-Path $oldKey)) 'the old Apps entry is gone'

        Write-Host '6. another folder'
        Set-Content (Join-Path $A 'my own file.txt') 'not ours'
        Ok ((Setup-Run $B) -eq 0) 'setup ends with 0'
        Ok (Test-Path "$B\$exe.exe") 'the app is in the new folder'
        Ok ((Gone "$A\$exe.exe") -and (Gone "$A\fonts") -and (Gone "$A\unins000.exe")) 'our files left the old folder'
        Ok (Test-Path (Join-Path $A 'my own file.txt')) 'a file that is not ours stays'
        Ok ((Target $startup) -eq "$B\$exe.exe|--tray") 'the Startup shortcut points to the new folder'
        Ok ((Target $menu) -eq "$B\$exe.exe|") 'the Start menu entry too'
        Ok ((Get-ItemProperty $newKey).'Inno Setup: App Path' -eq $B) 'the Apps entry too'
    }

    if ($Part -ne 1) {
        if ($Part -eq 2) { Ok ((Setup-Run $B @('/TASKS="startup"')) -eq 0) 'setup ends with 0'; Write-Settings }

        Write-Host '7. the same folder written another way: nothing of the new app is removed'
        $B2 = Join-Path $root 'APP B üNÏCODE'
        Ok ((Setup-Run $B2) -eq 0) 'setup ends with 0'
        Ok ((Test-Path "$B\$exe.exe") -and (Test-Path "$B\unins000.exe") -and (Test-Path "$B\fonts\OFL.txt")) 'the app is still there'
        Ok (@(Get-ChildItem $B -Filter 'mcsync-*').Count -eq 0) 'the marker file is gone'
        Ok ((Setup-Run $B) -eq 0) 'setup ends with 0'

        Write-Host '8. moved out of a folder that another program uses too'
        $S = Join-Path $root 'Shared'; New-Item -ItemType Directory $S | Out-Null
        foreach ($x in 'exe', 'dat') { Set-Content "$S\unins000.$x" 'the uninstaller of another program' }
        Ok ((Setup-Run $S) -eq 0) 'setup ends with 0'
        Ok ((Test-Path "$S\$exe.exe") -and (Test-Path "$S\unins001.exe")) 'the app is there, its uninstaller has its own name'
        Ok ((Setup-Run $B) -eq 0) 'setup ends with 0'
        Ok (((Get-ChildItem $S -Recurse | ForEach-Object Name) -join ' ') -eq 'unins000.dat unins000.exe') 'only our own files left the folder'
        Ok ((Get-Content "$S\unins000.exe") -eq 'the uninstaller of another program') 'the uninstaller of the other program is as it was'

        Write-Host '9. a setup that fails: the app that was closed for it runs again'
        $app = Start-Process "$B\$exe.exe" -ArgumentList '--tray' -PassThru; Wait-App
        $hold = [IO.File]::Open("$B\LICENSE.txt", 'Open', 'Read', 'None')     # a file nobody can replace
        try { $rc = Setup-Run '' } finally { $hold.Dispose() }
        Ok ($rc -ne 0) "setup says that it failed ($rc)"
        if ($admin) { Start-Sleep 2 } else { Wait-App }
        Ok ($app.HasExited -and ((App-Runs) -ne $admin)) 'the app runs again (as administrator: not started)'

        Write-Host '10. uninstall while it runs'
        if (-not (App-Runs)) { $null = Start-Process "$B\$exe.exe" -ArgumentList '--tray' -PassThru; Wait-App }
        Ok (App-Runs) 'the app runs'
        $before = $site.Count('/sync/unlink')
        Ok ((Uninstall-Run $B) -eq 0) 'uninstall ends with 0'
        Ok (-not (App-Runs)) 'the running app was closed'
        Ok (($site.Count('/sync/unlink') - $before) -eq 1) 'the PC was unlinked on the site, once'
        Ok (Gone $B) 'the folder is gone'
        Ok (Removed-All) 'the uninstaller says that all is removed'
        Ok (Gone $cfg) 'the settings are gone'
        Ok ((Gone $startup) -and (Gone $menu)) 'the shortcuts are gone'
        Ok (-not (Test-Path $newKey)) 'the Apps entry is gone'

        Write-Host '11. uninstall after an antivirus took the app away'
        Ok ((Setup-Run $B) -eq 0) 'setup ends with 0'
        Write-Settings
        $j = [IO.File]::ReadAllText("$cfg\settings.json")
        [IO.File]::WriteAllText("$cfg\settings.json", ($j -replace '"Token":"[^"]*"', '"Token":"bm90IGEga2V5"'))
        Ok ((Run-It "$B\$exe.exe" '--forget') -eq 2) 'a link key that Windows cannot open: the site was not told, and the app says so'
        [IO.File]::WriteAllText("$cfg\settings.json", $j)
        Remove-Item "$B\$exe.exe"
        Ok ((Uninstall-Run $B) -eq 0) 'uninstall ends with 0'
        Ok ((Gone $B) -and (Gone $cfg)) 'folder, settings and link key are gone all the same'
        Ok (Removed-All) 'the uninstaller says that all is removed'

        Write-Host '12. uninstall after an update from 1.3.4, whose log starts the app too: with damaged settings, and without the app'
        foreach ($gone in $false, $true) {
            Ok ((Setup-Run $B @() $setup134) -eq 0) 'the setup of 1.3.4 ends with 0'
            Ok ((Get-ItemProperty $newKey).DisplayVersion -eq '1.3.4') 'it is 1.3.4'
            Ok ((Setup-Run '') -eq 0) 'the update ends with 0'
            Ok ((Get-ItemProperty $newKey).DisplayVersion -ne '1.3.4') 'it is the new version'
            Write-Settings
            if ($gone) { Remove-Item "$B\$exe.exe" }
            else { Move-Item "$cfg\settings.json" "$cfg\settings.backup.json"; Set-Content "$cfg\settings.json" 'damaged' }
            $before = $site.Count('/sync/unlink')
            Ok ((Uninstall-Run $B) -eq 0) 'uninstall ends with 0'
            Ok (($site.Count('/sync/unlink') - $before) -eq [int](-not $gone)) "the PC was unlinked on the site: once, with the key of the copy (without the app: not)"
            Ok (Removed-All) 'the uninstaller says that all is removed'
            Ok ([IO.File]::ReadAllText("$root\uninstall-$($script:n).log") -notmatch '(?m)^.*Running Exec parameters: --forget') 'the hidden start from the log of 1.3.4 does not run'
            Ok (Gone $B) 'the folder is gone'
        }

        Write-Host '13. uninstall without a connection'
        Ok ((Setup-Run $B) -eq 0) 'setup ends with 0'
        Write-Settings
        $site.Stop()
        $w = [Diagnostics.Stopwatch]::StartNew()
        Ok ((Uninstall-Run $B) -eq 0) 'uninstall ends with 0'
        Ok ($w.Elapsed.TotalSeconds -lt 30) "it does not hang ($([int]$w.Elapsed.TotalSeconds) s)"
        Ok ((Gone $B) -and (Gone $cfg)) 'everything is gone all the same'
    }
}
catch { Say-Fail "CRASH: $_" }
finally {
    # leave nothing behind, whatever happened
    Clean-Up
    try { $site.Stop() } catch { }
    if ($Keep) { Write-Host "logs: $root" } else { Start-Sleep -Milliseconds 500; Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
    $only.Dispose()   # else the next start in this window would be refused
}
Write-Host ("{0}  ({1} passed, {2} failed)" -f $(if ($script:fail) { 'FAILED' } else { 'ALL PASS' }), $script:pass, $script:fail)
exit [int]($script:fail -gt 0)
