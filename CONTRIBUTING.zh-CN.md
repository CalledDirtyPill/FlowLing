# 为 FlowLing 做贡献

语言：简体中文 | [English](CONTRIBUTING.md)

感谢你对 FlowLing 的关注。

FlowLing 目前是早期公开项目。欢迎贡献，但项目会保持较窄的产品范围：轻量 Windows 翻译、悬浮球和划词工作流。

## 开始之前

请先查看：

- [README.zh-CN.md](README.zh-CN.md)
- [KNOWN_ISSUES.zh-CN.md](KNOWN_ISSUES.zh-CN.md)
- [docs/product/design.zh-CN.md](docs/product/design.zh-CN.md)

较大的改动、UI 改动、架构改动、新引擎接入，或会影响文本捕获行为的改动，请先开 issue 讨论。

## 范围

适合贡献的方向：

- 文本捕获兼容性修复
- 翻译稳定性改进
- 引擎集成修复
- 本地化修正
- 打包和发布脚本改进
- 带测试的聚焦 bug 修复
- 能帮助用户或贡献者的文档改进

不在范围内：

- 通用聊天功能
- 摘要、润色、解释或其他助手工作流
- 托管翻译账号或额度系统
- 项目/文件上下文处理
- 未经讨论的大规模 UI 重设计

## 开发环境

要求：

- Windows 10 或 Windows 11
- [global.json](global.json) 中指定的 .NET SDK

构建：

```bash
cd src
dotnet build
```

测试：

```bash
cd src
dotnet test
```

运行：

```bash
cd src
dotnet run --project FlowLing.App/FlowLing.App.csproj
```

## Pull Request 要求

提交 PR 前：

- 保持改动聚焦。
- 行为变更需要新增或更新测试。
- 在 `src/` 下运行 `dotnet test`。
- 不要提交构建产物、发布包、本地配置、日志或 IDE 元数据。
- 避免无关格式化改动。
- 如果 PR 引入、解决或改变了已知限制，请更新 `KNOWN_ISSUES.md` 和 `KNOWN_ISSUES.zh-CN.md`。
- 用户可见行为变化时，请更新 README 或 docs。

## 测试说明

文本捕获行为依赖目标应用。如果改动涉及 UI Automation、剪贴板回退、worker 进程行为或选区轮询，请说明手动测试内容，例如：

- 目标应用名称和版本
- Windows 版本
- 使用的是 UIA 还是剪贴板回退
- 悬浮球状态是否正确更新
- worker 进程是否正常退出

## 发布包

不要提交 `publish/` 下的文件。

候选发布包应使用以下命令生成：

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish-community-rc.ps1
```

生成的 zip、sha256 和 manifest 文件应放到 GitHub Releases，而不是提交到仓库。

## 安全与隐私

不要在 issue 或 PR 中包含真实 API Key、用户文本、私人文档、含敏感内容的日志，或本地 `%APPDATA%\FlowLing` 配置文件。

报告文本捕获或翻译问题时，请尽可能把示例文本缩减为不含敏感信息的最小复现。
