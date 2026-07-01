# FlowLing 产品设计

语言：简体中文 | [English](design.md)

FlowLing 是一个轻量 Windows 翻译工具。它的核心交互很简单：开启翻译模式，选中文本，使用悬浮球进行快译，或打开主面板进入更完整的翻译流程。

本文档描述当前公开发布范围。它不是路线图，也不描述未发布的产品规划。

## 产品范围

FlowLing 专注于翻译，并尽量不打断用户的阅读和写作流程。

范围内：

- Windows 划词翻译
- 用于快译的悬浮球
- 支持语境和引擎选择的主面板翻译
- 多引擎对比
- 本地配置
- 用户自带的本地或云端翻译引擎
- 翻译输出的 Markdown 渲染
- 云端 API Key 的本地加密

范围外：

- 通用聊天
- 摘要、润色、解释或其他助手工作流
- 文件、项目、浏览器、图片或文档处理
- Markdown 导出
- 托管翻译额度或内置云端账号
- 账号登录或云同步

## 平台和技术栈

| 领域 | 当前设计 |
|---|---|
| 平台 | Windows 10 / Windows 11 |
| UI | WPF |
| 语言 | C# |
| 目标框架 | `net10.0-windows` |
| SDK | 由 `global.json` 定义 |
| Markdown 解析 | Markdig |
| Markdown 渲染 | WPF `FlowDocument` |
| 配置 | `%APPDATA%\FlowLing\config.json` 下的 JSON |
| 包格式 | 便携 self-contained `win-x64` zip |

## 设计原则

1. 保持应用专注于翻译。
2. 向模型发送文本前，优先依赖明确的用户动作。
3. 将选中文本捕获与翻译引擎代码隔离。
4. 保持 `FlowLing.Core` 不依赖 WPF UI 类型。
5. 通过同一引擎抽象支持本地引擎和 OpenAI-compatible 云端 Provider。
6. 云端 API Key 保存在本地，并使用 Windows DPAPI 加密。
7. 文本捕获兼容性按 best-effort 处理，因为不同 Windows 应用暴露选区状态的方式并不一致。

## 用户可见概念

| 术语 | 含义 |
|---|---|
| 翻译模式 | 由全局热键控制的模式；开启后 FlowLing 会观察选中文本。 |
| 悬浮球 | 用于触发快译和访问划词操作的小型悬浮 UI。 |
| 快译 | 显示在悬浮球附近的轻量划词翻译。 |
| 主面板翻译 | 更大的翻译流程，支持编辑输入、选择语境和选择引擎。 |
| 引擎 | 已配置的翻译后端，例如 Ollama 或 OpenAI-compatible Provider。 |
| 语境 | 主面板 Prompt 使用的翻译场景选项。 |
| 多引擎对比 | 并排展示多个已配置引擎的输出。 |

## 当前功能边界

### 翻译模式

翻译模式通过配置的全局热键切换。开启后，FlowLing 会观察当前文本选择并更新悬浮球状态。

默认热键配置在 `AppConfig.Hotkey.ToggleTranslationMode` 中。

### 文本捕获

FlowLing 优先使用 Windows UI Automation 捕获选中文本。对于 UI Automation 无法可靠暴露选中文本的应用，可使用剪贴板回退。

优先使用 UI Automation 的原因是：如果频繁模拟复制操作，会干扰用户剪贴板，也会让后台选区观察显得过于侵入。剪贴板回退保留为明确的兼容路径，只在 UIA 无法提供选中文本的应用中使用。

为了让 UIA 查找保持响应，FlowLing 会保留轻量的选区捕获路径提示。这些提示可以避免每次检查选区时都从头发现同一条 UIA 路径。缓存只作为优化：如果某条路径变得不可靠，FlowLing 可以回退到更深层查找或剪贴板回退。

已知约束：

- 使用自定义 UI、浏览器内嵌视图、PDF 阅读器、聊天客户端、远程桌面会话或提权进程的应用，可能无法暴露选中文本。
- 悬浮球有时可能落后于最新选区。
- 剪贴板回退可能会短暂操作系统剪贴板。

当前用户可见限制记录在 `KNOWN_ISSUES.zh-CN.md` 中。

### 快译

快译用于短文本、低打扰的阅读场景。它使用选中文本和已配置的翻译引擎，并在悬浮球附近显示结果。

快译不是单独的产品档位，也不意味着质量低于主面板翻译。两者差异在交互形态：快译更轻量，主面板更完整且可配置。

### 主面板翻译

主面板提供：

- 更大的输入和输出区域
- 引擎选择
- 翻译语境选择
- Markdown 渲染输出
- 应用设置入口

### 多引擎对比

对比视图允许用户并排查看多个已配置引擎的输出。当本地模型和云端 Provider 的翻译质量存在差异时，这很有用。

### 配置

FlowLing 将配置存储在：

```text
%APPDATA%\FlowLing\config.json
```

重要配置区域：

- UI 语言
- 默认引擎
- 引擎列表
- 热键
- 悬浮球行为
- 文本捕获超时
- 剪贴板回退
- Prompt 文本和语境覆盖
- 对比视图槽位数和引擎 ID

云端 API Key 写入磁盘前会被加密。加密值通过 DPAPI CurrentUser 绑定到当前 Windows 用户。

## 引擎模型

引擎实现通用翻译接口，并通过翻译服务调用。

FlowLing 围绕 LLM 翻译设计，而不是固定词典查询。原因是翻译质量：LLM 通常更擅长在上下文、多语言混合文本、技术短语、语气和类似 Markdown 的片段中保留原意。这并不意味着每个模型输出都一定正确，因此 FlowLing 保持引擎选择显式，并在需要时提供多引擎对比。

当前引擎类型：

- Ollama 本地引擎
- OpenAI-compatible HTTP Provider
- OpenAI、DeepSeek 等具名 OpenAI-compatible Provider

FlowLing 不提供托管模型额度。用户必须配置自己的本地模型或云端 Provider 凭据。

## 架构概览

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

UI 层负责呈现和用户交互。Core 服务负责配置、捕获、翻译、校验和安全行为。UIA worker 被隔离出来，因此 UI Automation 工作不必直接运行在主 UI 进程中。

## 主要数据流

### 快译

```text
用户开启翻译模式
  -> 用户选中文本
  -> 文本捕获路径尝试读取选中文本
  -> 悬浮球反映可用选区状态
  -> 用户触发快译
  -> TranslateService 调用所选引擎
  -> 结果通过校验并显示在悬浮球附近
```

### 主面板翻译

```text
用户打开主面板
  -> 用户输入或接收原文
  -> 用户选择语境和引擎
  -> TranslateService 调用所选引擎
  -> Markdown 输出被解析并渲染到面板中
```

### 多引擎对比

```text
用户输入原文
  -> 用户选择对比引擎
  -> FlowLing 向已配置引擎发送翻译请求
  -> 结果并排显示
```

## 安全与隐私

- FlowLing 只会把文本发送给用户配置的引擎。
- 本地 Ollama 引擎会将翻译流量保留在配置的本地 endpoint。
- 使用云端 Provider 时，选中文本或主面板输入会发送给该 Provider 进行翻译。
- API Key 使用 Windows DPAPI CurrentUser 在本地加密。
- 诊断默认关闭，仅用于故障排查。

## 发布打包

公开发布包是便携 self-contained Windows zip。用户从 GitHub Releases 下载 zip，解压后运行 `FlowLing.exe`。

维护者应使用以下命令创建发布包：

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

打包细节记录在 `docs/release/packaging-standard.zh-CN.md` 中。

## 文档权威性

以下文件是当前公开信息源：

- `README.zh-CN.md`：面向用户的概览、设置和发布使用说明
- `KNOWN_ISSUES.zh-CN.md`：当前已知限制
- `docs/product/design.zh-CN.md`：产品和架构边界
- `docs/release/packaging-standard.zh-CN.md`：发布包结构

如果本文档与 README 的用户可见行为描述冲突，除非产品行为已明确改变，否则应更新设计文档以匹配 README。
