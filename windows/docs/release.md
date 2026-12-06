# Windows release

How CI builds, signs and publishes Diduny for Windows. The decisions are DECISIONS 2 (Velopack from GitHub
Releases), 3 (OV certificate on a cloud HSM, timestamps, WDSI) and 4 (`win-v*` for Windows, `v*` for the Mac).

## Files

| File | Job |
|---|---|
| `.github/workflows/release-windows.yml` | Starts on a `win-vX.Y.Z` tag (or by hand with an existing tag). Tests, builds x64 and arm64, signs, packs with Velopack, makes a draft GitHub Release. |
| `.github/workflows/windows-pr.yml` | On PRs that touch `windows/**` or `shared/**`: format, x64 build, all tests, arm64 Release build. |
| `windows/tools/sign.ps1` | Signs one file. `vpk pack --signTemplate` calls it for each file. The only place that knows the signing vendor. |

## How a release is cut

1. A `win-vX.Y.Z` tag on a commit of `main` starts `release-windows.yml`.
   OPEN-QUESTION Q15: who makes the tag. OPEN-QUESTIONS proposes "the same release labels, counted from the last
   `win-v*` tag", but AGENTS.md says not to make a label scheme until Roman decides, so no workflow makes the tag
   yet. Do not make `win-v*` tags by hand. Note for the future tagger: a tag pushed with `GITHUB_TOKEN` does not
   start a workflow, so the tagger must also run `gh workflow run release-windows.yml -f tag=win-vX.Y.Z` (the Mac
   `prepare-release.yml` does the same for `release.yml`).
2. `test`: Core and Native tests (x64).
3. `build`, once for `win-x64` and once for `win-arm64`:
   - `dotnet publish src/Diduny.Win -c Release -r <rid> --self-contained -p:Platform=<x64|ARM64> -p:Version=X.Y.Z`.
     `Diduny.Win.Native` sets `CsWin32PlatformTarget` from the platform (x64 or arm64).
   - Downloads the full package of the previous `win-v*` release, so Velopack makes a delta (best effort).
   - `vpk pack --runtime <rid> --channel <rid> --signTemplate "pwsh -File windows/tools/sign.ps1 {{file}}"`.
     Velopack signs every unsigned exe and dll (Diduny.exe, Diduny.dll, Diduny.Win.*.dll, Velopack.dll, the
     Velopack stub and Update.exe) and `Setup.exe`. Files that Microsoft already signed keep their signature.
   - Checks that each exe and dll in the package and `Setup.exe` has a valid signature with an RFC 3161 timestamp.
4. `publish`: makes a **draft** release `win-vX.Y.Z`, "Diduny for Windows X.Y.Z", `--latest=false`, with:
   `Diduny-win-x64-Setup.exe`, `Diduny-win-arm64-Setup.exe`, `Diduny-X.Y.Z-win-<rid>-full.nupkg`, the delta
   packages and `releases.win-x64.json` / `releases.win-arm64.json`.
5. Manual: submit both `Setup.exe` files to Microsoft WDSI (below).
6. Manual: publish the draft with `gh release edit win-vX.Y.Z --draft=false --latest=false`.
   In the web UI, clear "Set as the latest release". Installed apps see the release only after this step.

Run again: Actions → "Release (Windows)" → Run workflow → tag `win-vX.Y.Z`. It replaces the files of that release.

## Velopack and the Mac releases

The Mac app makes a `v*` release on each merged PR in the same repo. Three rules keep them apart:

- **Channel = runtime.** `vpk pack --channel win-x64` or `win-arm64`. The installed app keeps the channel it was
  packed with and reads only `releases.<channel>.json`. Mac releases have no such file, so Velopack skips them,
  and an x64 install never takes an arm64 package.
- **More than 10 releases.** The stock Velopack `GithubSource` reads only the 10 newest releases, so 10 Mac
  releases would hide every Windows release. `UpdateService` uses `WindowsGithubSource`, which reads up to
  3 pages of 100 releases and keeps only releases with a `releases.win-*.json` file
  (`WindowsGithubSourceTests`).
- **Never "Latest".** The Mac app and the download links use `releases/latest`. Windows releases are made with
  `--latest=false`. The Mac Sparkle appcast is on `gh-pages` and does not read GitHub releases.
  `release.yml` takes only `v*` releases as the base of its delta.

## Secrets

Repository secrets (Settings → Secrets and variables → Actions). Never put them in files.

| Secret | Value |
|---|---|
| `WINDOWS_SIGN_USERNAME` | SSL.com account user name |
| `WINDOWS_SIGN_PASSWORD` | SSL.com account password |
| `WINDOWS_SIGN_CREDENTIAL_ID` | eSigner credential ID of the OV certificate |
| `WINDOWS_SIGN_TOTP_SECRET` | eSigner TOTP secret (for automatic signing) |

Without these secrets the workflow still builds and packs, prints a loud `UNSIGNED BUILD` warning and makes an
unsigned draft. Use that for dry runs only; delete the draft after, never publish it.

OPEN-QUESTION (Roman): the certificate vendor. The workflow uses SSL.com eSigner CodeSignTool (downloaded from
`https://www.ssl.com/download/codesigntool-for-windows/`; confirm this link when the certificate is issued).
For Certum SimplySign, change only `windows/tools/sign.ps1` (signtool `/fd sha256 /tr http://time.certum.pl
/td sha256`), the install step and the secret names here.

OPEN-QUESTION (Roman): signing cost. eSigner plans count signatures. One release signs about 8 files for each
runtime, so about 16 signatures.

## WDSI submission (manual, each release)

Before you publish the draft (DECISIONS 3):

1. Download `Diduny-win-x64-Setup.exe` and `Diduny-win-arm64-Setup.exe` from the draft.
2. Open https://www.microsoft.com/wdsi/filesubmission, sign in, select "Software developer".
3. Submit each file. In the comments, write that it is the signed installer of Diduny for Windows X.Y.Z from
   https://github.com/rmarinsky/Diduny.
4. Keep the submission IDs in the release PR or chat. Publish the draft when Microsoft has no detection.

## Open questions

- Q15: how CI makes the next `win-v*` tag (see step 1).
- The signing vendor and the CodeSignTool download link (see Secrets).
- Release notes: the draft has a short fixed text. There are no Windows release highlights yet.
- `release-label-check.yml` and `prepare-release.yml` treat every PR as a Mac release: a Windows-only PR must have
  a release label, and any label except `release:skip` also needs Mac release highlights and makes a Mac `v*`
  release on merge. The root CLAUDE.md allows `release:skip` only when Roman asks. Roman decides how Windows-only
  PRs are labeled.
