# Known Issues

Language: English | [简体中文](KNOWN_ISSUES.zh-CN.md)

This list tracks known limitations for the initial public release.

## Text Capture Compatibility

- Text selection capture depends on Windows UI Automation first, with clipboard fallback for apps that do not expose selected text reliably.
- Some apps with custom UI, browser-embedded views, PDF readers, chat clients, remote desktops, or elevated processes may fail to expose selected text.
- The Floating Ball may sometimes lag behind the current text selection state and fail to update immediately.
- Clipboard fallback may briefly interact with the system clipboard. FlowLing attempts to restore clipboard text, but users should be careful when working with sensitive content.

## Translation Reliability

- Mixed-language text may occasionally fail to translate correctly, especially when the source contains multiple languages, symbols, code-like fragments, or ambiguous short phrases.
- If a translation fails or returns an invalid result, retrying or switching to another configured engine may help.

## First-Run and Security Prompts

- The release package is not code-signed yet, so Windows SmartScreen or antivirus tools may warn on first launch.
- Users must configure their own local or cloud translation engine. FlowLing does not include hosted translation quota.

## Packaging

- The release package is a multi-file portable directory package. The top-level `FlowLing.exe` is the user entry point; files under `app/` are internal runtime files and should not be moved separately.
- The package currently targets `win-x64`.

## Localization

- UI localization resources are included for multiple languages, but some translations may still need native-speaker review.

## Diagnostics

- Text capture diagnostics are disabled by default and are intended for troubleshooting.
