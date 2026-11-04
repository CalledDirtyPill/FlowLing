# FlowLing

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows-0078D4.svg)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)
![Status](https://img.shields.io/badge/Status-Release%20Candidate-orange.svg)

Language: English | [简体中文](README.zh-CN.md)

I kept copying text into browsers to translate it. It was so sad that one day I cried. So I stopped. 

Now: 

```text
Select -> Hover -> Translated
Click  -> Copy translation
```

![Quick Translate demo](docs/assets/quick_translate.gif)

FlowLing is a lightweight Windows translation app for reading and writing without breaking your flow.

Select text anywhere, hover the Floating Ball, and get a quick translation next to your cursor. When you need more control, open the main panel to translate with different contexts or compare multiple engines.

## Why FlowLing

- Translate selected text without switching apps.
- Keep the interface quiet: no chat panel, no browser view, no heavy assistant workflow.
- Use your own engines, from local Ollama models to OpenAI-compatible providers.
- Keep API keys encrypted locally with Windows DPAPI.

## What It Can Do

### Quick Translate

Turn on Translation Mode, select text, and use the Floating Ball for short translations. This is designed for quick reading moments where opening a full window would be too much.

### Main Panel Translation

Use the main panel when you want a larger input/output area, context selection, or a more deliberate translation workflow.

### Engine Comparison

Compare multiple configured engines side by side when you want to inspect different translation results.

![Engine comparison demo](docs/assets/compare.gif)

## Current Status

FlowLing is in an initial public release candidate stage. Core translation workflows are usable, but text capture compatibility and translation reliability still vary across applications and model providers.

Known limitations are tracked in [KNOWN_ISSUES.md](KNOWN_ISSUES.md).

## Feature Overview

- Global hotkey to enable or disable Translation Mode
- Floating Ball for selected text
- Quick Translate popup for short text
- Main Panel Translation with context and engine selection
- Multi-engine comparison view
- Local Ollama engine support
- OpenAI-compatible cloud engine support, including OpenAI and DeepSeek
- Markdown parsing with Markdig and WPF FlowDocument rendering
- API keys encrypted at rest with Windows DPAPI CurrentUser
- Portable Windows package format with an isolated UIA worker process

## What FlowLing Is Not

FlowLing is intentionally focused on translation. It does not aim to be a general assistant, chat app, note-taking tool, coding tool, or document processor.

Out of scope:

- General chat
- Summarization, rewriting, or explanation workflows
- Project/file context processing
- Markdown export
- Hosted translation quota or built-in cloud account

## Requirements

- Windows 10 or Windows 11
- .NET SDK version defined in [global.json](global.json) for development

Release packages are self-contained and portable. Download the zip from GitHub Releases, extract it, and run `FlowLing.exe`; users do not need to install the .NET runtime separately.

## Engines

FlowLing talks to any OpenAI-compatible `/chat/completions` endpoint, plus native Ollama.

- **Provider presets**: pick OpenAI, DeepSeek, Zhipu GLM, Qwen (DashScope), Moonshot Kimi, Google Gemini, OpenRouter, SiliconFlow, Ollama, LM Studio, or Custom. A preset fills in the endpoint, and its vendor-specific request defaults are applied when requests are sent.
- **Fetch models**: lists the models available to your key from the provider, so you don't have to type model names.
- **Test connection**: sends one small real request and reports the result.
- **Extra request parameters (JSON)**: merged into the request body after the preset defaults. Set a field to `null` to remove it, for example `{"temperature": null}`. Use this when a provider changes its API before FlowLing is updated.
- **Automatic adaptation**: if a provider rejects an optional parameter (for example `temperature`, `response_format`, `thinking`, or `max_tokens` in favor of `max_completion_tokens`), FlowLing retries without it and remembers the adjustment for that endpoint and model in `%AppData%\FlowLing\engine-compat.json`.

FlowLing does not provide a hosted translation service. Text is sent only to the engine you configure.

## Build

```bash
cd src
dotnet build
```

## Test

```bash
cd src
dotnet test
```

## Run From Source

```bash
cd src
dotnet run --project FlowLing.App/FlowLing.App.csproj
```

## Create a Release Candidate Package

The release package is a portable multi-file directory package. For maintainers, use the packaging script instead of manually publishing individual projects:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

The package is written under:

```text
publish/community-rc/
```

Release package details are documented in [docs/release/packaging-standard.md](docs/release/packaging-standard.md).

## Configuration

FlowLing stores configuration at:

```text
%APPDATA%\FlowLing\config.json
```

Cloud provider API keys are encrypted with Windows DPAPI CurrentUser before they are written to disk. A protected key can only be decrypted by the same Windows user account. If you move the config file to another Windows account or device, enter the API key again.

## Privacy Notes

If you use a cloud provider, selected text and main panel input are sent to that provider for translation.

FlowLing may use clipboard fallback for apps where UI Automation cannot reliably read selected text. This behavior is part of the text capture path and should be considered when using the app with sensitive content.

## Documentation

- [Documentation index](docs/README.md)
- [Known issues](KNOWN_ISSUES.md)
- [Contributing guide](CONTRIBUTING.md)
- [Packaging standard](docs/release/packaging-standard.md)

## Contributing

Issues and pull requests are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.

## License

FlowLing is licensed under the [MIT License](LICENSE).
