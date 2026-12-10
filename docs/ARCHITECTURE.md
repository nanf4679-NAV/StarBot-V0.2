# 架构与接口参考手册 (Architecture & API Reference)

本文档介绍 **StarBot（星穹小伴）** 的系统分层、核心数据流、主要 HTTP/JSON API 路由，以及源码级验证方式。

---

## 1. 分层架构总览

| 层级 | 核心文件 | 职责说明 |
| --- | --- | --- |
| **Windows 纯原生客户端** | `windows_native/*.cs` (`.NET 8 WPF`) | 三态原生窗口（主工作台 / 置顶小窗 / 像素小伴）、自绘星空背景、流式打字机渲染、Agent OS 4 大原生弹窗（扩展中心 / 自动化中心 / 安全与 Diff 中心 / 浏览器控制台）以及系统托盘与全局快捷键。 |
| **Android 纯原生客户端** | `android/src/app/agy/workbench/*.java` | 100% 原生 Android View 与 Canvas 星空渲染，无 WebView 依赖；电脑在线走局域网 TLS，电脑关机自动切换云端接力服务。 |
| **无头原生引擎与网关** | `native_engine.py`、`app.py` | 仅监听 `127.0.0.1` 回环地址，采用会话级 Bearer Token + Host + Origin 校验；支持 `--mcp-subagent` 模式直接作为 Stdio MCP Server 挂载给外部 ACP 宿主。 |
| **核心任务编排层** | `engine.py`、`agent_loop.py`、`subagent_pool.py` | 会话持久化（SQLite WAL）、角色路由、群聊/Swarm 协同、上下文压缩 (`compact`)、以及强模型 × `deepseek-v4.1-flash` `2~10 路` 并行子代理池。 |
| **Agent OS 能力层** | `agent_extensions.py`、`browser_agent.py`、`permissions.py`、`checkpoints.py`、`automations.py` | 外部 Stdio MCP 客户端、Skills SOP、SQLite FTS5 中英文 RAG、Edge/Chrome CDP 浏览器控制、三档权限白名单与高危硬拦截、写前文件快照与 Diff 一键回滚、Cron/目录监听自动化。 |
| **模型连接器与跨端同步** | `providers.py`、`connectors.py`、`tablet.py`、`relay_sync.py`、`relay_server.py` | 对接 Antigravity ACP、Codex、OpenCode Go、xAI Grok、OpenAI 兼容接口及 Ollama / LM Studio / llama.cpp；提供局域网配对与离线云端接力。 |

---

## 2. 主要本地 API 路由

所有写请求均需携带引擎启动时生成的随机 `Authorization: Bearer <token>` 令牌（通过 `app.py` / `native_engine.py` 启动参数或握手协议下发）。

| 路由 | 方法 | 用途说明 |
| --- | --- | --- |
| `/api/settings` | `GET` | 读取角色列表、提供方就绪状态、权限摘要、子代理池配置、MCP/Skills/知识库/自动化计数。 |
| `/api/runs` | `GET` / `POST` | 查询会话历史或发起新任务（支持 `mode=chat / dispatch / swarm / fanout`、`local` 仅本地标记、`attachments`、`skill_ids` 等）。 |
| `/api/run?id=...` | `GET` | 轮询单个任务的实时状态、工具事件流、审批挂起项、产物与 Token 用量。 |
| `/api/sessions` | `POST` | 新建会话 (`new`)、清空上下文 (`reset`)、**长对话摘要压缩 (`compact`)**。 |
| `/api/subagent` | `GET` / `POST` | 查询/保存高并发子代理池开关、`deepseek-v4.1-flash` 通道状态及并发上限 (`1~32`)。 |
| `/api/turbo/status` | `GET` | 读取 100X 极速引擎总览：智能分流配置、多角色流水线清单、温热 MCP 池统计与零毫秒工具缓存命中。 |
| `/api/turbo/config` | `POST` | 开关智能极速分流 (`auto_router_enabled`) 与自动验证自愈闭环 (`verify_enabled` / `verify_cmd` / `verify_max_rounds`)。 |
| `/api/turbo/scan-folder` | `POST` | 递归安全扫描本机目录，按 glob 筛选可读文档与源码列表用于批量 Map-Reduce。 |
| `/api/turbo/batch` | `GET` / `POST` | 启动/轮询/停止/删除批量百路 Map-Reduce 任务（支持 `folder` / `files` / `urls` / `items`，最高 100 条 × 32 路真并发 + 旗舰 Reduce）。 |
| `/api/turbo/batch/export` | `GET` | 一键导出批量处理结果（`csv` UTF-8 BOM / `markdown` / `json`）。 |
| `/api/turbo/workflows` | `GET` / `POST` | 管理内置与自定义多角色串联流水线（`mode=pipeline`）。 |
| `/api/turbo/instant` | `POST` | 供 `Ctrl+K` 剪贴板闪电处理调用（秒译 / 秒解报错 / 总结 / 润色 / 提取结构化表格）。 |
| `/api/mcp` | `GET` / `POST` | 增删改查外部 Stdio MCP Server，并支持实时 `probe` 探测 `tools/list`。 |
| `/api/skills` | `GET` / `POST` | 列出内置/自定义/工作区 `.agent/skills/*/SKILL.md` 技能，支持保存、切换常驻状态与删除。 |
| `/api/knowledge` | `GET` / `POST` | 导入本地文件或目录建立 SQLite FTS5 索引，支持中英文 BM25 检索与删除知识源。 |
| `/api/permissions` | `GET` / `POST` | 读取/切换权限档位（`strict` / `balanced` / `workspace_auto`）与自定义安全命令白名单。 |
| `/api/checkpoints` | `GET` / `POST` | 查看每次任务产生的写前快照列表、逐文件 Unified Diff，以及一键回滚 (`rollback`)。 |
| `/api/audit` | `GET` | 读取最新操作审计事件流（`audit.jsonl`）。 |
| `/api/browser` | `GET` / `POST` | 查询 Edge/Chrome 就绪状态，驱动 `open / snapshot / click / type / scroll / eval / screenshot / close`。 |
| `/api/automations` | `GET` / `POST` | 管理每日定时、固定间隔、5 段 Cron 与文件夹监听任务，支持立即运行 (`run_now`) 与启停切换。 |
| `/api/approval` | `POST` | 提交用户对某次待确认操作（写文件/跑命令/操控浏览器或桌面）的允许或拒绝决策。 |
| `/api/voice/*` | `GET` / `POST` | 语音配置查询、SDP 交换与实时语音派单/进度查单。 |

---

## 3. 运行数据与凭据目录边界

为防止源码污染与密钥泄露，程序严格区分「源码目录」与「运行数据目录」：

- **源码目录**：只包含可审计的源代码、默认角色模板 `roles.json`、测试套件与文档。
- **运行数据目录**（Windows 默认 `%LOCALAPPDATA%\Agy Workbench`，可通过 `--data-dir` 自由指定）：
  - `workbench.sqlite3`：会话与任务记录（SQLite WAL 模式）
  - `knowledge.sqlite3`：本地知识库 FTS5 索引
  - `credentials/`：Windows DPAPI 加密存储的各类 API Key 与语音密钥
  - `checkpoints/`：写前文件快照与 Diff 元数据
  - `audit.jsonl`：本地安全审计日志
  - `browser-profile/`：真实浏览器持久化登录配置目录

---

## 4. 本地开发与全量回归验证

```powershell
# 1. 运行全部 178 项单元测试（零云端凭据需求，完全在临时目录执行）
python -B -m unittest discover -s tests -v

# 2. 启动隔离数据目录的桌面预览服务
python -B app.py --open --data-dir "$env:TEMP\starbot-verify"

# 3. 校验 Antigravity 插件清单（需本机已安装 agy CLI）
agy plugin validate --strict .

# 4. 打包纯净脱敏源码发布包
python -B .\tools\pack_source.py .\dist\starbot-source.zip --prefix "starbot/"
```
