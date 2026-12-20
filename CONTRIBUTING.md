# 参与贡献指南 (Contributing)

> 本项目自有代码采用 [MITNC-1.0 NAV 修订版](LICENSE)，允许符合条件的用户免费使用、修改、分发和商用。Anthropic、许可定义的关联方、其直接或间接子公司，以及 Anthropic 和这些子公司的在职员工（含个人身份）均不获授权。
>
> 不得代被排除方使用、向其转授，或将代码集成到 Anthropic 及其子公司的产品或服务中。独立用户可为自身目的使用 Claude、Claude Code 或 API。再分发须保留版权声明及完整许可，衍生作品须遵守第 2 条。既有授权及单独许可的材料不受影响。

欢迎为 **StarBot（星穹小伴）** 提交 Bug 修复、新功能、文档改进或测试用例！

---

## 1. 开发环境准备

- **Python**：3.11 或更高版本（核心后端与全部 Agent OS 模块仅依赖 Python 标准库，无需安装臃肿框架）
- **Windows 原生桌面端**：.NET 8.0 SDK（WPF / `net8.0-windows`）
- **可选桌面打包**：`pyinstaller`、`cryptography`（用于将 Python 后端与局域网 TLS 证书支持打入单文件 EXE）
- **可选 Android 原生客户端**：JDK 17 + Android SDK Build-Tools / `android.jar`

---

## 2. 隔离本地测试数据（强烈推荐）

开发与调试时，请务必使用 `--data-dir` 指向临时目录，避免污染您日常使用的聊天记录与加密凭据：

```powershell
# 启动独立后端与浏览器预览
python -B app.py --open --data-dir "$env:TEMP\starbot-dev-data"

# 或启动纯原生桌面端（指向独立测试目录）
.\dist\StarBot.exe --data-dir "$env:TEMP\starbot-dev-data"
```

---

## 3. 运行全量单元测试

在提交 Pull Request 前，请确保全部单元测试通过（当前包含 185 项覆盖 Agent OS、子代理并发、双脑低延迟语音、本地会话导入、原厂引擎与安全钩子、权限/检查点防覆盖回滚、MCP/Skills/RAG、浏览器 CDP、自动化值守、云电脑工具链与即时中断的测试）：

```powershell
python -B -m unittest discover -s tests -v
```

---

## 4. 构建与脱敏打包

```powershell
# 编译纯原生 .NET 8 WPF 桌面端单文件 EXE
.\build-desktop.ps1

# 导出干净脱敏的源码发布包（自动剔除构建产物、凭据与用户数据）
python -B .\tools\pack_source.py .\dist\starbot-source.zip --prefix "starbot/"
```

---

## 5. 代码与提交规范

1. **零敏感信息检查**：提交前务必运行 `git status` 与 `git diff`，确认未混入任何真实 API Key、个人路径、数据库文件或含隐私信息的截图。
2. **最小依赖原则**：Python 后端优先使用标准库实现，新增外部依赖需在 PR 中说明必要性与打包体积影响。
3. **跨层一致性**：若新增后端 API 路由或 Agent 工具，请同步补充单元测试并在 `windows_native/` 与 `docs/` 中更新对应对接说明。
4. **文档语言**：本项目默认使用**简体中文**编写文档、界面文案与代码注释。
