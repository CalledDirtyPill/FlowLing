# FlowLing 打包标准

语言：简体中文 | [English](packaging-standard.md)

更新时间：2026-06-17

## 结论

FlowLing 的正式发布形态采用“解压即用目录包”，不再以单文件自包含包作为默认发布方案。

标准交付物是一个压缩包，例如：

```text
FlowLing-vX.Y.Z-win-x64.zip
```

用户解压后直接运行：

```text
FlowLing.exe
```

顶层只保留用户入口和必要说明；真实应用、运行时依赖和 UIA Worker apphost 放在 `app/` 子目录中。运行时角色文件为 `FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe`；目录内存在多个 DLL 和内部 exe 不是缺陷，而是 FlowLing 的标准发布形态。

## 为什么不使用单文件作为默认方案

FlowLing 依赖独立 UIA worker 进程隔离目标应用的 UI Automation 风险。UIA provider 可能阻塞、崩溃或长时间无响应，因此 worker 必须保持“独立进程、可超时、可 kill、可重启”的边界。

单文件方案为了维持这个边界，需要额外设计：

- 从主 exe 中提取 `FlowLing.UiaWorker.exe`
- 或让主 exe 以 `--uia-worker` 参数自举成 worker 子进程
- 或把 worker 作为 trailer 追加到主 exe 后再运行时释放

这些方案都引入了发布环境特有的不确定性：

- worker 冷启动成本变高
- 杀软/Defender 更容易扫描大体积单 exe
- stdin/stdout 编码和 WinExe/Console 子系统行为容易出现差异
- `Environment.ProcessPath`、进程名、诊断枚举会和开发构建不一致
- 首次 UIA 捕获失败后可能触发剪贴板 fallback 学习，后续反而跳过 UIA
- 单文件 apphost 可能涉及运行时提取、自举和额外 I/O
- 诊断问题时很难区分是业务逻辑问题、UIA provider 问题，还是打包自举问题

这些复杂性与 FlowLing 的轻量优先原则冲突。单文件方便分发，但不适合作为稳定发布路径。

## 标准目录结构

正式包解压后的顶层目录应类似：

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

如果采用 self-contained 多文件发布，目录中还会包含 .NET runtime 相关 DLL，例如 `coreclr.dll`、`hostfxr.dll`、`hostpolicy.dll` 等。这是允许的。

## 发布命令

推荐使用 win-x64 self-contained 多文件发布真实应用到 `app/` 子目录：

```powershell
dotnet publish src\FlowLing.App\FlowLing.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o publish\FlowLing\app
```

然后发布 native launcher 到顶层：

```powershell
dotnet publish src\FlowLing.Launcher\FlowLing.Launcher.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o publish\FlowLing
```

Native launcher 使用 NativeAOT。打包机必须安装 Visual Studio C++ linker，推荐安装：

```text
Visual Studio Desktop development with C++
```

如果缺少该组件，launcher publish 会失败并提示 `Platform linker not found`。不要因此退回 .NET self-contained launcher；那会在顶层重复携带一份 runtime，违背 launcher 方案的初衷。

不要传入：

```powershell
/p:PublishSingleFile=true
```

也不要启用：

```powershell
/p:EmbedUiaWorker=true
```

发布后将 `publish\FlowLing` 目录整体压缩成 zip。

## UIA Worker 规则

`FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe` 必须作为独立文件随包发布。两者来自同一个 Worker 项目，但进程名必须可区分。

主程序应按以下优先级解析 worker：

1. 优先使用同目录下的 `FlowLing.UiaWorker.exe`
2. 找不到时再进入开发或特殊兼容路径
3. 正式发布不依赖主 exe 自举 worker mode
4. 正式发布不依赖从主 exe trailer 提取 worker

worker 与主程序通过 JSON line stdin/stdout 通信：

```text
FlowLing.App -> stdin JSON -> FlowLing.UiaWorker -> UIA -> stdout JSON -> FlowLing.App
```

这个边界必须保留，因为它是防止 UIA provider 卡死主进程的核心安全设计。

## 禁止作为默认发布方案的形态

以下形态不得作为默认测试包或正式包：

### 1. 主程序单文件 + worker trailer

问题：

- 包体积膨胀
- 首次 UIA 时需要提取 worker
- 容易引入杀软扫描和冷启动延迟
- 调试时不直观

### 2. 主程序单文件 + `--uia-worker` 自举

问题：

- worker 进程名变成 `FlowLing.App`
- WinExe 子系统下 stdin/stdout 行为更容易踩坑
- UIA worker 的入口、线程模型和主程序耦合
- 诊断枚举和用户排查成本上升

### 3. Framework-dependent 单文件

问题：

- 用户机器必须安装匹配 .NET Desktop Runtime
- 不满足“发给测试用户直接打开”的目标

## 测试包标准

测试用户使用的包也应采用与正式发布一致的目录包，不再使用单文件包。

原因：

- 测试包应验证真实发布形态
- 单文件包引入的问题不代表正式版本
- UIA worker 行为必须和正式包一致

测试包命名建议：

```text
FlowLing-test-YYYYMMDD-HHMM-win-x64.zip
```

压缩包内建议包含：

```text
FlowLing/
  FlowLing.exe
  app/
    FlowLing.App.exe
    FlowLing.UiaWorker.Fast.exe
    FlowLing.UiaWorker.Deep.exe
    ...
```

不要让用户直接运行 `app/` 里的内部 exe。用户入口只有顶层 `FlowLing.exe`。

## 发布前验证清单

每次发布 zip 前至少验证：

- 发布脚本识别并校验 `zh-CN`、`zh-TW`、`en-US`、`es-ES`、`pt-BR`、`ru-RU`、`fr-FR`、`de-DE`、`ja-JP`、`ko-KR`、`it-IT` 十一种界面语言资源
- 自动化测试确认十一种 XAML 字典键集合、非空值和格式占位符一致
- 自动化测试确认十一种字典均已编译进入 `FlowLing.App.g.resources`；XAML 不会作为独立文件出现在发布目录中
- 双击 `FlowLing.App.exe` 能正常启动
- 双击顶层 `FlowLing.exe` 能正常启动
- 任务管理器中能看到 `FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe`
- Chrome 中划词可走 UIA，不应全部回退剪贴板
- 微信中剪贴板 fallback 可用
- 测试包在 `FLOWLING_DIAGNOSTICS=true` 时能打开单次诊断、压力测试、后台监控
- 开机自启路径指向解压目录中的 `FlowLing.exe`
- 退出 FlowLing 后两个角色 Worker 均不残留

如果测试 UIA：

1. 清空 Uncertain 学习列表
2. 重启 FlowLing
3. 在 Chrome 选中文本
4. 以 `FLOWLING_DIAGNOSTICS=true` 启动测试包并运行文本捕获诊断
5. 确认 UIA Deep 或 UIA Fast 至少一个可用

## 故障排查原则

遇到发布版 UIA 异常时，先检查目录结构：

- `FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe` 是否存在
- `FlowLing.UiaWorker.runtimeconfig.json` 是否存在
- `FlowLing.Core.dll` 是否存在
- 主程序和 worker 是否来自同一次 publish

再检查行为：

- worker 是否启动
- worker 是否 timeout
- 是否被 Uncertain 学习列表跳过 UIA
- 目标应用是否本身 UIA provider 慢或不稳定

不要优先回到单文件自举方案修补问题。单文件方案已经被降级为非标准路径。

## 当前决策

从 2026-06-17 起：

- 正式发布：zip 解压即用目录包
- 测试发布：zip 解压即用目录包
- UIA worker：独立的 Fast/Deep 角色 apphost
- 单文件包：仅允许作为实验，不作为测试用户包或正式包
