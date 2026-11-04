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

FlowLing 目前处于初始公开候选版本阶段。核心翻译流程可用，但文本捕获兼容性和翻译稳定性仍会受到目标应用、系统环境和模型 Provider 的影响。

已知限制见 [KNOWN_ISSUES.zh-CN.md](KNOWN_ISSUES.zh-CN.md)。

## 功能概览

- 全局热键开关翻译模式
- 划词后显示悬浮球
- 短文本快译弹窗
- 主面板翻译，支持选择语境和引擎
- 多引擎对比视图
- 支持本地 Ollama
- 支持 OpenAI-compatible 云端引擎，包括 OpenAI 和 DeepSeek
- 使用 Markdig 解析 Markdown，并通过 WPF FlowDocument 渲染
- API Key 使用 Windows DPAPI CurrentUser 加密落盘
- 便携式 Windows 目录包，UIA worker 独立进程隔离

## FlowLing 不做什么

FlowLing 只专注翻译，不定位为通用助手、聊天应用、笔记工具、编程工具或文档处理器。

不包含：

- 通用聊天
- 摘要、润色、解释等泛助手工作流
- 文件/项目上下文处理
- Markdown 导出
- 托管翻译额度或内置云端账号

## 环境要求

- Windows 10 或 Windows 11
- 开发时需要 [global.json](global.json) 中指定的 .NET SDK

发布包是 self-contained 便携包。普通用户从 GitHub Releases 下载 zip 后，解压并运行 `FlowLing.exe` 即可，不需要额外安装 .NET runtime。

## 引擎

FlowLing 支持任何 OpenAI-compatible 的 `/chat/completions` 接口，以及原生 Ollama。

- **服务商预设**：可选 OpenAI、DeepSeek、智谱 GLM、通义千问（DashScope）、Moonshot Kimi、Google Gemini、OpenRouter、SiliconFlow、Ollama、LM Studio 或自定义。预设会填好接口地址，各厂商的请求参数默认值在发请求时自动套用。
- **获取模型列表**：从服务商拉取你的 Key 可用的模型，不用手动输入模型名。
- **测试连接**：发送一次很小的真实请求并显示结果。
- **额外请求参数（JSON）**：在预设默认值之后合并进请求体，把字段设为 `null` 可以删除它，例如 `{"temperature": null}`。厂商接口有变化而 FlowLing 还没更新时，可以用它临时解决。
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

## 生成候选发布包

发布包采用便携式多文件目录包。维护者请使用打包脚本，不要手动分别 publish 项目：

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

产物位于：

```text
publish/community-rc/
```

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
