<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Changelog

All notable changes to RepoShelf Windows are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.1.1] - 2026-12-22

### Fixed

- Screen readers now read the name of every button that shows an icon and a text, among them the big install button of
  the welcome page, *Update all*, *Check now*, *Show details* and *Add repository*, and of the automatic installation check box.
- The program file no longer contains the path of the folder it was built in.

### Changed

- The built-in catalog is the current one (serial 5, six apps), so the first start without internet shows it too.

## [0.1.0] - 2026-12-21

First version.

### Added

- Signed Windows catalog (separate repository and key) with icons and English/Hungarian one-sentence descriptions;
  built-in catalog; offline search (partial words, several words, accents and case ignored) and category filter;
  catalog refresh with rollback and expiry protection.
- App page with one big button (*Download and install* / *Update* / *Open*), progress under it, a short description,
  and everything else behind *Show details*: version, size, license, signature, release notes and README rendered
  natively (no web view; images only on request; confirmation for links outside GitHub); choice of another file.
- Installation of portable apps (zip or single program) into the user's folder without administrator rights or any
  Windows window, with Start menu and desktop shortcuts and a *Settings → Apps* entry; MSIX packages through Windows'
  package manager; MSI packages and installer programs (Inno Setup, NSIS, WiX Burn silently, others with their wizard),
  with an advance note when Windows will ask for administrator rights.
- Checks before every installation: repository identity, size, SHA-256 against GitHub's digest and published checksum
  files, archive safety, Authenticode signature in three levels with catalog-defined and recorded signers.
- One-press updates that keep the program's settings and data (file-by-file update with backup and rollback), asking
  the program to close first if it is running; *Update all*; skipping a version; no silent downgrade.
- Own repositories by address or `owner/name`; follow without installing; favorites; *My apps* page.
- Background checks with Windows' Task Scheduler (6 h / 12 h / daily / weekly / manual), notifications that open the
  Updates page, optional automatic installation when no window is needed.
- Security warnings (repository replaced, moved, new owner, missing, archived; signer changed, signature removed or
  broken; checksum mismatch; damaged package); critical ones block updates.
- Accessibility: text size 70–250% in 10% steps (the whole interface zooms), icon size in four steps (app icons and
  menu icons), three text weights, high-contrast light and dark colors, large buttons, keyboard navigation (also
  between the main pages with the arrow keys), screen-reader names.
- Installing RepoShelf itself for the current user from the downloaded file (one button); self-update from GitHub
  verified with a separate release key; removal from *Settings → Apps* that leaves the installed programs removable.
- History with search; export and import of the app list; English and Hungarian interface.
