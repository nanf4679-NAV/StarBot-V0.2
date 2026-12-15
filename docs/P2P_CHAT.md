# StarBot 零账号 P2P 加密多人群聊、双模式沙箱与双因子配对指南

## 一、核心安全架构总览

1. **零账号 Iroh P2P 加密穿透（ALPN `starbot/p2p-chat/1`）**：
   - 基于官方 Rust `iroh 1.2.0` 原生绑定，内置 QUIC NAT 自动打洞 + 加密中继兜底 + TLS 1.3 端到端加密。
   - 无需 VPS、无需注册账号、无需第三方穿透软件；本机数据目录自动持久化 `p2p_node.key`（稳定 Node ID）。
2. **轻量双因子配对码鉴权（免外部验证器 App）**：
   - 生成匹配码（`starbot-p2p:...`）时同步生成独立 **6 位随机数字 PIN 码**（仅 **3 分钟有效**、**一次性使用**，绝不写进匹配码）。
   - 朋友首次加入需同时提供匹配码 + 6 位 PIN（连续输入错误自动触发 60 秒限流 `RATE_LIMITED`）。
   - PIN 校验通过后，房主本机弹出手动确认框核对对方昵称与 16 位设备指纹；点击 **「允许并信任」** 后写入本地信任列表 `p2p_trusted_peers.json`，后续断线重连自动放行，亦可随时一键撤销信任。
3. **自动检测 Docker 与双模式远端沙箱（`origin: 'local' | 'remote'`）**：
   - 本机自己发起（`local`）保持原有完整权限不变；朋友通过 P2P 发起（`remote`）自动切换双模式：
   - **模式 A · Docker 完整沙箱**（检测到 `docker info` 可用且 `starbot-sandbox:latest` 镜像已构建时自动启用）：
     - 每次远端任务拉起独立 `--rm` 一次性容器（限制 `1g` 内存、`1.5` CPU、`256` 进程、`--cap-drop=ALL`、`no-new-privileges` 与 120 秒超时熔断）；
     - 每个任务将独立的输出目录挂载到容器的 `/workspace/out`。如果本机有对应工具的认证目录，还会挂载该目录。
     - 自动读写挂载宿主机 `gemini-cli` 登录认证目录（默认 `~/.gemini -> /home/sandbox/.gemini:rw`），支持 OAuth Token 自动刷新，免容器内重登；
     - 自动透传 `SANDBOX_PROXY_URL`（未显式填写时自动读取宿主机环境变量或 Windows 系统代理，并将 `127.0.0.1 / localhost` 改写为 `host.docker.internal`）；
     - 任务结束后自动扫描 `/workspace/out` 新产出文件（`.pptx/.mp4/.png/.pdf` 等），经 `FILE_ATTACHMENT` 分块加密（256 KiB/块 + 磁盘随机落盘 + SHA-256 校验 + 默认 100 MB、最高 200 MB 单文件上限）自动回传给全群。
   - **人类双向原图 / 视频 / 文件加密直传**：
     - 直接从主界面左侧栏 **「P2P 加密群」** 进入一体化原生舞台，支持点击 `+` 选文件、直接拖放文件到聊天画布、或 `Ctrl+V` 粘贴剪贴板截图，可附加配文与「仅人类可见」标记；
     - 图片在消息流内直接渲染高清圆角缩略图，点击调用内置 **图片灯箱（无级缩放、拖拽平移、旋转、全屏、另存为）**；视频渲染电影级预览卡，点击调用内置 **视频播放器（画面缩放、可拖进度条、倍速与全屏）**。
   - **模式 B · 轻量只读模式**（未检测到 Docker 或镜像未构建时自动降级）：
     - 锁定空目录 `<data_dir>/sandbox/` 为 `cwd`；清空默认环境变量（不继承宿主机全部 `os.environ`），仅按极简白名单透传 `PATH` 与该 CLI 必需变量；强制附加只读 `remoteArgs`（如 `--approval-mode plan`），Prompt 仅走 `stdin` 防注入。
4. **HTML / SVG 动画实时预览**：
   - 群聊消息中的 `html` / `svg` 代码块右上角自动出现 **「▶ 实时预览」** 按钮，点击后在受限的 `<iframe sandbox="allow-scripts" referrerpolicy="no-referrer">`（无 `allow-same-origin`、禁用宿主对象与全部浏览器权限）中安全运行交互动画与演示。

---

## 二、Docker 沙箱镜像构建与代理/认证目录配置（Windows Docker Desktop + WSL2 / Linux）

### 1. 构建沙箱镜像（仅需执行一次）

在仓库根目录执行（已提供极简 [Dockerfile.sandbox](../Dockerfile.sandbox)，内置 Node 22、Python 3、`python-pptx`、`pillow`、`matplotlib`、`ffmpeg`、中文字体与 `@google/gemini-cli`）：

```powershell
# Windows PowerShell / Linux 通用
docker build -f Dockerfile.sandbox -t starbot-sandbox:latest .
```

构建完成后，在 StarBot 左侧栏进入 **「P2P 加密群」**，点击右上角 **「沙箱与共享 → 重检 Docker」**，状态灯会自动切换为绿灯 **「● 模式 A · Docker 完整沙箱」**。

### 2. 配置 Docker 代理

通常可以保留自动检测。需要指定代理时，在「沙箱与共享」的高级设置中填写代理地址，或设置环境变量 `SANDBOX_PROXY_URL`。

也可以把 [sandbox.env.example](sandbox.env.example) 中的 `SANDBOX_PROXY_URL=` 这一行添加到当前数据目录的 `.env`，在等号后填入容器可以访问的地址。已有同名配置时修改原行即可。请保留文件里的其他设置，不要把自己的 `.env` 放入源码或安装包。

Windows 新安装默认使用 `%LOCALAPPDATA%\StarryCompanion`。仅旧目录存在聊天数据库时使用 `%LOCALAPPDATA%\Agy Workbench`。启动时指定了 `--data-dir` 则使用该目录。

StarBot 优先使用界面设置，其次是进程环境变量、数据目录的 `.env` 和源码目录的 `.env`。都未指定时，再尝试常见代理环境变量和系统代理。容器内通过 `host.docker.internal` 访问宿主机，端口按本机配置填写。

### 3. 指定本机工具的认证目录

例如在本机终端完成 Gemini CLI 登录后，默认认证目录是 `~/.gemini`。启用 Docker 模式共享该工具时，这个目录会以读写方式挂载到容器内的 `/home/sandbox/.gemini`，方便工具刷新登录信息。请只向信任的成员开放工具，并注意账户额度。

如需改用其他认证目录，在启动 StarBot 的进程环境中设置相应变量并重新打开程序。以下变量不会从 `.env` 读取。

| 工具 | 环境变量 |
| --- | --- |
| Gemini CLI | `GEMINI_AUTH_DIR` |
| Claude Code | `CLAUDE_AUTH_DIR` |
| Codex | `CODEX_AUTH_DIR` |
| DeepSeek Harness | `DSH_AUTH_DIR` |

---

## 三、本机双开实测步骤

```powershell
$exe = ".\dist\星穹小伴.exe"
Start-Process $exe -ArgumentList "--data-dir", "$env:TEMP\starbot-p2p-alice"
Start-Process $exe -ArgumentList "--data-dir", "$env:TEMP\starbot-p2p-bob"
```

1. **双因子配对验证**：实例 A 打开 **「工作区 → P2P 加密群聊」** 点击「生成匹配码与 6 位 PIN」→ 实例 B 粘贴匹配码并先故意输错 PIN（触发 `INVALID_PIN` 拒绝），再输入正确 6 位 PIN → 实例 A 弹出设备指纹手动确认框，点击「允许并信任」即完成端到端加密直连（之后断开重连免 PIN 自动放行）。
2. **HTML / SVG 实时预览验证**：发送或让 AI 输出一段 ```` ```svg ```` 或 ```` ```html ```` 动画代码块，点击代码块右上角 **「▶ 实时预览」**，即可在受限 `<iframe sandbox="allow-scripts">` 中直接运行动画。
3. **Docker 产出文件自动回传验证**：在安装并构建 `starbot-sandbox:latest` 后，实例 A 勾选开放 `Gemini CLI`，实例 B 发送 `@房主A/gemini 用 python-pptx 生成一份 3 页演示文稿保存到 /workspace/out/demo.pptx`，完成后群内双方立即收到带校验值的 `demo.pptx` 下载卡片。
