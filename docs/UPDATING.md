# Updating FlowTrace

Everything runs through `update.cmd` in the repository root. It is a thin batch wrapper around
`tools/Update-FlowTrace.ps1`, which does the real work with plain Windows PowerShell 5.1 (no extra
modules, no admin rights, no PATH changes).

## Double-click it

`Update-FlowTrace.cmd` in the repository root is the same updater with a prompt in front: it runs the
check, tells you what it found, and waits for **Y** before touching anything. With `--source` (what
the Start-menu shortcut uses) the check tracks **`origin/main`** instead of the latest release: it
fetches for new commits, and on **Y** runs `git pull` + `dotnet build` + deploy. That needs git and
the .NET SDK on the machine; without them, use plain `update.cmd` (release mode).

1. Run this once, from a cmd window in the checkout:

   ```cmd
   Update-FlowTrace.cmd --shortcut
   ```

   It writes `Update FlowTrace` into `%APPDATA%\Microsoft\Windows\Start Menu\Programs`, which is
   the folder Windows Search indexes properly - so typing **flowtrace** in the Start menu finds it,
   while a shortcut dropped in some random folder often is not found. The shortcut runs
   `Update-FlowTrace.cmd --source`, so it always updates from `main`.
2. `Update-FlowTrace.cmd --shortcut-desktop` puts a copy on the desktop as well.
3. Right-click the Start menu entry and *Pin to Start* (or *Pin to taskbar*) if you want one click
   instead of typing.
4. Launching it keeps the window open (`pause`) so you can read the result.

Nothing needs admin rights: everything it writes lives under your own `%LOCALAPPDATA%` and `%APPDATA%`.
A newer version installs into its own folder, so **Revit may stay open** during the update - restart it
afterwards to load the new build. Only `update.cmd --force` (reinstalling the version that is currently
loaded) needs Revit closed.

## Command reference

```cmd
update.cmd                     install or update every installed Revit year to the latest release
update.cmd --check             report only; exit code 2 when an update exists
update.cmd --install           same as no arguments
update.cmd --source            update to origin/main, build from this checkout, deploy
Update-FlowTrace.cmd           double-click edition: check, ask Y, install the latest release
Update-FlowTrace.cmd --source  double-click edition tracking origin/main (asks Y)
update.cmd --source --no-pull  build the checkout as it is
update.cmd --rollback          restore the previously installed version
update.cmd --uninstall         remove the Revit manifests
update.cmd --uninstall --force also delete every downloaded version
update.cmd --revit 2024,2025   restrict the run to specific years
update.cmd --version 0.2.0     install a specific release (tag v0.2.0 or 0.2.0)
update.cmd --prerelease        allow pre-release builds
update.cmd --force             reinstall even when the version matches
update.cmd --no-hash-check     skip SHA-256 verification (not recommended)
update.cmd --local-zip .\FlowTrace-Revit2024-0.2.0.zip
update.cmd --json              machine readable output (for scripts and CI)
update.cmd --help              the full list
```

Both `--flag` and `-Flag` spellings work; `update.cmd` normalises them before calling PowerShell.

Exit codes: `0` success / up to date, `1` error, `2` update available (`--check` only), `3` nothing to do.

## Where things land

| Item | Path |
| --- | --- |
| Installed versions | `%LOCALAPPDATA%\FlowTrace\addins\<revitYear>\<version>\` |
| Add-in manifests | `%APPDATA%\Autodesk\Revit\Addins\<revitYear>\FlowTrace.addin` |
| Install state (current/previous) | `%LOCALAPPDATA%\FlowTrace\state.json` |
| Add-in config, log | `%APPDATA%\FlowTrace\config.json`, `%APPDATA%\FlowTrace\flowtrace.log` |
| Per-project config | `flowtrace.config.json` next to the `.rvt` |
| Preview / take-off artifacts | `FlowTrace\` next to the `.rvt` |

Versions are **side by side**. The manifest is the only thing that moves, and Revit reads manifests at
startup, so:

* updating while Revit is open is safe — the running session keeps its DLL;
* restart Revit to pick up the new build.

## How an update works

1. Read `flowtrace.json` (repository, asset naming, paths, supported years).
2. Detect installed Revit years from
   `HKLM\SOFTWARE\Autodesk\Revit`, `HKLM\SOFTWARE\WOW6432Node\Autodesk\Revit`, then
   `%ProgramFiles%\Autodesk\Revit 20xx` as a fallback. Nothing found → the configured default year.
3. Query `https://api.github.com/repos/<repo>/releases` (TLS 1.2 forced for older Windows).
4. For each year pick the asset `FlowTrace-Revit<year>-<version>.zip`.
5. Download to `%TEMP%`, verify the matching `.sha256` asset, extract to the versioned install folder.
6. Write the manifest pointing at that folder.
7. Record current + previous version in `state.json` (this is what makes `--rollback` work).

If a release publishes no package for a year, that year is skipped with a warning — it is not an error.

## Rolling back

```cmd
update.cmd --rollback
```

Swaps `installed` and `previous` in `state.json` and rewrites the manifest to the older folder. The old
files are still on disk, so rollback is instant. Two rollbacks in a row return you to where you were.

## Releasing a new version (maintainer)

```cmd
:: 1. bump the version in one place
echo 0.2.0> VERSION

:: 2. build and package every year locally (optional sanity check)
tools\Build-FlowTrace.ps1 -Revit 2022,2023,2024,2025,2026 -Package

:: 3. commit, tag, push
git commit -am "release 0.2.0"
git tag v0.2.0
git push origin main --tags
```

`.github/workflows/release.yml` then builds all Revit years on `windows-latest`, packages
`FlowTrace-Revit<year>-<version>.zip` plus `.sha256` files, and attaches them to the GitHub release.
The changelog entry is taken from the commit history (`--generate-notes`).

`update.cmd` needs no changes for a new release: it always resolves the newest release for the year.

## Offline / air-gapped

```cmd
:: on a machine with a checkout
tools\Build-FlowTrace.ps1 -Revit 2024 -Package

:: copy dist\FlowTrace-Revit2024-0.2.0.zip to the target machine, then
update.cmd --local-zip FlowTrace-Revit2024-0.2.0.zip
```

`--local-zip` skips GitHub entirely and installs into the versioned folder with a manifest, so
`--rollback` still works afterwards.

## Troubleshooting

| Symptom | Cause / fix |
| --- | --- |
| `x No Revit installation detected` | Pass `--revit 2024` explicitly, or check HKLM read access (the fallback path uses `%ProgramFiles%`). |
| `Refusing to install ... hash mismatch` | Proxy rewriting the download, or a broken asset. Retry; if it persists, download the zip manually and use `--local-zip`. |
| FlowTrace tab missing after install | Manifest path wrong for the year, or Revit was already running at install time — restart Revit. Check `%APPDATA%\Autodesk\Revit\Addins\<year>\FlowTrace.addin` exists. |
| `No release found` | Nothing published yet — use `--source`, or publish a release from a `v*` tag. |
| Build fails: `NETSDK1045` / targeting pack | Install the .NET 8 SDK, or pass `-RevitApiDir` when building offline (see [BUILDING.md](BUILDING.md)). |
| `git pull` fails during `--source` | Local changes or no remote. Use `--no-pull` to build the working tree. |
| Revit reports the add-in failed to load | Read `%APPDATA%\FlowTrace\flowtrace.log`; the usual cause is a missing dependency DLL next to `FlowTrace.Revit.dll`. |
