<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Contributing

## Setup

- Windows 10 2004 or newer, the .NET 10 SDK, Python 3.10+.
- Build and test: `dotnet test RepoShelf.Windows.slnx` and `python -X utf8 -I tools/check_strings.py`.
- Run without touching the real system: `dotnet run --project src/RepoShelf.App -- --data-dir C:\temp\rsw-test`.
  Apps, Start menu and desktop shortcuts then go into that folder, *Settings → Apps* entries into
  `HKCU\Software\RepoShelfWindowsTest`. `REPOSHELF_WINDOWS_NO_ACTIVATE=1` starts the window without taking the
  keyboard focus (for automated UI checks).

## Rules

- Warnings are errors. Nullable reference types are on.
- Every text the user sees is in `src/RepoShelf.App/Localization/Strings.en.json` **and** `Strings.hu.json`
  (`tools/check_strings.py` checks keys and placeholders). Documents for users exist in English and Hungarian
  (`*.hu.md`): change both.
- Security-relevant code (network, catalog, signatures, packages, installers) needs tests. Nothing downloaded is
  trusted before the checks in [SECURITY.md](SECURITY.md); never add an option that skips them.
- The program never runs elevated and never adds certificates to Windows' stores.
- Each source file starts with SPDX headers (GPL-3.0-or-later for code, CC-BY-4.0 for documents).
- Do not write `\uXXXX` escapes for characters above U+007F in C# string literals that tools may rewrite; prefer
  numeric comparisons (`c == 0x2028`) – a raw U+2028 inside a literal is a line break for the compiler.

## Releases

1. Raise `<Version>` in `Directory.Build.props`, add the `## [X.Y.Z]` section to `CHANGELOG.md`.
2. `powershell -ExecutionPolicy Bypass -File tools/build-release.ps1` – tests, the single-file program in `dist/`,
   `SHA256SUMS`, `release.json`.
3. Sign `dist/release.json` with the release key `release-win-2026a` (kept outside the repository, never in CI):
   the result is `dist/release.json.sig` in the catalog signature format. The public key is compiled into the app
   (`src/RepoShelf.Core/Resources/keys/`).
4. Create the GitHub release `vX.Y.Z` and attach all files from `dist/`. The self-update only offers releases whose
   `release.json` is correctly signed.

## The catalog

The catalog is a separate repository (`reposhelf-windows-catalog`) with its own validator and signing key
(`catalog-win-2026a`). After a catalog change, copy `dist/v1/catalog.json`, `catalog.json.sig` and `icons/*.png` into
`src/RepoShelf.Core/Resources/catalog/` (the built-in catalog); a test checks that it is signed and fully valid, and –
when the catalog repository is checked out next to this one – byte-identical.
