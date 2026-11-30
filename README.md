# Mastercraft Sync for Linux

Mastercraft Sync sends your Mastercraft data to getmastercraft.com every time you log out of WoW Forever. It does the same job as the Windows app, but it is a single Python 3 file with nothing to install. Free to use.

## What you need
- Python 3.6 or newer. Almost every Linux already has it; check with `python3 --version`.
- WoW Forever running through Wine, Lutris, Steam/Proton, Bottles or Heroic.

## Setup
1. Put `mastercraft-sync.py` anywhere you like, for example `~/mastercraft-sync.py`.
2. Link this PC:
   ```
   python3 mastercraft-sync.py link
   ```
   A link opens in your browser. Sign in on getmastercraft.com, check that the seal matches, then press **Link this PC**.
3. If it says WoW Forever was not found, point it at your game folder:
   ```
   python3 mastercraft-sync.py set-wow "~/Games/wow/drive_c/Program Files (x86)/World of Warcraft/_forever_"
   ```
4. Make it start with your session:
   ```
   python3 mastercraft-sync.py autostart on
   ```
   Or run `python3 mastercraft-sync.py run` by hand whenever you play.

## Other commands
- `status`: shows what is linked, which folder it watches, and the last send.
- `sync-now`: sends everything once, right now.
- `unlink`: unlinks this PC.
- `autostart off`: stops it starting with your session.

## Good to know
- It only **reads** `Mastercraft.lua`. It never writes to the game folder.
- Your link key is stored in `~/.config/mastercraft-sync/settings.json`, readable only by you. Never share that file.
- If you have a log, it is in `~/.config/mastercraft-sync/sync.log`.
- Craft requests from the site are not written into the game on Linux. Only the upload part is included.

Terms: https://getmastercraft.com/terms/#sync · Help: support@getmastercraft.com
