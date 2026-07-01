# Contributing to FlowLing

Language: English | [简体中文](CONTRIBUTING.zh-CN.md)

Thank you for your interest in FlowLing.

FlowLing is currently an early public project. Contributions are welcome, but the project keeps a narrow product scope: lightweight Windows translation with a Floating Ball and text selection workflow.

## Before You Start

Please check:

- [README.md](README.md)
- [KNOWN_ISSUES.md](KNOWN_ISSUES.md)
- [docs/product/design.md](docs/product/design.md)

Open an issue first for larger changes, UI changes, architectural changes, new engines, or behavior changes that affect text capture.

## Scope

Good contribution areas:

- Text capture compatibility fixes
- Translation reliability improvements
- Engine integration fixes
- Localization corrections
- Packaging and release-script improvements
- Focused bug fixes with tests
- Documentation improvements that help users or contributors

Out of scope:

- General chat features
- Summarization, rewriting, explanation, or assistant workflows
- Hosted translation accounts or quota systems
- Project/file context processing
- Large UI redesigns without prior discussion

## Development Setup

Requirements:

- Windows 10 or Windows 11
- .NET SDK version defined in [global.json](global.json)

Build:

```bash
cd src
dotnet build
```

Test:

```bash
cd src
dotnet test
```

Run:

```bash
cd src
dotnet run --project FlowLing.App/FlowLing.App.csproj
```

## Pull Request Expectations

Before opening a PR:

- Keep the change focused.
- Add or update tests for behavior changes.
- Run `dotnet test` from `src/`.
- Do not commit build outputs, release packages, local config, logs, or IDE metadata.
- Avoid unrelated formatting churn.
- Update `KNOWN_ISSUES.md` if the PR introduces, resolves, or changes a known limitation.
- Update README or docs when user-visible behavior changes.

## Testing Notes

Text capture behavior is application-dependent. If your change touches UI Automation, clipboard fallback, worker process behavior, or selection polling, include what you manually tested, such as:

- Target app name and version
- Windows version
- Whether UIA or clipboard fallback was used
- Whether the Floating Ball state updated correctly
- Whether worker processes exited cleanly

## Release Packages

Do not commit files from `publish/`.

Release candidates should be generated with:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

Generated zip, sha256, and manifest files belong in GitHub Releases, not in the repository.

## Security and Privacy

Never include real API keys, user text, private documents, logs with sensitive content, or local `%APPDATA%\FlowLing` config files in issues or PRs.

When reporting a text capture or translation issue, reduce the sample text to a minimal non-sensitive reproduction whenever possible.
