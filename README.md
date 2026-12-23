# Mastercraft Sync

Mastercraft Sync is a small desktop companion for the free [Mastercraft](https://getmastercraft.com) addon for WoW Forever. After you log out of the game it sends your Mastercraft data to your free account on getmastercraft.com, so your ledger on the site is always up to date.

- **Windows:** `MastercraftSync-Setup.exe`, a normal Inno Setup installer (per user, no admin) for the app `MastercraftSync.exe` (C#, .NET Framework 4). Download it from **Releases**.
- **Linux and macOS:** `linux/mastercraft-sync.py`, a single Python 3 file with nothing to install. It also runs on Windows. See [linux/README.md](linux/README.md).

Free and open source under the **GNU GPL v3.0 or later** (see [LICENSE](LICENSE)). Code signing policy: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## What it does
1. You link the PC once. The app opens getmastercraft.com in your browser, you sign in and press **Link this PC**. The site returns a link key for this PC only.
2. It watches the game's `Mastercraft.lua` file. When the game writes it (on logout), the app waits a few seconds, then sends it gzipped to the site.
3. It shows craft requests that other players send you on the site, and writes them into a small file that the game can read on your next login (Windows app only).

You can unlink at any time in the app, or on the site. Uninstalling also unlinks the PC.

## Files it reads and writes
| What | Where | Access |
|---|---|---|
| Your addon data | `<WoW>\_forever_\WTF\Account\<account>\SavedVariables\Mastercraft.lua` | **read only**, never changed |
| Craft requests for the game | `<WoW>\_forever_\WTF\Account\<account>\SavedVariables\Mastercraft_Inbox.lua` | written, only while WoW is closed (Windows) |
| Settings and link key | `%APPDATA%\Mastercraft Sync\` (Linux/macOS: `~/.config/mastercraft-sync/`) | read and written |
| The program | `%LOCALAPPDATA%\Programs\Mastercraft Sync\` | written by the installer, removed by its uninstaller |
| Start menu entry, optional Startup shortcut | your Start menu and `shell:startup` | written by the installer (Startup only if ticked, or by the app setting), removed by the uninstaller |
| Apps & features entry | `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77}_is1` | written by the installer, removed by its uninstaller |

**Other things it only looks at (Windows, never changed, never sent):**
- To find the WoW folder: the registry keys `HKLM\SOFTWARE\Blizzard Entertainment\World of Warcraft` (and its WOW6432Node copy) and `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\World of Warcraft`, then the usual install folders on each drive. You can also pick the folder yourself.
- To know whether the game is open (the inbox file is written only while it is closed): the names of running programs, and for programs named `Wow*` / `BlizzardError` only, the folder they run from. No other program is opened or read.
- The PC id sent to the site is a random number made at the first start and kept in the settings. No hardware or Windows id is read.

**Privacy rule:** only the account-level `Mastercraft.lua` is read and sent. Per-character SavedVariables (`WTF\Account\<account>\<server>\<character>\SavedVariables\`) are never scanned or sent. The addon keeps local-only data there.

On Windows the link key is encrypted with Windows DPAPI for your Windows user only. On Linux and macOS the settings file is created readable only by you (mode 600).

## Network
The app only talks to `https://getmastercraft.com/wp-json/mastercraft/v1/`:
- `/sync/start` and `/sync/poll`: linking
- `/sync/me`: which account is linked
- `/sync/upload`: sending `Mastercraft.lua`
- `/sync/inbox`: craft requests
- `/sync/unlink`: unlinking

It sends nothing before you link the PC. There is no telemetry, no ads and no third-party service.

## Build (Windows)
You need Windows with the .NET Framework 4.x (every Windows 10 and 11 has it) and Inno Setup 6 for the installer (free).
```powershell
powershell -ExecutionPolicy Bypass -File build.ps1      # -> out\MastercraftSync.exe + out\MastercraftSync-Setup.exe
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
```
`build.ps1` uses the C# compiler that ships with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). The icon is drawn by the program itself (`--make-icon`). The fonts in `fonts/` are installed next to the app as normal files (nothing but the icon is embedded in the exe). The installer is built with [Inno Setup 6](https://jrsoftware.org/isinfo.php) from `installer/setup.iss`. The app has no install, uninstall or self-update code of its own: it never copies, moves, starts or deletes itself. The uninstaller runs it once with `--forget` to unlink the PC and delete its settings. Optional signing: set `MC_SIGN_CMD` (see build.ps1).

The official release builds are made by GitHub Actions from this repository ([.github/workflows/build.yml](.github/workflows/build.yml)).

## Tests
- Windows: `tests\run-tests.ps1`. It runs against a mock site on 127.0.0.1 in a temp folder and never touches your real settings or the real site.
- Linux/macOS script: `python3 -I linux/tests/test_sync.py`, against a mock site on 127.0.0.1.

## License and trademarks
- Code: GNU General Public License v3.0 or later ([LICENSE](LICENSE)).
- Fonts in `fonts/`: SIL Open Font License 1.1 ([fonts/OFL.txt](fonts/OFL.txt)), by their own authors.
- **Trademarks:** the GPL covers the code only. The name "Mastercraft", the Mastercraft logo and the getmastercraft.com name are **not** licensed. If you publish a changed version, please give it another name and icon, and do not present it as the official app.
- World of Warcraft and Blizzard are trademarks of Blizzard Entertainment, Inc. This project is not affiliated with or endorsed by Blizzard.

Help: support@getmastercraft.com · Site terms for the service: https://getmastercraft.com/terms/#sync
