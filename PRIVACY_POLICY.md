<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Privacy policy

[Magyar változat](PRIVACY_POLICY.hu.md)

RepoShelf Windows has no server, no account, no analytics and no advertising. It collects nothing about you.

## What leaves your computer

RepoShelf only talks to GitHub (the hosts listed in [SECURITY.md](SECURITY.md)), over HTTPS, to:

- download the catalog and its icons from the catalog repository;
- read public information about repositories and their releases (GitHub REST API, without signing in);
- download release files, checksum files, README images (only on request) and owner avatars;
- check for a new RepoShelf version (if you turned this on).

Like every website, GitHub sees your IP address, the time, the requested addresses and RepoShelf's program name and
version (`User-Agent: RepoShelf-Windows/<version>`). GitHub's own privacy statement applies to that. RepoShelf sends no
identifier, no list of your apps and nothing else about you.

Links in descriptions that lead outside GitHub open in your browser only after you confirm.

## What stays on your computer

In `%LOCALAPPDATA%\RepoShelf Windows`: your app list (installed, followed, favorite apps, their recorded signers and
file lists), settings, the update history, cached GitHub answers and icons, downloads in progress and an error log.
Programs are installed into `%LOCALAPPDATA%\Programs\RepoShelf Apps`. RepoShelf adds Start menu and desktop shortcuts,
entries in *Settings → Apps*, a scheduled task for the background check and the `reposhelf-windows:` link used by
notifications – all for the current user only.

Exporting the app list writes a file only where you choose; it contains no secrets and no signer data.

## Removing your data

Removing RepoShelf in *Settings → Apps* removes its program file, shortcuts, scheduled task and registry entries, and –
if you tick the box – its data folder (to the Recycle Bin). The programs it installed stay until you remove them.
