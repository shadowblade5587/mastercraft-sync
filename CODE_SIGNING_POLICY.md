# Code signing policy

**Releases are code-signed since version 1.3.6.** Windows shows the publisher **Open Source Developer Spyridon Sevastelis**. The certificate is an Open Source Code Signing certificate from Certum (Asseco Data Systems S.A.). Versions up to 1.3.5 are not signed: check them by their SHA-256, see "Check your download" in [README.md](README.md).

## How a release is made
- The files are built with [build.ps1](build.ps1) from the source of their tag in this repository. Versions up to 1.3.4 were built on the maintainer's PC. From 1.3.5 on, the notes of each release say where its files were built.
- GitHub Actions builds the same source again on every change and runs all tests ([.github/workflows/build.yml](.github/workflows/build.yml)).
- A released file is never replaced. A fix is a new version.
- The notes of each release give the SHA-256 of its file.

## What is signed
Only `MastercraftSync.exe`, `MastercraftSync-Setup.exe` and the uninstaller that the setup writes (`unins000.exe`), all of a release of this repository. `build.ps1` signs the app first, then builds the setup around the signed app and signs the uninstaller and the setup. Every signature gets a time stamp. The key stays with the certificate authority or on its hardware; it is never in this repository, and `build.ps1` sees neither the key nor a password.

## Team roles
| Role | Who |
|---|---|
| Author, reviewer and the one who approves each release | [shadowblade5587](https://github.com/shadowblade5587) |

Changes from outside contributors are only merged through pull requests that the author has reviewed.

## Privacy policy
This program does not transfer any information to other networked systems unless the user, or the person installing or operating it, asks for it.

In detail:
- Nothing is sent before you press **Link this PC**. That sends the name of the PC and a random PC id to getmastercraft.com. No game data is sent before you approve the link there in your browser.
- After that the app sends your account-level Mastercraft addon file (`Mastercraft.lua`) with the name of its WoW account folder to getmastercraft.com, and asks the site for your account name, for the newest version of the app and for craft requests for you. What the file holds is listed under "What the site gets" in [README.md](README.md).
- You can stop at any time: **Unlink** in the app or on the site, **Quit** the app, or uninstall it.
- getmastercraft.com's privacy policy: https://getmastercraft.com/privacy/

## Reporting a problem
If you think a file of this project is harmful, or an antivirus says so, write to support@getmastercraft.com or open an issue.
