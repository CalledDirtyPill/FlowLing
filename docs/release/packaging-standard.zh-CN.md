# FlowLing 打包标准

语言：简体中文 | [English](packaging-standard.md)

更新时间：2026-12-13

## 决策

从 1.0 起，FlowLing 用 [Velopack](https://velopack.io) 发布，每个版本包含：

| 文件 | 用途 |
|---|---|
| `FlowLing-win-Setup.exe` | 推荐的安装方式。安装到当前用户的 `%LocalAppData%\FlowLing`，不需要管理员权限，创建开始菜单和桌面快捷方式，并在 Windows「设置 → 应用」中注册卸载 |
| `FlowLing-win-Portable.zip` | 便携版，解压后运行 `FlowLing.exe`；不会自动更新 |
| `releases.win.json`、`FlowLing-<版本>-full.nupkg`（以及之后版本的 `-delta.nupkg`） | 更新源。已安装的副本从 GitHub Releases 读取它们来检查和下载更新 |
| `SHA256SUMS.txt` | Setup 和便携版的 SHA-256 |

同一个版本的所有文件必须上传到同一个 GitHub Release，否则已安装的副本找不到更新。

之前的「zip + 顶层 NativeAOT 启动器 + `app/` 子目录」方案已经停用：Velopack 自带的入口程序承担了顶层入口的作用，启动器项目和它对 C++ 链接器的依赖都已删除。

## 版本号

版本号只在 `src/Directory.Build.props` 中修改：

```xml
<VersionPrefix>1.0.0</VersionPrefix>
<VersionSuffix>rc.1</VersionSuffix>
```

二者组成 SemVer 版本 `1.0.0-rc.1`，用于程序集、安装包、更新源和 GitHub 标签 `v1.0.0-rc.1`。正式版把 `VersionSuffix` 留空。带后缀的版本发布为 GitHub pre-release。

## 安装后的目录结构

```text
%LocalAppData%\FlowLing\
  FlowLing.exe        Velopack 入口，启动 current\ 中的程序
  Update.exe          Velopack 更新与卸载程序
  current\            当前版本的程序文件，路径在更新后保持不变
    FlowLing.App.exe
    FlowLing.Core.dll
    FlowLing.UiaWorker.exe
    FlowLing.UiaWorker.Fast.exe
    FlowLing.UiaWorker.Deep.exe
    Velopack.dll
    ...（自带的 .NET 运行时）
  packages\           已下载、等待应用的更新
```

快捷方式和开机自启指向 `current\FlowLing.App.exe`。配置和缓存在 `%APPDATA%\FlowLing`，与安装目录分开，更新和卸载都不会动它们。

## 生成发布包

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-release.ps1
```

脚本依次：

1. 从 `Directory.Build.props` 读取版本，并检查十一种界面语言资源都存在；
2. 还原本地工具 `vpk`（版本固定在 `dotnet-tools.json`）；
3. 运行全部测试；
4. 以 `win-x64` self-contained、多文件方式 publish `FlowLing.App`，并检查必需文件和禁止出现的文件；
5. 用 `vpk download github` 取上一个版本的完整包，用来生成差量包；
6. 用 `vpk pack` 生成 Setup、便携版和更新源；
7. 写出 `SHA256SUMS.txt` 和 `publish/release/manifest.json`（版本、源码提交、工作区是否干净）。

产物位于 `publish/release/releases/`。

不要传入 `/p:PublishSingleFile=true`，也不要启用 `/p:EmbedUiaWorker=true`。

## 应用中的 Velopack

- `Program.Main` 在启动 WPF 之前调用 `VelopackApp.Build().Run()`。安装、更新、卸载时 Velopack 会带参数启动程序执行钩子，然后立即退出。卸载钩子会删除开机自启项。
- `AppUpdateService` 通过 `GithubSource` 检查更新：启动 30 秒后检查一次，之后每 24 小时检查一次；有新版本就在后台下载，下载完成后托盘提示，重启后生效。
- 预览版是否推送由设置决定；默认跟随当前版本：正在用预览版的人继续收到预览版，正式版只收到正式版。
- 开发构建和便携版不是安装版，「关于与更新」会显示不支持自动更新。

## UIA Worker 规则

`FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe` 必须作为独立文件随包发布。两者来自同一个 Worker 项目，但进程名必须可区分。

主程序按以下优先级解析 worker：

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

- **主程序单文件 + worker trailer**：包体积膨胀，首次 UIA 需要提取 worker，容易触发杀软扫描和冷启动延迟。
- **主程序单文件 + `--uia-worker` 自举**：worker 进程名变成 `FlowLing.App`，WinExe 子系统下 stdin/stdout 容易出问题，诊断成本上升。
- **Framework-dependent 包**：用户必须另外安装匹配的 .NET Desktop Runtime。

## 发布前验证清单

- 发布脚本运行成功，全部测试通过，`manifest.json` 中 `repositoryDirty` 为 `false`
- 在干净的用户环境运行 `FlowLing-win-Setup.exe`，能安装、启动，开始菜单和桌面有快捷方式
- 任务管理器中能看到 `FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe`
- Chrome 中划词可走 UIA；微信中剪贴板回退可用
- 开机自启指向 `%LocalAppData%\FlowLing\current\FlowLing.App.exe`
- 「设置 → 常规 → 关于与更新」显示正确的版本
- **从上一个版本升级**：装着上一个版本时，发布新版本后能检查到更新、在后台下载，「重启并更新」后运行的是新版本，配置保持不变
- 在 Windows「设置 → 应用」中卸载后，安装目录和开机自启项都被删除，`%APPDATA%\FlowLing` 保留
- 退出 FlowLing 后两个角色 Worker 均不残留

## 故障排查原则

遇到发布版 UIA 异常时，先检查 `current\` 目录：

- `FlowLing.UiaWorker.Fast.exe` 与 `FlowLing.UiaWorker.Deep.exe` 是否存在
- `FlowLing.UiaWorker.runtimeconfig.json` 是否存在
- `FlowLing.Core.dll` 是否存在

再检查行为：worker 是否启动、是否超时、是否被 Uncertain 学习列表跳过 UIA、目标应用的 UIA provider 是否本身慢或不稳定。

更新问题先看 Velopack 日志：`%LocalAppData%\velopack\velopack_FlowLing.log`。
