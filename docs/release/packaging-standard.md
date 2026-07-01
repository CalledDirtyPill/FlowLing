# FlowLing Packaging Standard

Language: English | [简体中文](packaging-standard.zh-CN.md)

Updated: 2026-06-17

## Decision

FlowLing is released as an extract-and-run directory package. A single-file self-contained executable is not the default release format.

The standard deliverable is a zip file, for example:

```text
FlowLing-vX.Y.Z-win-x64.zip
```

After extraction, users run:

```text
FlowLing.exe
```

The package root keeps only the user entry point and required notes. The real app, runtime dependencies, and UIA worker apphosts live under the `app/` directory. Runtime worker role files are `FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe`. Multiple DLL files and internal executables in the directory are expected and are part of the standard package shape.

## Why Single-File Is Not The Default

FlowLing uses isolated UIA worker processes to contain UI Automation risk from target applications. UIA providers can block, crash, or stay unresponsive for a long time, so the worker boundary must remain an independent process that can timeout, be killed, and restart.

Keeping that boundary in a single-file package requires extra design, such as:

- extracting `FlowLing.UiaWorker.exe` from the main executable
- starting the main executable as a worker subprocess with a `--uia-worker` argument
- appending the worker as a trailer to the main executable and extracting it at runtime

These options introduce release-only uncertainty:

- higher worker cold-start cost
- antivirus or Defender scanning a large single executable more aggressively
- stdin/stdout encoding and WinExe/Console subsystem differences
- `Environment.ProcessPath`, process names, and diagnostics differing from development builds
- first UIA capture failures may teach clipboard fallback and then skip UIA later
- single-file apphost behavior can involve runtime extraction, bootstrap logic, and extra I/O
- diagnostics become harder because package bootstrap issues and UIA provider issues look similar

That complexity conflicts with FlowLing's lightweight release principle. Single-file distribution is convenient, but it is not the stable default release path.

## Standard Directory Structure

The extracted release package should look like this:

```text
FlowLing/
  FlowLing.exe
  README.txt
  app/
    FlowLing.App.exe
    FlowLing.App.dll
    FlowLing.App.deps.json
    FlowLing.App.runtimeconfig.json
    FlowLing.Core.dll
    FlowLing.UiaWorker.exe
    FlowLing.UiaWorker.Fast.exe
    FlowLing.UiaWorker.Deep.exe
    FlowLing.UiaWorker.dll
    FlowLing.UiaWorker.deps.json
    FlowLing.UiaWorker.runtimeconfig.json
    Interop.UIAutomationClient.dll
    Markdig.dll
    Newtonsoft.Json.dll
    *.dll
```

For self-contained multi-file publishing, the directory also includes .NET runtime DLLs such as `coreclr.dll`, `hostfxr.dll`, and `hostpolicy.dll`. This is expected.

## Publish Commands

Publish the real app as a `win-x64` self-contained multi-file app under `app/`:

```powershell
dotnet publish src\FlowLing.App\FlowLing.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o publish\FlowLing\app
```

Then publish the native launcher at the package root:

```powershell
dotnet publish src\FlowLing.Launcher\FlowLing.Launcher.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o publish\FlowLing
```

The native launcher uses NativeAOT. The packaging machine must have the Visual Studio C++ linker installed. Recommended workload:

```text
Visual Studio Desktop development with C++
```

If the component is missing, launcher publishing fails with `Platform linker not found`. Do not fall back to a .NET self-contained launcher, because that duplicates runtime files at the package root and defeats the launcher design.

Do not pass:

```powershell
/p:PublishSingleFile=true
```

Do not enable:

```powershell
/p:EmbedUiaWorker=true
```

After publishing, compress the whole `publish\FlowLing` directory into a zip.

## UIA Worker Rules

`FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe` must ship as independent files. They come from the same worker project, but the process names must be distinguishable.

The main app resolves workers in this order:

1. Prefer `FlowLing.UiaWorker.exe` in the same directory.
2. Fall back only to development or special compatibility paths.
3. Production releases do not rely on the main executable bootstrapping worker mode.
4. Production releases do not rely on extracting workers from a main executable trailer.

The worker and main process communicate through JSON lines over stdin/stdout:

```text
FlowLing.App -> stdin JSON -> FlowLing.UiaWorker -> UIA -> stdout JSON -> FlowLing.App
```

This process boundary must remain in place because it prevents a stuck UIA provider from freezing the main process.

## Formats Not Allowed As Default Releases

The following formats must not be used as default test or production packages.

### 1. Main App Single-File + Worker Trailer

Problems:

- larger package body
- first UIA use requires worker extraction
- higher risk of antivirus scanning and cold-start delay
- less obvious diagnostics

### 2. Main App Single-File + `--uia-worker` Bootstrap

Problems:

- worker process name becomes `FlowLing.App`
- stdin/stdout behavior is easier to break under the WinExe subsystem
- UIA worker entry point and threading model become coupled to the main app
- diagnostics and user troubleshooting become harder

### 3. Framework-Dependent Single-File

Problems:

- users must install a matching .NET Desktop Runtime
- it does not meet the goal of sending a package that testers can open directly

## Test Package Standard

Test packages should use the same directory package shape as production releases. Single-file packages are no longer used for tester packages.

Reasons:

- test packages should validate the real release shape
- single-file-specific problems do not represent production behavior
- UIA worker behavior must match the production package

Suggested test package name:

```text
FlowLing-test-YYYYMMDD-HHMM-win-x64.zip
```

Suggested zip contents:

```text
FlowLing/
  FlowLing.exe
  app/
    FlowLing.App.exe
    FlowLing.UiaWorker.Fast.exe
    FlowLing.UiaWorker.Deep.exe
    ...
```

Users should not run internal executables under `app/` directly. The only user entry point is the top-level `FlowLing.exe`.

## Pre-Release Checklist

Before every release zip, verify at minimum:

- the release script validates all eleven UI language resources: `zh-CN`, `zh-TW`, `en-US`, `es-ES`, `pt-BR`, `ru-RU`, `fr-FR`, `de-DE`, `ja-JP`, `ko-KR`, `it-IT`
- automated tests confirm all eleven XAML dictionaries have matching keys, non-empty values, and matching format placeholders
- automated tests confirm all eleven dictionaries are compiled into `FlowLing.App.g.resources`; XAML files should not appear as loose files in the release directory
- double-clicking `FlowLing.App.exe` starts correctly
- double-clicking the top-level `FlowLing.exe` starts correctly
- Task Manager shows `FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe`
- selected text in Chrome can use UIA and should not always fall back to clipboard
- clipboard fallback works in WeChat
- a package launched with `FLOWLING_DIAGNOSTICS=true` can open single-capture diagnostics, stress tests, and background monitoring
- startup registration points to the extracted `FlowLing.exe`
- both worker role processes exit after FlowLing exits

If testing UIA:

1. Clear the uncertain learning list.
2. Restart FlowLing.
3. Select text in Chrome.
4. Start the test package with `FLOWLING_DIAGNOSTICS=true` and run text capture diagnostics.
5. Confirm that UIA Deep or UIA Fast is available.

## Troubleshooting Principles

For release UIA issues, check directory structure first:

- `FlowLing.UiaWorker.Fast.exe` and `FlowLing.UiaWorker.Deep.exe` exist
- `FlowLing.UiaWorker.runtimeconfig.json` exists
- `FlowLing.Core.dll` exists
- the main app and worker come from the same publish run

Then check behavior:

- whether the worker starts
- whether the worker times out
- whether the uncertain learning list is skipping UIA
- whether the target app's UIA provider is slow or unstable

Do not first return to single-file bootstrap as a workaround. The single-file path is intentionally non-standard.

## Current Decision

Since 2026-06-17:

- production release: extract-and-run zip directory package
- test release: extract-and-run zip directory package
- UIA worker: independent Fast/Deep role apphosts
- single-file package: experimental only, not used for tester packages or production releases
