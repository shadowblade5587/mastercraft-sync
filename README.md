# Mastercraft Sync

Mastercraft Sync is a small desktop companion for the free [Mastercraft](https://getmastercraft.com) addon for WoW Forever. After you log out of the game it sends your Mastercraft data to your free account on getmastercraft.com, so the site has your latest data.

- **Windows:** `MastercraftSync-Setup.exe`, a normal Inno Setup installer (per user, no admin; you pick the folder, and it lists everything it will do before it starts) for the app `MastercraftSync.exe` (C#, .NET Framework 4). Download it from **Releases**.
- **Linux and macOS:** `linux/mastercraft-sync.py`, a single Python 3 file with nothing to install. It also runs on Windows. See [linux/README.md](linux/README.md).

Free and open source under the **GNU GPL v3.0 or later** (see [LICENSE](LICENSE)). The Windows files are code-signed since version 1.3.6: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

Mastercraft Sync is an open source project by Spyridon Sevastelis (Shadowblade).

## What it does
1. You link the PC once. The app opens getmastercraft.com in your browser, you sign in, check that the page shows the same seal as the app, and press **Link this PC**. The site returns a link key for this PC only.
2. It looks at the time of the game's `Mastercraft.lua` file every few seconds. When the game has written it (when you log out or type /reload), the app waits a moment, then sends it gzipped to the site. It keeps no file or folder of the game open.
3. It asks the site for the craft requests that other players sent you there, and shows how many are open (Windows app only). If the small addon `Mastercraft_Inbox` is in your AddOns folder (it came with Mastercraft 2.0, newer versions do not have it), the requests are also written into a small file that this addon reads on your next login.

It keeps running next to the clock when you close its window. **Quit** in the window or in the menu of the icon ends it, and "Start with Windows" is a switch that you turn on yourself.

You can unlink at any time in the app, or on the site: the app then stops with the next answer it gets from the site. Uninstalling also unlinks the PC. If the site cannot be reached at that moment the uninstaller says so, and you can remove the PC on getmastercraft.com/ledger/ yourself.

## Check your download
Get the Windows setup only from the **Releases** page of this repository or from https://getmastercraft.com/sync/. The notes of each release give the SHA-256 of the file. In PowerShell:
```powershell
Get-FileHash .\MastercraftSync-Setup.exe -Algorithm SHA256
```
If the two values differ, do not start the file.

Since version 1.3.6 the setup, the app and the uninstaller are signed. Right-click the file, **Properties**, **Digital Signatures**: the name there is **Open Source Developer Spyridon Sevastelis**.

## If Windows or your antivirus stops it
New programs are sometimes stopped, harmless and signed ones too, because few people have used the file yet.
- Leave your antivirus on, and do not bring back a file that it has removed.
- Compare the SHA-256 as above.
- Write to support@getmastercraft.com with the name of the detection and the name and version of your antivirus, so that a wrong detection can be reported to its maker.

## Files it reads and writes
| What | Where | Access |
|---|---|---|
| Your addon data | `<WoW>\_forever_\WTF\Account\<account>\SavedVariables\Mastercraft.lua` | **read only**, never changed |
| Craft requests for the game | `<WoW>\_forever_\WTF\Account\<account>\SavedVariables\Mastercraft_Inbox.lua` | only with the small addon `Mastercraft_Inbox`: read, and written while WoW is closed and if you have had requests (Windows). It stays there after an uninstall. Versions before 1.3.5 made this file for everybody; without that addon you can delete it |
| `settings.json` and its last copy `settings.backup.json` (settings and link key), `sync.log` and `sync.old.log` (a short log: times, sizes, errors and the names of your WoW account folders, never the link key), `inbox.lua` (the last craft requests) | `%APPDATA%\Mastercraft Sync\` (Linux/macOS: `~/.config/mastercraft-sync/`) | read and written, removed by the uninstaller (Windows) |
| The program | the folder you pick in the installer (default `%LOCALAPPDATA%\Programs\Mastercraft Sync\`) | written by the installer, removed by its uninstaller |
| Start menu entry, optional Startup shortcut | your Start menu and `shell:startup` | written by the installer (Startup only if ticked, or by the switch in the app), removed by the uninstaller |
| Entry in Settings > Apps | `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77}_is1` | written by the installer, removed by its uninstaller |

**Other things it only looks at (Windows, never changed, never sent):**
- To find the WoW folder: the registry keys `HKLM\SOFTWARE\Blizzard Entertainment\World of Warcraft` and its WOW6432Node copy, then the usual install folders on each drive. You can also pick the folder yourself.
- To know whether anything in the game reads craft requests: if the folder `<WoW>\_forever_\Interface\AddOns\Mastercraft_Inbox` is there. If it is not, the next point never happens.
- To know whether the game is open: the names of the running programs, compared with the names of the exe files in the `_forever_` folder. The app looks only when craft requests have to be written. If WoW is open then, it looks again about every 30 seconds (every 5 seconds while a save is being sent) until WoW is closed. No other program is opened or looked into.

**Privacy rule:** only the account-level `Mastercraft.lua` is read and sent. Per-character SavedVariables (`WTF\Account\<account>\<server>\<character>\SavedVariables\`) are never scanned or sent. The addon keeps local-only data there.

**What the site gets:**
- When you press **Link this PC**: the name of the PC, so you can tell your PCs apart on the site, and a PC id. The id is a random number kept in the settings, no hardware id is read. A PC that was linked with version 1.3.3 or older keeps its old id, made from a Windows id and the user name, until you link it again.
- With every send: `Mastercraft.lua` and the name of its WoW account folder. The file holds what the addon saved: your characters with their professions, recipes, gold, bags, bank and mail, and what the addon saw in the game, such as prices, the names of other crafters and Trade chat posts with the names of the players.
- With every request: the version of the app, the word Windows, Linux or macOS and, once linked, the PC id and the link key.

**What the site does with it:** it shows your data in your own account. Nobody else sees it, except on a crafter page if you choose to make one. Only if you turned on **Share game facts with Mastercraft** in the addon, it also uses the game facts in the file (recipes, trainers, vendors, prices and the like) for its free public database, together with those of other players and without your name. More: https://getmastercraft.com/privacy/

On Windows the app encrypts the link key with Windows DPAPI for your Windows user only. The Python script keeps it as plain text in its settings file, which only you can read on Linux and macOS (mode 600).

## Network
The app only talks to `https://getmastercraft.com/wp-json/mastercraft/v1/`:
- `/sync/start` and `/sync/poll`: linking, when you press the button
- `/sync/me`: which account is linked and the newest version of the app; at the start, after linking, on Sync now and every 6 hours (after 5 minutes when there was no answer)
- `/sync/upload`: sending `Mastercraft.lua`, right after linking, each time the game has written it (at the next start if Sync was closed then), after you pick another WoW folder and on Sync now
- `/sync/inbox`: craft requests; at the start, after a send, after you pick another WoW folder, on Sync now, when you open the window or come back to it (if the last answer is older than a minute) and every 15 minutes while it is open. With the small addon `Mastercraft_Inbox` also every 15 minutes in the background, and when WoW closes while requests wait
- `/sync/unlink`: unlinking

Nothing is sent before you press **Link this PC**, and no game data before you approve it on the site. There is no telemetry, no ads and no third-party service. Redirects are not followed, so the link key never leaves getmastercraft.com. Without a connection it tries again every 2 minutes. When the site has a problem it tries again after 2, 5, 15 and 30 minutes, then once an hour, or later if the site asks for it.

The browser is only ever opened on pages of getmastercraft.com. The app never downloads or starts a program: it tells you when a newer version is out, and you get it yourself.

## Build (Windows)
You need Windows with the .NET Framework 4.x (every Windows 10 and 11 has it) and [Inno Setup 6.7.3](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_3) for the installer (free; version 7 does not work here).
```powershell
powershell -ExecutionPolicy Bypass -File build.ps1      # -> out\MastercraftSync.exe + out\MastercraftSync-Setup.exe
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
powershell -ExecutionPolicy Bypass -File tests\installer-test.ps1
```
`build.ps1` uses the C# compiler that ships with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). Nothing is embedded in the exe but its icon (`app.ico`, drawn by `tools\make-icon.ps1` from the shield in `src\Theme.cs`), its manifest (`app.manifest`) and the version information. The fonts in `fonts/` are installed next to the app as normal files. The installer is built from `installer/setup.iss`.

The app has no install, uninstall or self-update code of its own: it never copies, moves, starts or deletes itself. The uninstaller runs it with `--forget` to unlink the PC, then deletes the files and the settings. Optional signing: set `MC_SIGN_THUMBPRINT` (see build.ps1).

Release files are built with `build.ps1` from the source of their tag; the notes of each release say where. GitHub Actions builds the same source again on every change and runs all tests ([.github/workflows/build.yml](.github/workflows/build.yml)). If you build the app yourself with the same compiler, it differs from the released one only in the build time, two ids that this compiler makes at random, and the signature. Without signing, the same app and Inno Setup 6.7.3 give the same setup, byte for byte.

## Tests
- Windows app: `tests\run-tests.ps1`. It runs against a mock site on 127.0.0.1 in a temp folder and never touches your real settings or the real site.
- Windows installer: `tests\installer-test.ps1`. It builds the app and the installer under another name and then really installs, updates, moves and uninstalls that copy. An installed Mastercraft Sync is not touched.
- Linux/macOS script: `python3 -I linux/tests/test_sync.py`, against a mock site on 127.0.0.1.

## License and trademarks
- Code: GNU General Public License v3.0 or later ([LICENSE](LICENSE)).
- Fonts in `fonts/`: SIL Open Font License 1.1 ([fonts/OFL.txt](fonts/OFL.txt)), by their own authors.
- **Trademarks:** the GPL covers the code only. The name "Mastercraft", the Mastercraft logo and the getmastercraft.com name are **not** licensed. If you publish a changed version, please give it another name and icon, and do not present it as the official app.
- World of Warcraft and Blizzard are trademarks of Blizzard Entertainment, Inc. This project is not affiliated with or endorsed by Blizzard.

Help: support@getmastercraft.com · Site terms for the service: https://getmastercraft.com/terms/#sync
