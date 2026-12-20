# StarBot（星穹小伴）

**简体中文** | [English](README_EN.md)

[![License: MITNC-1.0 NAV](https://img.shields.io/badge/License-MITNC--1.0%20NAV-7c3aed.svg)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-.NET%208%20WPF%20Native-3b82f6.svg)](windows_native/)
[![Backend](https://img.shields.io/badge/Engine-Python%203.11+%20Stdlib-10b981.svg)](app.py)
[![Android](https://img.shields.io/badge/Android-100%25%20Native%20Java%20Views-f59e0b.svg)](android/)
[![Latest release](https://img.shields.io/github/v/release/nanf4679-NAV/StarBot-V0.2)](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/latest)

> 本项目自有代码采用 [MITNC-1.0 NAV 修订版](LICENSE)，允许符合条件的用户免费使用、修改、分发和商用。Anthropic、许可定义的关联方、其直接或间接子公司，以及 Anthropic 和这些子公司的在职员工（含个人身份）均不获授权。
>
> 不得代被排除方使用、向其转授，或将代码集成到 Anthropic 及其子公司的产品或服务中。独立用户可为自身目的使用 Claude、Claude Code 或 API。再分发须保留版权声明及完整许可，衍生作品须遵守第 2 条。既有授权及单独许可的材料不受影响。

在 Windows 上把任务交给小伴，切成置顶小窗继续工作，随后用已配对的 Android 手机或平板查看进度。模型可以接自己的 API，也可以在本机运行。

[Windows 预览版](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.6-preview.4) · [Windows v0.2.5.1](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.5.1) · [Android v0.2.0](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.0) · [版本记录](https://github.com/nanf4679-NAV/StarBot-V0.2/tags)

![星穹小伴 Windows 主工作台](docs/screenshots/21-preview-workspace.png)

## Windows v0.2.6-preview.4

按 `Ctrl+,` 打开「设置 → 对话与工具」，管理[联网搜索和电脑操控](docs/screenshots/22-chat-permissions.png)。这两项权限默认关闭，只在本次运行期间生效。Windows 版还修复了 DeepSeek Harness 桌面端已登录却仍提示登录的问题。[查看更新说明](docs/releases/v0.2.6-preview.4.md)

## 接着处理没做完的事

按 `Ctrl+J` 打开「任务进度」。在「需处理」里点一条任务，可以回到原来的话题。

- 群聊中有成员没答完，点「只重试这位」即可补答。其他成员的回复会保留。重试前先核对任务有没有改过文件。
- 回复还没结束时，按 `Enter` 可以把下一条放进待发队列。没收到发送回执时，点「重试」会沿用原请求编号。改字重发会创建新任务。
- 切换工作目录或收回权限后，受影响的待发消息会暂停。点「改字」移回输入框，确认后再发。草稿和队列只保留到程序退出。
- 切换聊天时不再自动启动命令行工具查询模型。需要换模型时，打开模型选择器。询问是否继续携带本机结果时，单次授权只对这条消息生效。
- 实时语音通话中无法听写，请先挂断。按住说话时切换窗口，本次未发送的录音会被丢弃。

## v0.2.5.1 · 设置、搜索与群聊点名

按 `Ctrl+,` 打开设置。在「通用」调整主题、托盘和全局呼出键，在「对话与工具」查看「键盘快捷键」列表。想找 Codex，按 `Ctrl+F` 搜它的名字。

- 「订阅与模型」分为「本机 CLI」和「API 平台」。展开 Codex、Claude Code、DeepSeek Harness 或 Antigravity，查看各自的接入选项。
- 在主窗口按 `Ctrl+K` 搜聊天记录、群聊、助手和指令。翻完旧消息，点「回到最新」继续聊。
- 点群聊输入框里的「@ 点名」，可以一次选中多位助手。切到别的对话再回来，草稿和点名都还在。

![通用设置](docs/screenshots/18-settings.png)

[浅色界面](docs/screenshots/19-settings-light.png) · [本机 CLI](docs/screenshots/12-subscriptions-import.png) · [群聊点名](docs/screenshots/20-group-mentions.png) · [发布说明](docs/releases/v0.2.5.1.md)

## 零账号 P2P 加密多人群聊、双模式沙箱与双向 CLI 共享

无需 VPS、无需注册账号、无需第三方穿透软件：基于官方 **Iroh 1.2.0**（QUIC 自动 NAT 打洞 + 加密中继兜底 + TLS 1.3 E2EE，ALPN `starbot/p2p-chat/1`），在顶部菜单 **「工作区 → P2P 加密群聊」** 中与朋友建立端到端加密直连并安全共享本机 CLI（详见 [docs/P2P_CHAT.md](docs/P2P_CHAT.md)）：

- **双因子配对码鉴权**：生成匹配码时同步签发一次性 **6 位数字 PIN**（3 分钟有效，失败触发限流），通过后由房主本机手动确认对方昵称与 16 位设备指纹并写入本地信任列表，以后重连自动放行。
- **自动检测 Docker 与双模式远端沙箱**：
  - **模式 A（Docker 完整沙箱）**：检测到本机 Docker 与 `starbot-sandbox:latest` 镜像时自动启用，每次远端任务启动独立 `--rm` 限量容器、仅挂载 `sandbox/jobs/<jobId>/out -> /workspace/out` 并自动分块回传新产出文件（`.pptx/.mp4/.png` 等）。
  - **模式 B（轻量只读模式）**：未检测到 Docker 时自动降级，锁定空 `sandbox/` 目录、清空默认环境变量（仅按白名单透传 `PATH` 与必需变量）、强制只读参数且 Prompt 仅经 `stdin` 传入。
- **HTML / SVG 动画实时预览**：群聊中的 `html` / `svg` 代码块右上角提供 **「▶ 实时预览」**，在受限 `<iframe sandbox="allow-scripts">` 窗口中直接运行动画。

### Docker 沙箱镜像构建与代理 / 认证目录配置（Windows WSL2 & Linux）

```powershell
# 1. 构建极简沙箱镜像（预装 Node 22、Python 3、python-pptx、Pillow、ffmpeg 与 gemini-cli）
docker build -f Dockerfile.sandbox -t starbot-sandbox:latest .
```

- **免重登认证目录挂载**：先在宿主机运行一次 `gemini` 完成登录（凭据位于 `~/.gemini`）。容器启动时自动将该目录以读写模式挂载至 `/home/sandbox/.gemini:rw` 以支持 OAuth Token 自动刷新；如需自定义路径，请在启动程序前设置环境变量 `GEMINI_AUTH_DIR`。代理和环境变量的区别见[配置示例](docs/sandbox.env.example)。
- **容器内代理透传（`SANDBOX_PROXY_URL`）**：StarBot 会自动探测宿主机代理并把 `127.0.0.1 / localhost` 改写为 `host.docker.internal:<端口>`（Linux 下自动附加 `--add-host=host.docker.internal:host-gateway`）。Windows（Docker Desktop + WSL2）只需在代理客户端开启 **允许局域网连接**，或在界面 / `.env` 中配置 `SANDBOX_PROXY_URL=http://host.docker.internal:7890`。

### v0.2.5 · 批量处理与会话切换

拖入一个文件夹，选择「提取要点」，就能逐份整理资料。想换成自己的提示词，点「编辑要求」。并发数量和文件名筛选放在「更多设置」里。

- 打开一页 30 轮对话只需一次本地消息请求。长回复结束后，界面会更快显示剩余文字。
- 每个会话单独保留未发送的文字和附件。切换 Bot 时，刚选中的文件会留在原会话。
- 群聊里，发言很长的 Bot 会给其他成员留出上下文空间。原始聊天记录保持完整。

![批量处理窗口](docs/screenshots/09-batch-mapreduce.png)

[浅色界面](docs/screenshots/17-batch-light.png) · [发布说明](docs/releases/v0.2.5.md)

### v0.2.4 回顾

- **全站 UI「减法高定」与深浅双模统一度量衡**：
  - 彻底收敛旧版暗绿/暗蓝杂色底框与杂乱彩底胶囊，全站 10 个核心窗口（主工作台、星穹中枢、设置中心、插件/MCP、记忆本、顶部 Toast 通知、待发队列、语音录音栏、勾选框与滚动条）统一为纯中性黑白高反差体系，语义色严格克制于 `5.5px` 指示圆点；浅色模式升级为纯净雪白画布，零黑框残留。
  - **60fps 灵动视线追踪形象 & 团队自定义配色**：升级多款柔和陶瓷质感星穹小伴形象（黑瞳高亮、更高帧率平滑视线追踪、主界面放大居中呈现），支持在侧栏一键打开团队配色板自定义每个助手的颜色与风格。
  - **Apple 级紧凑小窗 & 自由划选局部复制**：重构小窗三态交互，消除窄屏遮挡；**聊天区（包括用户发言与助手回复）全面升级为自由鼠标拖动划选局部文字复制**，不再被迫整段复制。
- **双脑极速实时语音通话（前置快模型秒答 + 主脑深度接管）**：
  - 全新极简无彩单色「语音通话室」（深浅双模实时同步，60fps 声纹光环、音频律动条与实时滚动字幕），并内置「前置快速语言模型」路由开关与配置抽屉：日常寒暄、简短问答由轻量前置模型毫秒级应答；涉及代码、文件、浏览器或电脑操控等复杂任务时，先由前置模型立即口播自然应答，同时后台无缝拉起当前总管/旗舰主脑执行并播报结果，彻底解决深度思考模型打电话等太久的痛点。
- **「Bot 的电脑」重塑为 2026 现代分屏工作站**：
  - 移除复古 VNC 多层工具栏、常驻旧网址框与死黑空洞，改用居中硬件质感圆角显示器卡片（四角真圆角裁剪、接管态琥珀边环、悬停显示操控提示）、与左侧对话输入框齐平孪生的底部悬浮指令胶囊（支持「打开网址 / 发送文字」一键切换，快捷键条默认收起并在人工接管时自动浮现），配合 `1px` 极细建筑级分屏分割线与全新产物抽屉。
- **内置 `/ui-craft` 极简 UI/UX 设计技能 & 本机操控点击涟漪可视化**：
  - 内置技能库新增 `/ui-craft` 极简减法高定设计规范；本机电脑操控新增透明穿透点击涟漪浮层（不抢焦点、不拦截真实鼠标），让 AI 每一次点击都清晰可见。

| 纯白浅色模式主工作台 | 双脑低延迟语音通话室（深色） |
| :---: | :---: |
| ![纯白浅色模式主工作台](docs/screenshots/13-workspace-light.png) | ![双脑低延迟语音通话室](docs/screenshots/14-dual-brain-voice.png) |

| 「Bot 的电脑」极简分屏工作站（深色 · 人工接管态） | 「Bot 的电脑」极简分屏工作站（浅色 · 观看态） |
| :---: | :---: |
| ![Bot 的电脑深色接管态](docs/screenshots/15-cloud-pc-modern-dark.png) | ![Bot 的电脑浅色观看态](docs/screenshots/16-cloud-pc-modern-light.png) |

### v0.2.3 回顾：一键导入本地智能体会话 + 原厂编码引擎内置

- **导入本地智能体会话（Codex / Claude Code / DeepSeek / Antigravity）**：
  - 全程只读并发扫描本机 **Codex**（`~/.codex/sessions`）、**Claude Code**（`~/.claude/projects`）、**DeepSeek Harness**（`~/.dsh/sessions`，支持多帧 `.jsonl.zstd` 批处理解压）与 **Antigravity**（`transcript.jsonl` + 会话标题库）历史对话，扫描界面实时跳动四家条数。
  - 支持按来源筛选、关键词搜索、指定导入目标助手与多选一键导入；重复导入同一外部会话时自动**增量追加新回合（「顺带刷新已导入会话」）**，导入后直接在 StarBot 中无缝续聊。
  - 可从左侧栏「最近会话 → 导入」、顶部菜单「工作区 → 导入本地会话」或「设置 → 工作区与安全」随时打开。

### v0.2.2 核心亮点：原厂编码引擎内置与四级零门槛上手阶梯

> 不同模型的原厂客户端与订阅本就是体验最完整、性价比最高的方案。`v0.2.2` **绝不抢夺或替换你的原厂订阅**，而是直接把主流原厂编码代理作为一等公民内置到 StarBot 中，并提供清晰下载指引与可无损撤回的安全钩子同步：

- **新增两大原厂订阅引擎适配器**：
  - **`DeepSeek Harness`（`deepseek_harness`）**：国内最简零 Key 试用首选——安装并登录 DeepSeek Harness 即可领取官方 2 元新人体验额度，StarBot 自动检测直连（支持本机服务与 UTF-8 CLI 双通道）。
  - **`Claude Code`（`claude_code`）**：直接复用本机 Claude Pro / Max 原厂订阅（流式正文 + 思考过程 + 真实 Token 计量），无需购买昂贵按量 API。
  - 连同已内置的 **`OpenAI Codex`** 与 **`Antigravity ACP`**，凑齐四大原厂编码引擎。
- **可选安全钩子与生态同步（保留原厂订阅 · 一键无损撤回）**：在「设置 → 订阅与模型 → 本机 CLI」中展开对应工具，支持查看官网下载链接、一键复制安装命令、一键同步 StarBot 的全局规则、长期记忆、自定义 Skills、Codex MCP 与 Claude Code `PreToolUse` 安全拦截钩子，所有改动均写入显式受管区块，随时一键无损撤回。
- **推荐新手四级上手阶梯**：
  1. **国内最快零 Key 体验**：安装 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)（`npm install -g @deepseek-ai/dsh`）登录即领 2 元额度直接开聊；
  2. **免费额度扩充 / 多模型混搭**：前往 [硅基流动 SiliconFlow](https://cloud.siliconflow.cn/i/DeG8SDq5)（*注：含作者邀请码，新用户注册双方均可获赠官方免费额度，完全自愿，也可自行前往官网*）或智谱 `GLM-4-Flash` / 阿里云百炼 / 火山方舟领额度导入模型池；
  3. **重度开发满血主力**：本机安装并登录 [Claude Code](https://docs.anthropic.com/en/docs/claude-code/overview) 或 [OpenAI Codex](https://github.com/openai/codex)，直接复用自己的原厂订阅；
  4. **7×24 云电脑进阶**：需要电脑关机也能挂机看屏操控时，租一台 Windows 云主机（如 [雨云 Rainyun](https://www.rainyun.com/MTI4ODA4OQ==_)，*含作者邀请链接，完全自愿，任意同类云主机皆可*）接入「Bot 的电脑」。

### v0.2.1 重点回顾

- **首次启动新手引导（OOBE）与零 Key 友好上手**：全新电脑首次打开且尚未接入模型时，自动弹出三步引导——自动体检本机 `Antigravity / Codex / Ollama`，并提供硅基流动、智谱 `GLM-4-Flash`、阿里云百炼、火山方舟（豆包）、DeepSeek、Kimi 等一键直达免费/国内直连配置入口；未配置模型直接发言时，聊天报错卡片直接提供「一键接入 AI 大脑（1 分钟）→」按钮，配完自动重发。
- **按平台单独导入 API Key，不再误覆盖全队**：设置中心「订阅与模型」每张厂商卡片均支持直接点击导入/管理 Key，默认「仅保存到模型池（不改动现有助手）」，并新增「只填补未配置助手」「仅修改当前助手」「统一应用给全部助手」四档精确作用域；角色编辑页取消默认全队覆盖，所有助手均可自由混搭不同模型。
- **主次叙事视觉重塑与界面降噪**：「总管」升级专属星穹机甲 Bot 视线追踪头像与左侧栏独立主角大卡，其余专业顾问默认收纳进可折叠「专业团队」抽屉；全面简化大标题文案（如统一为「Bot 的电脑」「真实用量」），隐藏正常状态下的冗余底部小字，并全局根除 WPF 白色虚线焦点框。
- **原生总管直连实时语音通话**：语音通话升级为直接对接当前总管/助手的真实模型与完整工具链（边聊边操作电脑、查日志、调子智能体，支持随时开口打断），不再中转为事后会议纪要。
- **自动长短期记忆、下一句输入预测与真实 Token 用量统计**：对话自动提炼并落盘长短期记忆（记忆本支持长期/短期分栏与一键提升）；回复完成后自动在输入框上方给出下一句预测建议（`Tab` 采纳 / 一键发送）；用量面板自动回填本轮与会话累计输入/输出/思考 Token 与缓存命中率。
- **加固一键编译脚本并自动创建桌面快捷方式**：`build-desktop.ps1` 自动匹配带依赖的 Python 与本地 `.dotnet` 目录，编译完自动产出压缩独立版 EXE 并在桌面创建「星穹小伴」快捷方式。

| 首次启动新手引导（本机体检 + 国内免费/直连平台） | 订阅与模型单平台一键导入（防误覆盖全队） |
| :---: | :---: |
| ![新手引导](docs/screenshots/11-onboarding-wizard.png) | ![订阅与模型导入](docs/screenshots/12-subscriptions-import.png) |

## 快速开始

### 1. 下载安装包

下载 [Windows x64 独立版](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.5.1)。本次只发布 Windows 程序，Android 用户仍可从 [v0.2.0](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.0) 获取 APK。

Windows 10/11 x64 用户下载独立版 EXE，双击打开，跟着首次「新手引导」选择本机引擎或填入 API Key 即可开始聊天。包内已嵌入 Python 引擎与 .NET 8 桌面运行时，无需额外装环境。Android 8 及以上用户安装 APK 后，与电脑配对即可使用。

### 2. 从源码启动浏览器界面

在 Windows 安装 Python 3.11 或更高版本后，运行以下命令。

```powershell
git clone https://github.com/nanf4679-NAV/StarBot-V0.2.git starbot
cd starbot
.\START.cmd
```

### 3. 自行编译原生客户端

Windows 构建需要 x64 .NET 8 SDK 和 Python 3.11+。脚本会自动定位带依赖的 Python 与本地 `.dotnet` 目录，构建 `dist/StarBot-v0.2.6-preview.4-win-x64-standalone.exe` 并在桌面自动创建「星穹小伴」快捷方式。

```powershell
python -m pip install pyinstaller cryptography iroh
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-desktop.ps1
```

Android 构建需要 JDK 17+、Android SDK Build-Tools 和平台的 `android.jar`。准备自己的签名库，将密钥别名填入 `AGY_KEY_ALIAS`，密码放入环境变量 `AGY_ANDROID_SIGNING_PASSWORD`。

```powershell
python -B .\android\build.py --build-tools "$env:AGY_BUILD_TOOLS" --android-jar "$env:AGY_ANDROID_JAR" --keystore "$env:AGY_KEYSTORE" --alias "$env:AGY_KEY_ALIAS" --output .\dist\StarBot-Android.apk
```

### 可选配置

使用内置本地模型时，在源码目录运行下面的命令，下载 CPU 运行时和 GGUF 模型。如需同时安装 Vulkan 和 CPU，将参数改为 `-Backend both`。当前 Vulkan 探测选择 NVIDIA 设备。自定义数据目录时，给脚本和桌面程序设置同一个绝对路径 `AGY_LOCAL_ENGINE_DIR`。已有 GGUF 文件可以用 `AGY_LOCAL_MODEL_FILE` 指定。安装完成后重启桌面程序，把助手切到内置模型。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Setup-Local-Model.ps1 -Backend cpu
```

希望电脑关机后继续聊天，需要先配置[自托管接力服务](relay_server.py)、HTTPS、模型凭据和设备配对。需要电脑文件的任务等待电脑重新上线。

运行测试可用 `python -B -m unittest discover -s tests`。部分集成测试需要浏览器、屏幕或 Docker 环境。

Windows 还可以在独立桌面运行两组离线检查。它们使用临时数据，需要 `pywin32`。第一组通过模拟引擎验证交互，需要 .NET 8 桌面 SDK 和本地 WebView2 构建依赖。第二组启动指定的独立版两次，核对历史恢复、附件原文和窗口切换。

```powershell
python -B qa/desktop_offline.py
python -B qa/native_desktop_smoke.py dist/StarBot-v0.2.6-preview.4-win-x64-standalone.exe
```

本版快照受文件大小限制，回滚可能覆盖后续编辑。请为重要文件另存备份。批处理和知识库导入建议先用纯文本试用。

---

## 核心特性一览

### 1. 100X 极速吞吐引擎：32 路子代理池 × 批量百路 Map-Reduce × 零延迟底座
- **批量处理** 支持文件、文件夹、网页链接和逐行清单。每批最多 100 项，默认同时处理 16 项，可选 4、8、16、24 或 32 项。完成后可生成汇总报告，并导出 CSV、Markdown 或 JSON。
- **底层全链路零阻塞提速**：单轮多个只读/搜索/RAG 工具自动 `ThreadPoolExecutor` 真并行 + 会话/批次共享零毫秒缓存；外部 Stdio MCP 升级为**常驻温热进程池**（后续调用从 `3500ms → 15ms`）；全局任务并发槽扩至 8 路。
- **智能极速分流（Auto-Router）**：底部栏一键开启「⚡ 分流」，轻量问答/翻译自动秒切 `dsv4.1` 直出，复杂工程/重构保留旗舰大脑，每条极速回复附带 **「🧠 用旗舰重答」** 一键升档。
- **`Ctrl+K` 极速指令面板 & 多角色串联流水线 & 自愈验证闭环**：在主窗口按 `Ctrl+K` 模糊呼出 **剪贴板闪电处理**（秒译/秒解报错/总结并一键回写）、4 套内置 **多角色串联流水线**（调研→拆解→报告 / 拆解→实施→审查等），以及改完代码自动跑单测、失败自动读报错修复至绿灯的 **自动验证自愈闭环（Auto-Verify Loop）**。
- **三条子代理调度通道全打通**：Antigravity ACP 原生 stdio MCP 自动挂载、OpenAI Function Calling (`spawn_subagents`)、通用显式高并发模式（`⚡ 高并发子代理`），支持最高 **32 路**并行且共享本地 RAG 与缓存。

### 2. 完整 6 大 Agent OS 核心引擎
| 能力支柱 | 核心模块 | 关键亮点 |
| --- | --- | --- |
| **外部 MCP 生态中心** | [`agent_extensions.py`](agent_extensions.py) | 图形化挂载任意外部 Stdio MCP Server（GitHub / Filesystem / SQLite / Fetch / 自定义脚本），支持实时 `tools/list` 探测与跨通道同步。 |
| **Skills 标准化技能 SOP** | [`agent_extensions.py`](agent_extensions.py) | 内置 5 套高频工程 SOP（`/code-review`、`/bug-hunt`、`/research-brief`、`/doc-extract`、`/daily-digest`），支持中文 `/技能名` 快捷调用、常驻注入与工作区 `.agent/skills/*/SKILL.md` 自动发现。 |
| **零依赖本地知识库 (RAG)** | [`agent_extensions.py`](agent_extensions.py) | 基于内置 **SQLite FTS5 + 中英文混合分词 + BM25 检索**，无需外部向量数据库即可导入本地代码库与文档目录，支持 `@引用` 与 Agent 自动检索。 |
| **真实浏览器操控 (CDP)** | [`browser_agent.py`](browser_agent.py) | 零第三方依赖的纯原生 **RFC 6455 WebSocket + Edge/Chrome CDP** 引擎；支持可视化/无头切换、DOM 元素编号快照交互（点击/填表/滚动/JS 求值）、持久化登录态与手动关窗自愈。 |
| **写前快照 Diff 与分级安全** | [`checkpoints.py`](checkpoints.py) / [`permissions.py`](permissions.py) | `严格审批 / 平衡模式 / 工作区自治` 三档权限策略；安全只读/测试命令白名单；破坏性高危命令硬拦截；每次文件改写自动留存快照、生成 Unified Diff 并支持撤销受支持的改动；全链路写入 `audit.jsonl`。 |
| **后台自动化与目录值守** | [`automations.py`](automations.py) | 支持**每日定时 / 固定间隔 / 5 段 Cron 表达式 / 本机文件夹新增变更监听**；内置任务槽位忙自动重试与桌面完成弹窗提醒。 |

### 3. 纯原生多端体验与离线接力
- **Windows 纯原生三态桌面形态**：主工作台窗口、置顶悬浮迷你小窗、透明像素胶囊桌面小伴三态无缝切换，切换期间不丢草稿、不断任务、不断实时语音。
- **多角色小队协作 & 上下文管理**：内置 8 位可自定义专家角色，支持私聊、群聊、总管路由派单、多角色 Swarm 协同、`@ 引用` 上下文注入、`🗜 压缩` 长对话摘要压缩、以及任务运行期**排队续发**。
- **Android 纯原生客户端 + 云端离线接力**：
  - 电脑在线时，手机/平板经局域网固定证书 TLS 直连本机工作台，远程委派电脑执行本机任务。
  - 电脑关机或离网时，自动无缝切换至自托管接力服务（[`relay_server.py`](relay_server.py)）继续对话；涉及本机文件的任务自动挂起为「等待电脑上线」，电脑重连后按原角色单次精准执行。

---

## 系统架构

```mermaid
flowchart TD
    subgraph Clients["纯原生客户端层"]
        Win[".NET 8 WPF 桌面端<br/>主工作台 / 置顶小窗 / 像素小伴"]
        And["Android 100% 原生客户端<br/>局域网 TLS 直连 + 离线自动故障切换"]
        Side["Antigravity Sidecar 插件<br/>IDE 侧栏嵌入"]
    end

    subgraph Core["本地 Agent OS 引擎（Python 3.11+ 标准库）"]
        API["app.py / native_engine.py<br/>回环 HTTP + 会话令牌鉴权"]
        Orch["engine.py / agent_loop.py<br/>多角色路由 · Swarm · 上下文压缩"]
        Pool["subagent_pool.py<br/>强模型 × dsv4.1 2~10 路并发池"]
        Ext["agent_extensions.py<br/>外部 Stdio MCP · Skills SOP · FTS5 RAG"]
        Safe["permissions.py / checkpoints.py<br/>三档权限 · 高危拦截 · Diff 快照回滚 · 审计"]
        Auto["browser_agent.py / automations.py<br/>Edge/Chrome CDP · Cron/文件夹值守"]
    end

    subgraph Models["多大脑后端 & 离线接力"]
        ACP["Antigravity ACP / Codex"]
        Cloud["OpenCode Go / xAI Grok / OpenAI 兼容 API"]
        Local["Ollama / LM Studio / llama.cpp"]
        Relay["relay_server.py（可选自托管）<br/>电脑关机云端离线续聊"]
    end

    Win --> API
    And -->|在线局域网 TLS| API
    And -->|电脑离线自动切换| Relay
    Side --> API
    API --> Orch
    Orch --> Pool
    Orch --> Ext
    Orch --> Safe
    Orch --> Auto
    Orch --> ACP
    Orch --> Cloud
    Orch --> Local
    Pool --> Cloud
    API <-->|增量同步与离线任务回补| Relay
```

---

## 界面实拍预览

> 以下全部截图均在空白隔离测试目录中采集，不包含任何个人数据、真实路径或凭据信息。

| Agent 主工作台（三栏原生星空界面） | 批量处理（最多同时处理 32 项） |
| :---: | :---: |
| ![Agent 主工作台](docs/screenshots/01-agent-workspace.png) | ![批量处理](docs/screenshots/09-batch-mapreduce.png) |

| `Ctrl+K` 极速指令与流水线面板 | 强模型 × `deepseek-v4.1-flash` 高并发子代理池 |
| :---: | :---: |
| ![Ctrl+K 极速指令面板](docs/screenshots/10-command-palette.png) | ![高并发子代理池](docs/screenshots/02-dsv41-subagent-pool.png) |

| 外部 Stdio MCP 服务挂载中心 | Skills 标准化技能 SOP 库 |
| :---: | :---: |
| ![MCP 扩展中心](docs/screenshots/03-mcp-extensions.png) | ![Skills 技能 SOP](docs/screenshots/04-skills-sop.png) |

| 文件写前快照 Unified Diff 与一键回滚 | 三档分级权限策略与命令白名单 |
| :---: | :---: |
| ![Diff 与一键回滚](docs/screenshots/05-diff-rollback.png) | ![权限策略与白名单](docs/screenshots/06-permissions-policy.png) |

| 后台自动化调度与目录值守 | 真实浏览器操控引擎（Edge / Chrome CDP） |
| :---: | :---: |
| ![自动化值守中心](docs/screenshots/07-automations.png) | ![浏览器 CDP 引擎](docs/screenshots/08-browser-cdp.png) |

---

## 首次使用配置与隐私安全保证

1. **零内置账号与零硬编码密钥**：本源码仓库不包含任何个人 API Key、OAuth 登录态、服务器地址或历史对话。首次运行后，请在界面右上角「**成员与模型配置**」或「**更多 → 设置**」中按需填入您自己的模型 API Key（或连接本机已登录的 Antigravity ACP / Codex / Ollama）。
2. **本地加密隔离存储**：Windows 上所有敏感 API Key 与语音密钥均通过系统级 **Windows DPAPI**（绑定当前登录用户）加密存储于当前桌面数据目录的 credentials 子目录中。
3. **更多安全细节**：请参阅 [SECURITY.md](SECURITY.md) 与 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

---

## 项目目录结构

```text
.
├── app.py                   # 回环 HTTP API 网关与 Web 静态服务
├── native_engine.py         # 供 .NET 8 WPF 嵌入的无头原生引擎入口（含 --mcp-subagent）
├── engine.py                # 核心任务编排器、会话存储、多角色派单与 Swarm 调度
├── agent_loop.py            # 通用 Agent 工具调用循环（支持 Function Calling 与高并发子代理）
├── subagent_pool.py         # 强模型 × deepseek-v4.1-flash 32 路高并发子代理池（含 429 重试与 MCP 桥接）
├── turbo_engine.py          # 100X 极速引擎：批量百路 Map-Reduce、智能分流、多角色流水线与剪贴板闪电处理
├── agent_extensions.py      # 外部 Stdio MCP 管理、Skills SOP 技能库、SQLite FTS5 本地知识库
├── browser_agent.py         # 零依赖 RFC 6455 WebSocket + Edge/Chrome CDP 浏览器引擎
├── permissions.py           # 三档权限策略、安全命令白名单、高危硬拦截与 audit.jsonl 审计
├── checkpoints.py           # 文件写前快照、Unified Diff 生成与一键撤销回滚
├── automations.py           # 定时 / 间隔 / 5 段 Cron / 文件夹监听后台值守调度器
├── providers.py             # Antigravity ACP / 本地模型 (Ollama/LM Studio/llama.cpp) 适配
├── connectors.py            # Codex / OpenCode Go / xAI Grok / OpenAI 兼容 API 连接器
├── computer_use.py          # Windows 本机文件、命令、桌面键鼠操控与安全边界
├── voice.py                 # 实时语音 SDP 交换与语音派单桥接
├── tablet.py                # Android 局域网固定证书 TLS 代理与设备配对
├── relay_server.py          # 可选自托管云端离线接力服务
├── relay_sync.py            # 电脑端离线接力增量同步与断线续传任务回补
├── roles.json               # 默认 8 位专家角色模板（无密钥、无端点）
├── windows_native/          # .NET 8 WPF 纯原生 Windows 客户端源码（C#）
├── android/                 # 100% 原生 Android 客户端源码（Java）与零 Gradle 构建脚本
├── sidecars/                # Antigravity IDE 侧栏 Sidecar 插件
├── web/                     # 轻量浏览器预览端静态资源
├── tests/                   # 124 项端到端与模块单元测试套件
├── tools/pack_source.py     # 自动脱敏源码打包工具
├── docs/                    # 架构手册与脱敏界面截图
├── SECURITY.md              # 安全模型与隐私说明
├── CONTRIBUTING.md          # 贡献与开发指南
└── LICENSE                  # 项目自定义许可证
```

---

## 许可与独立声明

- 本版本采用[MITNC-1.0 NAV 修订版](LICENSE)，请在许可范围内使用、二次开发和贡献（请参阅 [CONTRIBUTING.md](CONTRIBUTING.md)）。
- **独立项目声明**：本项目为独立的源码公开客户端与编排工具，与 Google、Antigravity、OpenAI、DeepSeek、xAI、阿里云百炼或任何第三方模型厂商均无官方隶属或背书关系。各第三方服务与 CLI 工具的使用均受其各自服务条款约束。
