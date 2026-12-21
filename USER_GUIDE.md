<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# RepoShelf Windows – user guide

[Magyar változat](USER_GUIDE.hu.md)

RepoShelf Windows installs free, open-source programs from GitHub with a single button and keeps them up to date. It
has the same goal as the Android RepoShelf, for Windows.

## 1. Installation

1. Download `RepoShelf-Windows-<version>-x64.exe` from the
   [releases](https://github.com/X1wer/reposhelf-windows/releases/latest) page.
2. Start it. If Windows says "Windows protected your PC", click **More info**, then **Run anyway**. This appears
   because RepoShelf Windows has no paid code-signing certificate yet; it only happens at the first start.
3. On the welcome page press **Install RepoShelf on this computer**. No administrator rights are needed. Afterwards
   RepoShelf is in the Start menu, on the desktop and in Windows *Settings → Apps*.

**Use without installing** also works, but then there are no automatic checks and no notifications.

## 2. The window

| Button on the left | What it shows |
|---|---|
| **Apps** | The catalog's programs with icon and a one-sentence description; search and category filter. |
| **My apps** | What you installed, follow or marked as favorite. |
| **Updates** | Available updates and a button that updates all of them. A red number shows how many. |
| **Settings** | Text size, thickness, colors, language, update settings, history. |

## 3. Installing a program

Click a program, then the big blue **Download and install** button. Below it you see what happens (checking the
source → downloading with percentage → checking the file → unpacking → installing). When it is done, the button
becomes **Open**. The program is also added to the Start menu and (unless turned off) to the desktop.

The grey line under the button says in advance what to expect: version, size, and whether Windows will ask for
permission. Most programs install **without any Windows window**: RepoShelf copies them into your own folder
(`%LOCALAPPDATA%\Programs\RepoShelf Apps\`). If a program only comes with an administrator installer, Windows asks for
permission: click **Yes**.

**Show details** reveals the rest: version, size, license, digital signature, what's new and the full description.

## 4. Updating

When a new version appears, the big button becomes **Update**: one press downloads, checks and installs it.
If the program is open, RepoShelf asks whether it may close it (like clicking its X; it is never killed, so it can
ask you to save). The program's **settings are kept**; if the new version changes a settings file, the old copy is
kept as a backup. **Update all** on the Updates page updates everything, one after another.

## 5. Text size, thickness, colors

*Settings → Appearance*: **Text size** 70–250% in 10% steps (buttons grow and shrink with the text), **Icon size**
(Small, Medium, Large, Extra large – app icons and the menu icons, independent of the text size), **Text thickness**
(Normal, Thicker, Thickest), **Colors** (like Windows, light, dark), **Language** (like Windows, Hungarian, English). Everything
can be used with the keyboard: **Tab** moves, **Enter** or **Space** presses, a thick frame shows the focus.

## 6. Adding your own repository

**Add a GitHub repository** → type the address or `owner/name` → **Check** → **Open its page**. RepoShelf checks that
the repository exists, has releases, and has a Windows file it can install. Nobody has checked apps you add yourself:
only install software you trust.

## 7. Removing

On the program's page: **Show details → Remove from this computer** (optionally with its settings and data, which go
to the Recycle Bin). Programs installed with RepoShelf are also listed in Windows *Settings → Apps*. Removing
RepoShelf itself leaves the programs it installed on the computer; they can still be removed in *Settings → Apps*.

## 8. Automatic checks and notifications

*Settings → Updates*: **Check for updates** (only when I ask, every 6 or 12 hours, every day (default), every week),
run by Windows' Task Scheduler while you are signed in. **Notifications** open the Updates page when clicked.
**Install updates automatically** is off by default; when on, RepoShelf only installs in the background when no
window at all is needed (portable or MSIX app, not running, no serious warning); everything else is only reported.
**Self-update** installs only new RepoShelf versions signed with its own release key.

## 9. Warnings

Every download is checked before installation; if anything is wrong, **nothing is installed** and a red box says why:
damaged or changed file (checksum mismatch), the GitHub repository now belongs to someone else, a different signer
than before, a broken signature, or not the publisher the catalog expects. Grey notes (not signed, no published
checksum) are information only. Being in the catalog is **not** a security certification.

## 10. Questions

- **"GitHub is not accepting more requests"** – without sign-in, GitHub allows 60 requests per hour per computer. Wait
  an hour; RepoShelf caches answers to avoid this.
- **Where are the programs?** `%LOCALAPPDATA%\Programs\RepoShelf Apps\<program>` (**Open folder** on its page).
- **Where is RepoShelf's data?** `%LOCALAPPDATA%\RepoShelf Windows`. No account, no data sent anywhere except the
  requests to GitHub.
- **Moving to another computer:** *Settings → Save app list to a file*, then *Load app list from a file*. Loading never
  installs anything.
