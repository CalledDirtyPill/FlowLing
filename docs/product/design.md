# FlowLing Product Design

Language: English | [简体中文](design.zh-CN.md)

FlowLing is a lightweight Windows translation app. Its core interaction is simple: enable Translation Mode, select text, use the Floating Ball for a quick translation, or open the main panel for a fuller translation workflow.

This document describes the current public release scope. It is not a roadmap and does not describe unreleased product plans.

## Product Scope

FlowLing focuses on translation while staying out of the user's reading and writing flow.

In scope:

- Selected-text translation on Windows
- Floating Ball for quick translation
- Main panel translation with context and engine selection
- Multi-engine comparison
- Local configuration
- User-provided local or cloud translation engines
- Markdown rendering for translation output
- Local encryption for cloud API keys

Out of scope:

- General chat
- Summarization, rewriting, explanation, or other assistant workflows
- File, project, browser, image, or document processing
- Markdown export
- Hosted translation quota or built-in cloud account
- Account login or cloud sync

## Platform And Stack

| Area | Current Design |
|---|---|
| Platform | Windows 10 / Windows 11 |
| UI | WPF |
| Language | C# |
| Target framework | `net10.0-windows` |
| SDK | Defined in `global.json` |
| Markdown parsing | Markdig |
| Markdown rendering | WPF `FlowDocument` |
| Configuration | JSON under `%APPDATA%\FlowLing\config.json` |
| Package format | Portable self-contained `win-x64` zip |

## Design Principles

1. Keep the app focused on translation.
2. Prefer explicit user action before sending text to a model.
3. Keep selected-text capture isolated from translation engine code.
4. Keep `FlowLing.Core` independent from WPF UI types.
5. Support local engines and OpenAI-compatible cloud providers through the same engine abstraction.
6. Store cloud API keys locally and encrypt them with Windows DPAPI.
7. Treat text capture compatibility as best-effort because Windows apps expose selection state inconsistently.

## User-Facing Concepts

| Term | Meaning |
|---|---|
| Translation Mode | Global mode controlled by a hotkey; when enabled, FlowLing watches for selected text. |
| Floating Ball | Small floating UI used to trigger quick translation and access selected-text actions. |
| Quick Translate | Lightweight selected-text translation shown near the Floating Ball. |
| Main Panel Translation | Larger translation workflow with editable input, context selection, and engine selection. |
| Engine | A configured translation backend, such as Ollama or an OpenAI-compatible provider. |
| Context | A translation scenario option used by the main panel prompt. |
| Engine Comparison | Side-by-side comparison of multiple configured engine outputs. |

## Current Feature Boundaries

### Translation Mode

Translation Mode is toggled through the configured global hotkey. When enabled, FlowLing observes the current text selection and updates Floating Ball state.

The default hotkey is configured in `AppConfig.Hotkey.ToggleTranslationMode`.

### Text Capture

FlowLing prefers Windows UI Automation for selected-text capture. Clipboard fallback is available for apps where UI Automation cannot expose the selected text reliably.

UI Automation is the preferred path because repeatedly simulating copy operations would interfere with the user's clipboard and make background selection observation feel invasive. Clipboard fallback is kept as an explicit compatibility path for applications where UIA cannot provide the selected text.

To keep UIA lookup responsive, FlowLing keeps lightweight route hints for selection capture. These hints help the app avoid rediscovering the same UIA path from scratch for every selection check. The cache is treated as an optimization only: if a route becomes unreliable, FlowLing can fall back to a deeper lookup or clipboard fallback.

Known constraints:

- Some custom UI, browser-embedded views, PDF readers, chat clients, remote desktop sessions, and elevated processes may not expose selected text.
- The Floating Ball may occasionally lag behind the latest selection.
- Clipboard fallback can briefly interact with the system clipboard.

Current user-facing limitations are tracked in `KNOWN_ISSUES.md`.

### Quick Translate

Quick Translate is designed for short, low-interruption reading moments. It uses the selected text and the configured translation engine, then displays the result near the Floating Ball.

Quick Translate is not a separate product tier and does not imply lower translation quality than the main panel. The difference is interaction shape: quick translation is lightweight; the main panel is deliberate and configurable.

### Main Panel Translation

The main panel provides:

- Larger input and output areas
- Engine selection
- Translation context selection
- Markdown-rendered output
- Access to app settings

### Engine Comparison

The comparison view lets users inspect outputs from multiple configured engines side by side. This is useful when translation quality varies between local models and cloud providers.

### Configuration

FlowLing stores configuration in:

```text
%APPDATA%\FlowLing\config.json
```

Important configuration areas:

- UI culture
- Default engine
- Engine list
- Hotkeys
- Floating Ball behavior
- Text capture timeouts
- Clipboard fallback
- Prompt text and context overrides
- Comparison slot count and engine IDs

Cloud API keys are encrypted before being written to disk. The encrypted value is tied to the current Windows user through DPAPI CurrentUser.

## Engine Model

Engines implement a common translation interface and are invoked through the translation service.

FlowLing is designed around LLM-backed translation rather than fixed dictionary lookup. The reason is translation quality: LLMs are generally better at preserving meaning across context, mixed-language text, technical phrases, tone, and Markdown-like fragments. This does not make every model output correct, so FlowLing keeps engine choice explicit and exposes comparison when users want to inspect alternatives.

Current engine families:

- Ollama local engines
- OpenAI-compatible HTTP providers
- Named OpenAI-compatible providers such as OpenAI and DeepSeek

FlowLing does not provide hosted model quota. Users must configure their own local model or cloud provider credentials.

## Architecture Overview

```text
FlowLing.App
  WPF windows, tray integration, Floating Ball, localization resources

FlowLing.Core
  configuration, text capture, translation services, prompt handling,
  engine implementations, security helpers, cache and diagnostics

FlowLing.UiaWorker
  isolated UI Automation worker process used by the text capture path

FlowLing.Launcher
  release package entry point
```

The UI layer owns presentation and user interaction. Core services own configuration, capture, translation, validation, and security behavior. The UIA worker is isolated so UI Automation work does not have to run directly inside the main UI process.

## Main Data Flows

### Quick Translate

```text
User enables Translation Mode
  -> User selects text
  -> Text capture path attempts to read selected text
  -> Floating Ball reflects available selection state
  -> User triggers quick translation
  -> TranslateService calls the selected engine
  -> Result is validated and shown near the Floating Ball
```

### Main Panel Translation

```text
User opens the main panel
  -> User enters or receives source text
  -> User selects context and engine
  -> TranslateService calls the selected engine
  -> Markdown output is parsed and rendered in the panel
```

### Engine Comparison

```text
User enters source text
  -> User chooses comparison engines
  -> FlowLing sends translation requests to configured engines
  -> Results are displayed side by side
```

## Security And Privacy

- FlowLing sends text only to engines configured by the user.
- Local Ollama engines keep translation traffic local to the configured endpoint.
- Cloud providers receive selected text or main panel input when used for translation.
- API keys are encrypted locally with Windows DPAPI CurrentUser.
- Diagnostics are disabled by default and are intended for troubleshooting.

## Release Packaging

The public package is a portable self-contained Windows zip. Users download the zip from GitHub Releases, extract it, and run `FlowLing.exe`.

Maintainers should create packages with:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

Packaging details are documented in `docs/release/packaging-standard.md`.

## Documentation Authority

Use these files as the current public source of truth:

- `README.md`: user-facing overview, setup, and release usage
- `KNOWN_ISSUES.md`: current known limitations
- `docs/product/design.md`: product and architecture boundaries
- `docs/release/packaging-standard.md`: release package structure

If this document conflicts with the README for user-facing behavior, update the design document to match the README unless the product behavior has intentionally changed.
