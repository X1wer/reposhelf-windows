<!-- SPDX-FileCopyrightText: 2026 RepoShelf contributors -->
<!-- SPDX-License-Identifier: CC-BY-4.0 -->

# Security

## Reporting a vulnerability

Please use GitHub's private vulnerability reporting on this repository ("Security" → "Report a vulnerability"). Do not
open a public issue for security problems.

## Security model

RepoShelf Windows installs programs written by third parties. It cannot make an untrustworthy program safe; what it
does is make sure that the file installed is the file the publisher released, from the repository the user chose,
signed (if at all) by the same publisher as before – and that nothing on the way can change that unnoticed.

### Network

- HTTPS only, to a fixed list of hosts: `api.github.com`, `github.com`, `objects.githubusercontent.com`,
  `release-assets.githubusercontent.com`, `raw.githubusercontent.com`, `avatars.githubusercontent.com`.
- Redirects are followed by hand (at most five), and every hop must again be HTTPS to an allowed host.
- Size limits on every response (API 8 MiB, catalog 8 MiB, icons 64 KiB, checksum files 64 KiB, release files 8 GiB).
- No sign-in, no tokens, no cookies.

### The catalog

- ECDSA P-256 signature over the exact bytes, verified before parsing, with keys compiled into the app
  (`catalog-win-2026a`, not the Android catalog's key). A `platform: windows` marker in the signed data.
- Rollback protection: the serial never goes back (persisted); an equal serial is accepted only with identical
  content; an expired catalog is never accepted from the network; a catalog dated more than 24 hours in the future is
  rejected.
- Strict parsing: duplicate JSON keys, invalid entries (skipped one by one; more than 20% invalid rejects the whole
  catalog), unsafe display text (control, format, bidirectional, invisible characters), restricted `assetFilter`
  regular expressions with a bounded cost and a match timeout.
- Icons are shown only if their SHA-256 matches the signed catalog.

### Before installing (every installation and update)

1. **Repository identity:** the repository's permanent GitHub ID must match the catalog's or the one recorded at the
   first contact. A different repository under the same name (deleted and recreated) is blocked.
2. **Size** must match the release metadata exactly.
3. **SHA-256** must match the digest GitHub computed when the file was uploaded and, if the release publishes a
   checksum file (`SHA256SUMS`, `*.sha256`, `checksums.txt` …) listing the file, that value too. If neither exists,
   the user is told (the download was then protected only by HTTPS).
4. **Package checks:** zip entries are validated before anything is written – no absolute paths, `..`, drive letters,
   alternate data streams, reserved device names, duplicates (case-insensitive), and limits on entry count, total size
   and compression ratio. Backslash separators are read as folder separators. MSI and MSIX manifests are read with
   size limits (XML without DTDs).
5. **Signature, level 1 – technical validity:** WinVerifyTrust on the main program (or MSI/MSIX package), with
   revocation checking (offline: without, and recorded). A broken signature (modified after signing, revoked, expired,
   explicitly distrusted) always blocks.
6. **Signature, level 2 – the expected signer:**
   - If the catalog names the publisher (`signers`: Common Name and Organization of a certificate trusted by Windows;
     or `signingCertSha256`), the file must match it.
   - Otherwise the signer seen at the first installation is recorded (trust on first use) and enforced: a publicly
     trusted publisher by Common Name and Organization (so yearly certificate renewals are accepted), a certificate
     Windows does not trust by its exact fingerprint. A different signer, or an unsigned file after signed ones, is
     blocked. An unsigned app that later becomes signed is accepted (and the new signer recorded).
   - MSIX: the package identity (name and publisher) must not change.
7. **Signature, level 3 – publisher trust:** cannot be proven cryptographically and is never claimed.
8. **No silent downgrade:** an older version is installed only after an explicit question.

### Installing

- Portable apps go to `%LOCALAPPDATA%\Programs\RepoShelf Apps\<id>` (per user, no administrator rights). Updates are
  applied file by file with a journal and complete rollback on any error; changed files are backed up.
- MSIX: Windows' package manager for the current user. RepoShelf never adds certificates to trusted stores.
- MSI: `msiexec` without its wizard; per-machine packages show Windows' administrator prompt, announced in advance.
- Installer programs: Inno Setup, NSIS and WiX Burn silently; unknown installers only after a question, with their own
  wizard. In the background, nothing that could show a window is ever started.
- Running programs are asked to close (`CloseMainWindow`), never killed.
- RepoShelf itself always runs as the user (`asInvoker`), never elevated.

### Other surfaces

- **Notifications** open RepoShelf through a `reposhelf-windows:` link registered for the current user. It accepts
  exactly two forms (`updates`, `app/<id>`); it can only open a page, never install or remove anything.
- **Single instance:** a second start hands its command line to the running window through a named pipe restricted
  to the current user.
- **Self-update:** only the installed copy updates itself, and only to a version whose `release.json` is signed with
  the release key `release-win-2026a` (separate from the catalog key) and whose program file matches the signed size
  and SHA-256. The running file is swapped by renaming (the old one is removed at the next start).
- **README rendering:** Markdown is rendered natively; HTML is never interpreted; there is no web view or script.
  Images are loaded only on request (or if the user allows it) and only from the allowed hosts; links outside GitHub
  open in the browser after a question, HTTPS only.
- **Import:** an imported app list only adds entries to follow; it never installs, and carries no trust data.

## Known limitations

- **Unsigned programs:** many small open-source Windows programs have no Authenticode signature. For them RepoShelf
  can only check integrity (checksums) and the repository's identity, not the publisher. The user is told.
- **Portable packages:** only the main program's signature is checked, not every DLL in the archive.
- **No Mark of the Web:** files RepoShelf extracts carry no "downloaded from the internet" mark, so SmartScreen does not
  show its prompt for them (fewer windows). Windows Defender's real-time scanning still scans every file written.
  The integrity and signer checks above replace the reputation prompt.
- **Installer programs** can do anything their author wants; RepoShelf can check the installer file, not what it
  installs. Version detection for them uses Windows' list of installed programs.
- **RepoShelf Windows itself is not Authenticode-signed yet:** at the first start of a downloaded copy SmartScreen
  shows "Windows protected your PC". Its self-update does not depend on this (it uses the signed release manifest).
- **Anonymous GitHub API:** 60 requests per hour per IP address; answers are cached with ETags to stay below it.
- **Not tested** on Windows 10 or on ARM64 hardware (only Windows 11 x64).
