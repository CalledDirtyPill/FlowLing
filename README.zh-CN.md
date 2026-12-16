# FlowLing

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows-0078D4.svg)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)
![Status](https://img.shields.io/badge/Status-Release%20Candidate-orange.svg)

语言：简体中文 | [English](README.md)

我发现键盘的 Ctrl 和 C 磨损得厉害。为了拯救它们，我做了这个：

```text
选中 -> 悬停 -> 看到译文
点击 -> 复制译文
```

![快译演示](docs/assets/quick_translate.gif)

FlowLing 是一个轻量 Windows 翻译工具，适合在阅读和写作时低打扰地查看译文。

在任意应用里选中文本，悬停悬浮球即可在光标旁看到快译；需要更完整的结果时，可以打开主面板，选择语境或对比多个引擎的输出。

## 为什么做 FlowLing

- 不切换应用也能翻译选中文本。
- 界面保持克制：没有聊天框、没有浏览器视图、没有厚重的助手工作流。
- 使用你自己的引擎：本地 Ollama 或 OpenAI-compatible Provider。
- API Key 使用 Windows DPAPI 在本地加密保存。

## 它能做什么

### 快译

开启翻译模式后，选中文本并使用悬浮球查看短文本译文。这个流程适合阅读中的快速理解，不需要打开完整窗口。

### 主面板翻译

当你需要更大的输入/输出区域、语境选择或更完整的翻译流程时，可以使用主面板。

### 多引擎对比

当你想比较不同模型的翻译结果时，可以在对比视图中并排查看多个引擎输出。

![多引擎对比演示](docs/assets/compare.gif)

## 当前状态

FlowLing 正在发布 1.0 的候选版本（RC）。核心翻译流程可用，但文本捕获兼容性和翻译稳定性仍会受到目标应用、系统环境和模型 Provider 的影响。

已知限制见 [KNOWN_ISSUES.zh-CN.md](KNOWN_ISSUES.zh-CN.md)。

## 功能概览

- 全局热键开关翻译模式
- 划词后显示悬浮球
- 短文本快译弹窗
- 主面板翻译，可选择引擎；可以编辑译文并只把改动同步回原文
- 多引擎对比视图
- 流式翻译：长文边译边显示，弹窗里直接看到完整译文
- 解释模式：悬浮球解释选中的术语、句子、代码或报错，流式显示；在悬浮球右键菜单或设置中切换
- 支持 OpenAI-compatible 接口：云端服务商，以及本机或局域网的 Ollama、llama.cpp、LM Studio、vLLM
- 使用 Markdig 解析 Markdown，并通过 WPF FlowDocument 渲染
- API Key 使用 Windows DPAPI CurrentUser 加密落盘
- 安装版自动更新；UIA worker 独立进程隔离

## FlowLing 不做什么

FlowLing 只专注翻译，不定位为通用助手、聊天应用、笔记工具、编程工具或文档处理器。

不包含：

- 通用聊天
- 摘要、润色、回答问题等泛助手工作流（解释模式只解释选中的文字是什么意思，不回答其中的问题，也不执行其中的要求）
- 文件/项目上下文处理
- Markdown 导出
- 托管翻译额度或内置云端账号

## 环境要求

- Windows 10 或 Windows 11
- 开发时需要 [global.json](global.json) 中指定的 .NET SDK

发布包自带运行时，不需要另外安装 .NET。

## 安装、更新与卸载

从 [GitHub Releases](https://github.com/CalledDirtyPill/FlowLing/releases) 下载：

- **`FlowLing-win-Setup.exe`（推荐）**：安装到当前用户目录 `%LocalAppData%\FlowLing`，不需要管理员权限，会创建开始菜单和桌面快捷方式。
- **`FlowLing-win-Portable.zip`**：便携版，解压后运行 `FlowLing.exe`。便携版不会自动更新。

安装版会在启动后和之后每天检查一次 GitHub Releases，有新版本时在后台下载，重启后生效；也可以在「设置 → 常规 → 关于与更新」里手动检查或「重启并更新」。预览版（RC）默认只给正在使用预览版的人推送，可以在同一处切换。

卸载：在 Windows「设置 → 应用」中卸载 FlowLing。配置和缓存保存在 `%APPDATA%\FlowLing`，卸载时不会删除，需要的话可以手动删掉这个文件夹。

安装包暂未代码签名，Windows SmartScreen 可能提示「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可。

## 引擎

FlowLing 支持任何 OpenAI-compatible 的 `/chat/completions` 接口。Ollama 使用它的 OpenAI 兼容地址 `http://localhost:11434/v1`；只填主机地址时，获取模型列表和测试连接会自动补上 `/v1`。

- **服务商预设**：可选 OpenAI、DeepSeek、智谱 GLM、通义千问（DashScope）、Moonshot Kimi、Google Gemini、OpenRouter、SiliconFlow、Ollama、LM Studio 或自定义。预设会填好接口地址，各厂商的请求参数默认值在发请求时自动套用。
- **获取模型列表**：从服务商拉取你的 Key 可用的模型，不用手动输入模型名。
- **测试连接**：发送一次很小的真实请求并显示结果。
- **额外请求参数（JSON）**：在预设默认值之后合并进请求体，把字段设为 `null` 可以删除它，例如 `{"temperature": null}`。厂商接口有变化而 FlowLing 还没更新时，可以用它临时解决。
- **本机与局域网服务**：发给本机或局域网地址的请求会带上 `chat_template_kwargs.enable_thinking=false`，避免 Qwen、GLM 等混合推理模型在翻译时先思考。需要思考时可以在额外请求参数里覆盖。
- **自动适配**：服务商拒绝某个可选参数时（例如 `temperature`、`response_format`、`thinking`，或要求用 `max_completion_tokens` 代替 `max_tokens`），FlowLing 会去掉或改写该参数后重试，并把这个调整按接口地址和模型记录在 `%AppData%\FlowLing\engine-compat.json`。

FlowLing 不提供托管翻译服务。文本只会发送给你配置的引擎。

## 构建

```bash
cd src
dotnet build
```

## 测试

```bash
cd src
dotnet test
```

## 从源码运行

```bash
cd src
dotnet run --project FlowLing.App/FlowLing.App.csproj
```

## 生成发布包

维护者请使用发布脚本，不要手动分别 publish 项目。版本号只在 `src/Directory.Build.props` 里修改：

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-release.ps1
```

脚本会运行测试，用 [Velopack](https://velopack.io) 生成安装包、便携版和更新源，产物位于：

```text
publish/release/releases/
```

这个目录里的所有文件都要上传到同一个 GitHub Release，已安装的副本靠其中的 `releases.win.json` 和 `.nupkg` 更新。

打包细节见 [docs/release/packaging-standard.zh-CN.md](docs/release/packaging-standard.zh-CN.md)。

## 配置

配置文件位于：

```text
%APPDATA%\FlowLing\config.json
```

云端 Provider 的 API Key 会使用 Windows DPAPI CurrentUser 加密后保存。密文只能由保存它的同一 Windows 用户解密；切换账号或复制配置到其他设备后，需要重新输入 API Key。

## 隐私说明

如果使用云端 Provider，划词文本和主面板输入会发送给对应 Provider 进行翻译。

对于 UI Automation 无法稳定读取选中文本的应用，FlowLing 可能使用剪贴板回退路径。处理敏感内容时请注意这一行为。

## 文档

- [文档索引](docs/README.zh-CN.md)
- [已知限制](KNOWN_ISSUES.zh-CN.md)
- [贡献指南](CONTRIBUTING.zh-CN.md)
- [打包标准](docs/release/packaging-standard.zh-CN.md)

## 贡献

欢迎提交 issue 和 pull request。提交 PR 前请先阅读 [CONTRIBUTING.zh-CN.md](CONTRIBUTING.zh-CN.md)。

## 许可证

FlowLing 使用 [MIT License](LICENSE)。
