<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# RepoShelf Windows

RepoShelf Windows is a free and open-source Windows app for finding, installing and updating Windows programs that are
published as **GitHub Releases**. It is the Windows sibling of the Android app
[RepoShelf](https://github.com/X1wer/reposhelf), with the same goal: a small, signed catalog, any public repository
you add yourself, every download checked before installation, and updates with one button.

It is made to be easy for everyone – including people with low vision: one big button per page, a short description,
details only on request, adjustable text size (70–250%), icon size and text thickness, and as few Windows prompts as
possible.

*Magyarul:* a felhasználói kézikönyv: [USER_GUIDE.hu.md](USER_GUIDE.hu.md). Adatkezelés:
[PRIVACY_POLICY.hu.md](PRIVACY_POLICY.hu.md), felelősség: [DISCLAIMER.hu.md](DISCLAIMER.hu.md).

> **Status: version 0.1.0 is released** (2026-12-21). Everything described below has been tested on Windows 11 x64
> with automated tests and by installing, updating and removing Notepad++ from GitHub; not yet on Windows 10 or ARM64.
> See [CHANGELOG.md](CHANGELOG.md).

## Download

**[Download the latest release](https://github.com/X1wer/reposhelf-windows/releases/latest)** – for Windows 10 (2004)
or newer, x64.

| File | What it is |
|---|---|
| [`RepoShelf-Windows-0.1.0-x64.exe`](https://github.com/X1wer/reposhelf-windows/releases/download/v0.1.0/RepoShelf-Windows-0.1.0-x64.exe) | The program – one file, nothing else to install. Start it and press *Install RepoShelf on this computer*. |
| `SHA256SUMS`, `release.json`, `release.json.sig` | Checksums and the signed release manifest used by the self-update. |

**First start:** RepoShelf Windows is not yet Authenticode-signed, so Windows may say "Windows protected your PC" when
the downloaded file is started for the first time: click **More info**, then **Run anyway**. Step by step:
[user guide](USER_GUIDE.md#1-installation) ([magyarul](USER_GUIDE.hu.md#1-telepítés)).

**Verify (optional):** compare the file's SHA-256 with `SHA256SUMS` (`Get-FileHash RepoShelf-Windows-0.1.0-x64.exe`).
`release.json` lists the same value and is signed with the release key `release-win-2026a`, whose public key is built
into the app.

## What it does

- **Apps:** a signed catalog with icons and a one-sentence description (English and Hungarian); offline search by
  name, keyword or category (accents and letter case do not matter).
- **One button:** the app page has one big button – *Download and install*, *Update* or *Open* – with the progress
  right under it. Everything else (version, license, signature, release notes, README) is behind *Show details*.
  READMEs are rendered natively (no web view, no JavaScript; images only on request).
- **Fewest possible prompts:** portable apps (zip or single program) are installed into the user's own folder without
  administrator rights or any Windows window; MSIX packages through Windows' package manager, also without a window.
  MSI packages and installer programs are supported too; when Windows will ask for administrator rights, the app says
  so before the button is pressed.
- **Checks before installing:** HTTPS to GitHub hosts only; size; SHA-256 against the digest GitHub computes and
  against a published checksum file; archive safety (no path traversal, no "zip bombs"); Authenticode signature in
  three levels – technical validity (WinVerifyTrust), the signer compared with the catalog's expectation and with the
  signer recorded at the first installation, and publisher trust (which cannot be proven and is never claimed).
- **Updates:** one press downloads and installs; the program is asked to close if it is running (never killed);
  settings and data the program keeps next to itself are preserved, file by file, with a backup and full rollback on
  failure. Background checks with Windows' Task Scheduler, notifications, optional automatic installation (only when
  no window is needed).
- **Safety warnings:** repository replaced under the same name, repository moved or new owner, signer changed,
  signature removed or broken, checksum mismatch, damaged package – critical ones block the update.
- **Your own repositories:** add any public GitHub repository by address or `owner/name`.
- **Integration:** Start menu and desktop shortcuts, an entry in *Settings → Apps* for every installed program,
  self-update signed with a separate release key, export/import of the app list, history, English and Hungarian
  interface, light/dark theme.

What it does **not** do: no server, no account, no analytics; it does not build from source; it never runs itself as
administrator; it never adds certificates to Windows' trusted stores; it does not modify the programs it installs.

## Requirements

Windows 10 version 2004 (build 19041) or newer, x64 (on Windows 11 ARM the x64 build runs in emulation). The program is
a single self-contained file; nothing else needs to be installed.

## Building from source

Requirements: the .NET 10 SDK and Python 3.10+ (for the text check).

```powershell
dotnet test RepoShelf.Windows.slnx
python -X utf8 -I tools/check_strings.py
dotnet run --project src/RepoShelf.App
```

A test run that touches nothing on the real system: `dotnet run --project src/RepoShelf.App -- --data-dir <folder>`
(apps, shortcuts and the *Settings → Apps* entries then go to the test folder and a test registry key).
Release build: `tools/build-release.ps1`; see [CONTRIBUTING.md](CONTRIBUTING.md).

## Documentation

| Document | Contents |
|---|---|
| [USER_GUIDE.md](USER_GUIDE.md) · [USER_GUIDE.hu.md](USER_GUIDE.hu.md) | User guide (English / Hungarian) |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Projects, data flow of an installation, design decisions |
| [SECURITY.md](SECURITY.md) | Security model, checks, known limitations, reporting vulnerabilities |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development, tests, release process |
| [CHANGELOG.md](CHANGELOG.md) | Version history |
| [PRIVACY_POLICY.md](PRIVACY_POLICY.md) · [PRIVACY_POLICY.hu.md](PRIVACY_POLICY.hu.md) | What data is handled and where it goes |
| [DISCLAIMER.md](DISCLAIMER.md) · [DISCLAIMER.hu.md](DISCLAIMER.hu.md) | Responsibility for third-party programs |
| [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) | Licenses of the components in the program |

The catalog lives in a separate repository, `reposhelf-windows-catalog`, with its own schema, tools and signing key.

## License

RepoShelf Windows is free software under the GNU General Public License, version 3 or later ([LICENSE](LICENSE)). The
documentation is CC BY 4.0. Being listed in the catalog is **not** a security certification – see
[DISCLAIMER.md](DISCLAIMER.md). "GitHub" and "Windows" are trademarks of their owners; RepoShelf Windows is an
independent project and is not affiliated with or endorsed by GitHub or Microsoft.
