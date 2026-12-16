# Known Issues

Language: English | [简体中文](KNOWN_ISSUES.zh-CN.md)

This list tracks known limitations for the 1.0 release candidates.

## Text Capture Compatibility

- Text selection capture depends on Windows UI Automation first, with clipboard fallback for apps that do not expose selected text reliably.
- Some apps with custom UI, browser-embedded views, PDF readers, chat clients, remote desktops, or elevated processes may fail to expose selected text.
- Terminals never get a simulated copy, because Ctrl+C without a selection interrupts the running program; only terminals whose selection is readable through UI Automation work. Editors such as VS Code are copied from only after text was selected.
- Clipboard fallback briefly uses the system clipboard and then restores the previous text; if another program changes the clipboard meanwhile, FlowLing leaves it alone. Be careful with sensitive content.

## Translation Reliability

- Mixed-language text, code-like fragments or ambiguous short phrases may still occasionally come back unchanged or be rejected. The quick popup then shows the model's answer with a notice; the main panel reports an error.
- If a translation fails or returns an invalid result, retrying or switching to another configured engine may help.

## First-Run and Security Prompts

- The installer and program are not code-signed yet, so Windows SmartScreen may show "Windows protected your PC" (choose More info → Run anyway), and antivirus tools may warn on first run.
- Users must configure their own local or cloud translation engine. FlowLing does not include hosted translation quota.

## Packaging

- The installer installs into `%LocalAppData%\FlowLing` for the current Windows user only; there is no all-users installer yet.
- The portable copy (`FlowLing-win-Portable.zip`) does not update itself.
- Automatic updates need access to GitHub.
- Only `win-x64` builds are provided.

## Localization

- UI localization resources are included for multiple languages, but some translations may still need native-speaker review.

## Diagnostics

- Text capture diagnostics are disabled by default and are intended for troubleshooting.
