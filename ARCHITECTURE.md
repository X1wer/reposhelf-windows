<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Architecture

## Projects

| Project | Contents |
|---|---|
| `src/RepoShelf.Core` | Everything except the user interface: catalog (parsing, signature, store, icons), GitHub client, release and file selection, download, package checks, Authenticode, installers (portable, MSIX, MSI, installer programs), Windows integration (shortcuts, *Settings → Apps* entries, scheduled task, notifications, running programs), app list, history, settings, update checker, self-update, import/export. No WPF. |
| `src/RepoShelf.App` | The WPF program (`RepoShelf.exe`): view models, pages (`Views/Templates.xaml`, no code-behind), localization (English and Hungarian JSON), appearance (zoom, text weight, colors), Markdown rendering, start-up and command line, background check. |
| `tests/RepoShelf.Core.Tests` | xUnit tests, including the full install/update/uninstall flow against a simulated GitHub. |
| `tools/` | `build-release.ps1` (release build and manifest), `check_strings.py` (both languages complete, placeholders match). |

Target: .NET 10, `net10.0-windows10.0.19041.0` (Windows 10 2004+). The release is one self-contained, compressed
program file. Dependencies: Markdig (Markdown parser, BSD-2-Clause) in the app; xUnit only in the tests;
`System.Security.Cryptography.Pkcs` (MSIX signature reading) from Microsoft.

## Data

All per user, no administrator rights:

| Where | What |
|---|---|
| `%LOCALAPPDATA%\RepoShelf Windows\` | `apps.json` (app list), `settings.json`, `history.json`, `catalog/` (accepted catalog, signature, highest serial), `cache/http` (GitHub answers + ETags), `cache/icons`, `downloads/` (only during an installation), `backups/<id>/` (files replaced by the last update), `logs/` |
| `%LOCALAPPDATA%\Programs\RepoShelf Apps\<id>\` | Portable apps (one folder each; the folder name is the catalog ID or `gh.owner.repo`) |
| `%LOCALAPPDATA%\Programs\RepoShelf Windows\RepoShelf.exe` | RepoShelf itself, once installed |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\RepoShelf.Windows.<id>` | *Settings → Apps* entry of each portable app (uninstall runs `RepoShelf.exe --uninstall <id>`) |
| `HKCU\Software\Classes\reposhelf-windows` | Link used by notifications (opens a page only) |
| Task Scheduler: `RepoShelf Windows update check` | `RepoShelf.exe --background-check`, interactive token, least privilege |

JSON files are written atomically (temporary file + replace). `--data-dir <folder>` (or `REPOSHELF_WINDOWS_DATA`)
moves everything – including apps, shortcuts and a test registry key – into a test folder.

## One installation (the big button)

`InstallCoordinator.InstallAsync(plan)` – one installation at a time:

1. **Source:** `GET /repos/{owner}/{repo}`; the permanent ID must match the catalog's or the recorded one.
2. **Download** (`Downloader`): resumable, exact size, stall detection, SHA-256.
3. **Integrity:** GitHub's `digest` and any checksum file listing the file must both match.
4. **Package:** `.exe` → installer detection (Inno Setup, NSIS, WiX Burn, unknown) or stand-alone program; `.zip` →
   `PortablePackage.InspectZip` + extraction into a staging folder; `.msi` → properties via msi.dll; `.msix` →
   manifest.
5. **Signature:** `Authenticode.Verify` (WinVerifyTrust) on the main program/package, then `SignerPolicy.Decide`
   against the catalog and the recorded signer.
6. **Downgrade question** if the version is older.
7. **Install:** `PortableInstaller.Commit` (file-by-file overlay with journal and rollback, keeps user data; Start menu
   and desktop shortcuts; *Settings → Apps* entry) · `MsixPackage` (PackageManager, current user) · `MsiPackage`
   (`msiexec /qn`, or `/passive` + UAC for per-machine) · `ExeInstaller` (silent switches, or the wizard after a
   question; the *Settings → Apps* entry it created is found by comparing snapshots).
8. **Record:** `TrackedApp.Installed` (type, release, version, signer, manifest, product code …), warnings, history.

Every user question goes through `IInstallUi` (in-app dialogs in the window; the background implementation answers
"no" and refuses anything that would show a window).

## Release and file choice

`AssetClassifier` sorts release files into portable / msix / msi / exe and reads the processor architecture from the
name (ignoring other platforms, source archives, signatures and checksums). `AssetSelector` prefers the computer's
architecture, then a compatible one, then the type with the fewest prompts (portable → MSIX → MSI → installer). The
catalog can narrow it down (`assetFilter`, `installType`, `executable`). `ReleasePicker` takes the newest
non-draft release (pre-releases and a delay optional) that has a suitable file.

## Updates

`UpdateChecker` (manual, at start-up, or `--background-check` from Task Scheduler) refreshes each monitored app's
latest release using ETag-cached API calls, follows renames (`full_name` changes), warns on owner change, blocks on a
replaced repository, and stops early when the anonymous rate limit is reached. `UpdateDecision.IsUpdate` compares
versions read from the tags (up to four numbers plus a pre-release label), falling back to publication dates.

## User interface

One window, navigation on the left (Apps, My apps, Updates, Settings), one page at a time with a back stack. Pages are
data templates selected by view model type. Text size is a zoom of the whole content (`LayoutTransform`), so controls
grow with their text; text weight is an inherited `FontWeight` with headings one step heavier; colors are the app's
own high-contrast palette on top of WPF's Fluent theme. Long-running installations live in `Operations`, so their
progress stays visible when the user moves between pages, and "Update all" reuses it.

## Self-update and the release key

A release has `RepoShelf-Windows-<version>-<arch>.exe`, `SHA256SUMS`, `release.json` (version, files, sizes, SHA-256)
and `release.json.sig` (ECDSA P-256, key `release-win-2026a`). The installed copy downloads the program file listed in
a correctly signed manifest with a higher version, checks size and SHA-256, renames itself to `RepoShelf.old.exe`,
moves the new file into place and starts it (`--after-self-update`, which re-registers shortcuts and entries).
