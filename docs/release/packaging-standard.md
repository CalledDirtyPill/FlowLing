# FlowLing Packaging Standard

Language: English | [简体中文](packaging-standard.zh-CN.md)

Updated: 2026-12-13

## Decision

From 1.0, FlowLing is released with [Velopack](https://velopack.io). Every release contains:

| File | Purpose |
|---|---|
| `FlowLing-win-Setup.exe` | The recommended install. Installs for the current user into `%LocalAppData%\FlowLing` without administrator rights, adds Start menu and desktop shortcuts, and registers an uninstaller in Windows Settings → Apps |
| `FlowLing-win-Portable.zip` | Portable copy: extract and run `FlowLing.exe`; it does not update itself |
| `releases.win.json`, `FlowLing-<version>-full.nupkg` (and `-delta.nupkg` from the second release on) | The update feed. Installed copies read it from GitHub Releases to check for and download updates |
| `SHA256SUMS.txt` | SHA-256 of the installer and the portable zip |

All files of a version must be uploaded to the same GitHub Release, or installed copies cannot find the update.

The previous layout (a zip with a top-level NativeAOT launcher and an `app/` folder) is retired: Velopack's own entry stub plays the launcher's role, and the launcher project, with its C++ linker requirement, has been removed.

## Version

The version is set only in `src/Directory.Build.props`:

```xml
<VersionPrefix>1.0.0</VersionPrefix>
<VersionSuffix>rc.1</VersionSuffix>
```

Together they form the SemVer version `1.0.0-rc.1`, used by the assemblies, the installer, the update feed and the GitHub tag `v1.0.0-rc.1`. Leave `VersionSuffix` empty for a stable release. Versions with a suffix are published as GitHub pre-releases.

## Installed Layout

```text
%LocalAppData%\FlowLing\
  FlowLing.exe        Velopack entry stub; starts the app in current\
  Update.exe          Velopack updater and uninstaller
  current\            The running version; its path stays the same across updates
    FlowLing.App.exe
    FlowLing.Core.dll
    FlowLing.UiaWorker.exe
    FlowLing.UiaWorker.Fast.exe
    FlowLing.UiaWorker.Deep.exe
    Velopack.dll
    ... (bundled .NET runtime)
  packages\           Downloaded updates waiting to be applied
```

Shortcuts and the launch-at-startup entry point to `current\FlowLing.App.exe`. Configuration and caches live in `%APPDATA%\FlowLing`, apart from the install folder, so updates and uninstalls leave them alone.

## Building a Release

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-release.ps1
```

The script:

1. reads the version from `Directory.Build.props` and checks that all eleven UI language resources exist;
2. restores the local `vpk` tool (version pinned in `dotnet-tools.json`);
3. runs all tests;
4. publishes `FlowLing.App` as a `win-x64` self-contained multi-file app and checks required and forbidden files;
5. downloads the previous release's full package with `vpk download github`, so a delta package can be built;
6. runs `vpk pack` to build the installer, the portable zip and the update feed;
7. writes `SHA256SUMS.txt` and `publish/release/manifest.json` (version, source commit, whether the tree was clean).

Output goes to `publish/release/releases/`.

Do not pass `/p:PublishSingleFile=true` or enable `/p:EmbedUiaWorker=true`.

## Velopack in the App

- `Program.Main` calls `VelopackApp.Build().Run()` before WPF starts. During install, update and uninstall Velopack starts the app with hook arguments, runs the hook and exits. The uninstall hook removes the launch-at-startup entry.
- `AppUpdateService` checks through `GithubSource` 30 seconds after startup and then every 24 hours, downloads new versions in the background, shows a tray notification when one is ready, and applies it on restart.
- Pre-releases follow a setting that defaults to the running build: people on a pre-release keep getting pre-releases, stable builds only stable releases.
- Development builds and the portable copy are not installed copies; About & updates says they cannot update themselves.

## UIA Worker Rules

`FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe` must ship as independent files. They come from the same worker project, but the process names must be distinguishable.

The main app resolves workers in this order:

1. Prefer `FlowLing.UiaWorker.exe` in the same directory.
2. Fall back to development or special compatibility paths only when it is missing.
3. Releases do not rely on the main exe bootstrapping a worker mode.
4. Releases do not rely on extracting a worker from a trailer on the main exe.

The worker and the main app talk over JSON lines on stdin/stdout:

```text
FlowLing.App -> stdin JSON -> FlowLing.UiaWorker -> UIA -> stdout JSON -> FlowLing.App
```

This boundary must stay: it is what keeps a hung UIA provider from freezing the main process.

## Forms That Must Not Be the Default

- **Single-file main app + worker trailer**: larger package, the worker must be extracted on the first UIA capture, more antivirus scanning and cold-start delay.
- **Single-file main app + `--uia-worker` bootstrap**: the worker process is named `FlowLing.App`, stdin/stdout is fragile under the WinExe subsystem, and diagnostics get harder.
- **Framework-dependent package**: users would have to install a matching .NET Desktop Runtime.

## Pre-Release Checklist

- The release script succeeds, all tests pass, and `repositoryDirty` in `manifest.json` is `false`
- In a clean user environment `FlowLing-win-Setup.exe` installs and starts FlowLing, with Start menu and desktop shortcuts
- Task Manager shows `FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe`
- Selecting text in Chrome uses UIA; clipboard fallback works in WeChat
- Launch at startup points to `%LocalAppData%\FlowLing\current\FlowLing.App.exe`
- Settings → General → About & updates shows the right version
- **Upgrade from the previous version**: with the previous version installed, the new release is found, downloaded in the background, and after Restart and update the new version runs with the configuration unchanged
- After uninstalling in Windows Settings → Apps, the install folder and the startup entry are gone and `%APPDATA%\FlowLing` is kept
- No worker process remains after exiting FlowLing

## Troubleshooting

For UIA problems in a release build, check `current\` first:

- `FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe` exist
- `FlowLing.UiaWorker.runtimeconfig.json` exists
- `FlowLing.Core.dll` exists

Then the behavior: whether the worker starts or times out, whether the Uncertain list skips UIA, and whether the target app's UIA provider is slow or unstable.

For update problems, read Velopack's log first: `%LocalAppData%\velopack\velopack_FlowLing.log`.
