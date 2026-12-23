# Mastercraft Sync for Linux and macOS

Mastercraft Sync sends your Mastercraft data to getmastercraft.com every time you log out of WoW Forever. It does the same job as the Windows app, but it is a single Python 3 file with nothing to install. The same file works on Linux and on Mac, and also on Windows (there, start it by hand with `python mastercraft-sync.py run`; it has no autostart). Free and open source (GPL-3.0-or-later).

## What you need
- **Python 3.6 or newer.** Check with `python3 --version`.
  - Linux: almost every Linux already has it.
  - Mac: type `python3 --version` in Terminal. If your Mac offers to install the "command line developer tools", say yes. Or get Python from python.org; then open **Applications > Python 3.x > Install Certificates.command** once.
- **WoW Forever.**
  - Linux: under Wine, Lutris, Steam/Proton, Bottles or Heroic.
  - Mac: the normal Mac game in Applications, or under CrossOver or Whisky.

## Setup
1. Download the file (on GitHub, use the **Download raw file** button, not "Save link as"):
   ```
   curl -o mastercraft-sync.py https://raw.githubusercontent.com/shadowblade5587/mastercraft-sync/main/linux/mastercraft-sync.py
   ```
   On a Mac keep it in your home folder (there the command above puts it), not in Downloads, Desktop or Documents: macOS can keep programs that start by themselves out of those.
2. Link this computer:
   ```
   python3 mastercraft-sync.py link
   ```
   A link opens in your browser. Sign in on getmastercraft.com, check that the seal matches, then press **Link this PC**.
3. If it says WoW Forever was not found, point it at your game folder. For example:
   - Mac: `python3 mastercraft-sync.py set-wow "/Applications/World of Warcraft/_forever_"`
   - Linux: `python3 mastercraft-sync.py set-wow "~/Games/wow/drive_c/Program Files (x86)/World of Warcraft/_forever_"`
4. Make it start when you log in to your computer:
   ```
   python3 mastercraft-sync.py autostart on
   ```
   Or run `python3 mastercraft-sync.py run` by hand whenever you play.

## Other commands
- `status`: shows what is linked, which folder it watches, and the last send.
- `sync-now`: sends everything once, right now.
- `unlink`: unlinks this computer. A Sync that is running (autostart or `run`) then sends nothing, and goes on after the next `link`.
- `autostart off`: stops it starting when you log in.

**Update:** download the file again (to the same place; on a Mac that is your home folder), then run `autostart on` again (or stop `run` and start it again). **Remove:** `autostart off`, then `unlink`, then delete the file and the folder `~/.config/mastercraft-sync/` (settings, link key and log).

## Good to know
- It only **reads** `Mastercraft.lua`. It never writes to the game folder.
- Your link key is stored as plain text in `~/.config/mastercraft-sync/settings.json`, readable only by you on Linux and Mac. Never share that file.
- The site gets the addon file with the name of its WoW account folder, the name of the computer (so you can tell your computers apart on the site) and a random id. No hardware or system id is read. A computer that was linked with version 1.3.1 or older keeps its old id, made from a system id and the user name, until you link it again.
- The addon file holds what the addon saved: your characters with their professions, recipes, gold, bags, bank and mail, and what the addon saw in the game, such as prices, the names of other crafters and Trade chat posts with the names of the players. Only if you turned on "Share game facts with Mastercraft" in the addon, the site also uses the game facts in it for its free public database, without your name.
- Without a connection it tries again every 2 minutes. When the site has a problem it tries again after 2, 5, 15 and 30 minutes, then once an hour, or later if the site asks for it.
- The log is in `~/.config/mastercraft-sync/sync.log`.
- Craft requests from the site are not written into the game here. Only the upload part is included.

Terms: https://getmastercraft.com/terms/#sync · Help: support@getmastercraft.com
