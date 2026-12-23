# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What is signed
Only `MastercraftSync.exe` and `MastercraftSync-Setup.exe`, built by GitHub Actions from the source code in this repository ([.github/workflows/build.yml](.github/workflows/build.yml)). No binary that was built on a personal computer is ever signed. The app is signed first; the installer is then built around the signed app and signed itself. The small uninstaller that Inno Setup writes (`unins000.exe`) is not signed in this setup. Each signed release is a GitHub Release of this repository, tagged `vX.Y.Z`.

## Team roles
| Role | Who |
|---|---|
| Authors and committers | [shadowblade5587](https://github.com/shadowblade5587) |
| Reviewers | [shadowblade5587](https://github.com/shadowblade5587) |
| Approvers (approve each signing request) | [shadowblade5587](https://github.com/shadowblade5587) |

Changes from outside contributors are only merged through pull requests reviewed by a committer. Every signing request is approved by hand in SignPath by an approver.

## Security of accounts
All team members use **multi-factor authentication** on GitHub and on SignPath. The `main` branch is protected, and release tags are made only by committers.

## Privacy policy
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

In detail:
- Nothing is sent until you link the PC yourself (in the app, then on getmastercraft.com in your browser).
- After that, the app only sends your account-level Mastercraft addon file (`Mastercraft.lua`) to getmastercraft.com, and asks the site for craft requests for you. See "Network" in [README.md](README.md).
- You can stop at any time: **Unlink** in the app or on the site, or uninstall the app.
- getmastercraft.com's privacy policy: https://getmastercraft.com/privacy/

## Reporting a problem
If you think a signed file of this project is malicious or was signed by mistake, write to support@getmastercraft.com or open an issue. You can also report it to SignPath Foundation: https://signpath.org/
