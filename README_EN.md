# StarBot (星穹小伴)

[简体中文](README.md) | **English**

[![License: MITNC-1.0 NAV](https://img.shields.io/badge/License-MITNC--1.0%20NAV-7c3aed.svg)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-.NET%208%20WPF%20Native-3b82f6.svg)](windows_native/)
[![Backend](https://img.shields.io/badge/Engine-Python%203.11+%20Stdlib-10b981.svg)](app.py)
[![Android](https://img.shields.io/badge/Android-100%25%20Native%20Java%20Views-f59e0b.svg)](android/)
[![Latest release](https://img.shields.io/github/v/release/nanf4679-NAV/StarBot-V0.2)](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/latest)

> This project’s own code is available under the [MITNC-1.0 NAV variant](LICENSE). Eligible users may use, modify, redistribute and commercialize it free of charge. The exclusions cover Anthropic, its affiliates as defined in the license, its direct and indirect subsidiaries, and current employees of Anthropic and those subsidiaries even in a personal capacity.
>
> Do not act for or sublicense to excluded parties or integrate the work into products or services of Anthropic or its subsidiaries. Independent users may use Claude, Claude Code or APIs for their own non-Anthropic purposes. Retain the full license and copyright notice. Section 2 applies to derivatives. Earlier grants and separate licenses are unaffected.

Give your AI assistant a task on Windows, keep a compact window beside your work, and check progress from a paired Android device. Choose your own local model or API provider.

[Windows preview](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.6-preview.4) · [Windows v0.2.5.1](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.5.1) · [Android v0.2.0](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.0) · [All tags](https://github.com/nanf4679-NAV/StarBot-V0.2/tags)

![StarBot desktop workspace](docs/screenshots/21-preview-workspace.png)

## Windows v0.2.6-preview.4

Press `Ctrl+,` to open Settings and manage [web search and computer control](docs/screenshots/22-chat-permissions.png) under Chat and Tools. Both permissions start off and last only for the current session. This update also fixes a sign-in prompt that could appear after signing in to the DeepSeek Harness desktop app. [Release notes in Chinese](docs/releases/v0.2.6-preview.4.md)

## Resume an interrupted task

Press `Ctrl+J` to see recent tasks. Open a task that needs attention to return to its conversation.

- In a group chat, retry just the member who missed a reply. Check earlier file changes before retrying.
- Press `Enter` during a reply to queue another message. If the receipt is lost, Retry reuses the original request ID. Editing and sending it again starts a new task.
- Changing folders or revoking permissions pauses affected messages. Move a message back to the composer to review it. Drafts and queues last until the app exits.
- Open the model picker to refresh the list of available models. Switching chats no longer launches a CLI to look them up. Permission to include local results applies only to the current message.
- Hang up a live voice call before using dictation. Switching windows while holding the push-to-talk button discards the unsent recording.

## v0.2.5.1 · Settings, search and group mentions

Press `Ctrl+,` to open Settings. General includes the theme, tray behavior and the global shortcut for opening StarBot. Find the Keyboard Shortcuts list under Chat & Tools. Use `Ctrl+F` to find a setting by name.

- Subscriptions & Models now separates local CLIs from API providers. Expand Codex, Claude Code, DeepSeek Harness or Antigravity for setup options.
- In the main window, press `Ctrl+K` to find messages, groups, assistants and commands. Jump back to the latest message when you're done reading.
- Use `@` to pick several assistants in a group chat. Your selection stays with the draft when you switch conversations.

![General settings](docs/screenshots/18-settings.png)

[Light theme](docs/screenshots/19-settings-light.png) · [Local CLIs](docs/screenshots/12-subscriptions-import.png) · [Group mentions](docs/screenshots/20-group-mentions.png) · [Release notes in Chinese](docs/releases/v0.2.5.1.md)

### v0.2.5 · Batch processing and faster chat navigation

Drop a folder into the batch window and choose a task. Edit the instructions when you need a custom prompt. File filters and concurrency controls live under More settings.

- A page of 30 turns loads in one local history request. Long responses finish displaying sooner.
- Drafts and unsent attachments stay with their conversation when you switch bots.
- In group chats, a long message now leaves room for other speakers in the model context. Stored messages remain intact.

![Batch processing on Windows](docs/screenshots/09-batch-mapreduce.png)

[Light theme](docs/screenshots/17-batch-light.png) · [Release notes in Chinese](docs/releases/v0.2.5.md)

### Earlier in v0.2.4

- **Unified 2026 Minimalist Design System (Full Dark & Pure-White Light Parity)**:
  - Standardized all 10 desktop views (Main Workspace, Starry Hub, Settings, Extensions/MCP, Memory Book, Toasts, Queue Bar, Voice Dictation Bar, CheckBoxes, and ScrollBars) onto one high-contrast neutral monochrome scale with `5.5px` semantic dots — removing legacy tinted dark boxes in Light mode and colored badge clutter.
  - **60fps Eye-Tracking Mascot Variants & Custom Team Colors**: Smoother 60fps gaze tracking with crisp dark pupils, larger hero presence, multiple ceramic-style companion silhouettes, and a live custom palette picker for your agent team.
  - **Refined Compact Window & Free Drag-to-Select Partial Copy**: Clean, non-overlapping compact mini-window layout plus full partial text drag-selection on both user prompts and assistant replies.
- **Dual-Brain Low-Latency Voice Studio (Fast Front-End LLM + Deep Lead Escalation)**:
  - Redesigned achromatic Voice Studio window (live Dark/Light sync, 60fps sound rings, live captions, inline Fast Front-End LLM settings sheet). Simple conversational turns get instant sub-second spoken replies from the lightweight front-end model; tool/code/computer tasks trigger an immediate natural spoken acknowledgement while escalating seamlessly to the main Lead agent in parallel.
- **Modernized Split-Screen "Bot's PC" Workstation**:
  - Replaced the legacy VNC-style stacked toolbars and black letterbox void with a centered hardware-bezel Monitor Card (true rounded-corner clipping, amber takeover bezel ring, hover control hint), a bottom floating command capsule aligned flush with the Chat Composer (one-click URL / Type toggle + collapsible hotkey strip revealed during Takeover), a `1px` architectural hairline splitter, and an updated Artifacts Drawer.
- **Built-in `/ui-craft` Design Skill & Local Click-Ripple Overlay**:
  - Added the built-in `/ui-craft` minimalist UI/UX skill plus a click-through transparent ripple marker overlay whenever the agent clicks on the local desktop.

| Pure-White Light Workspace | Dual-Brain Voice Studio (Dark) |
| :---: | :---: |
| ![Pure-White Light Workspace](docs/screenshots/13-workspace-light.png) | ![Dual-Brain Voice Studio](docs/screenshots/14-dual-brain-voice.png) |

| Modern Split-Screen "Bot's PC" (Dark · Takeover) | Modern Split-Screen "Bot's PC" (Light · Watch) |
| :---: | :---: |
| ![Bot's PC Dark Takeover](docs/screenshots/15-cloud-pc-modern-dark.png) | ![Bot's PC Light Watch](docs/screenshots/16-cloud-pc-modern-light.png) |

### Earlier in v0.2.3

- **Import Local Agent Sessions (Codex / Claude Code / DeepSeek / Antigravity)**:
  - Read-only concurrent scanner traverses local conversation histories across **Codex**, **Claude Code**, **DeepSeek Harness** (including multi-frame `.jsonl.zstd`), and **Antigravity** with real-time per-agent counts.
  - Filter by source, search by title/workspace, pick a target StarBot assistant, multi-select to import, and automatically **incrementally refresh** previously imported sessions with newly added turns — then continue chatting seamlessly inside StarBot.

### Earlier in v0.2.2

- **Built-In Native Coding Agent Engines (Keep Your Own Subscriptions)**:
  - Added native **`Claude Code`** (`claude_code`) adapter with live `stream-json` text/thinking streaming and exact token metering — directly reuses your Claude Pro/Max subscription without burning pay-as-you-go API credits.
  - Added native **`DeepSeek Harness`** (`deepseek_harness`) adapter with auto-detection for both local DSH service and CLI — ideal zero-API-key onboarding path (new DSH accounts include starter trial credits).
  - Joins existing native **`OpenAI Codex`** and **`Antigravity ACP`** engines.
- **Optional Policy Hook & Ecosystem Sync (`--keep-provider` by Design)**:
  - Expand a tool in Settings → Subscriptions & Models → Local CLI for official download links, one-click install command copy, one-click sync for StarBot global rules, long-term memories, custom skills, Codex MCP, and Claude Code `PreToolUse` safety hooks — plus clean one-click rollback that never touches your subscriptions or API keys.
- **4-Step Zero-Friction Onboarding Ladder**: DeepSeek Harness starter credits → [SiliconFlow](https://cloud.siliconflow.cn/i/DeG8SDq5) (*author referral link — both sides receive official free credits, completely optional*) & free API portals → Native Claude Code / Codex subscriptions → Optional 24/7 Cloud PC.

### Earlier in v0.2.1

- **First-Run Onboarding Wizard (OOBE) & In-Chat Recovery**: Automatically greets fresh PCs without a configured engine, scans local `Antigravity / Codex / Ollama`, offers one-click free/API portal links, and surfaces an inline "Connect AI Brain" action directly on unconfigured error cards.
- **Per-Provider API Key Import & Safe Apply Scopes**: Click any provider card in Settings to save its API key directly into the Windows DPAPI vault (`vault_only`, `single`, `unconfigured`, or explicit `all`) without accidentally overwriting your whole team.
- **Protagonist-First UI Overhaul**: New bespoke live-gaze StarBot Commander avatar & hero sidebar card for Lead, collapsible `Team` drawer, cleaner headings (`Bot's PC`, `Real Usage`), silent idle footer, and global removal of legacy dotted WPF focus rectangles.
- **Direct Native Lead Voice Calls**: Real-time full-duplex voice calls routed directly to the active Lead/Agent with live tool execution and barge-in.
- **Auto Long/Short-Term Memory, Next-Turn Prediction & Real Metering**: Automatic memory extraction with dual-tab Memory Book, `Tab`-to-accept next-prompt suggestions, and exact per-turn/session token & cache hit-rate telemetry.
- **Hardened `build-desktop.ps1`**: Auto-detects Python with build dependencies and local `.dotnet` SDKs, builds `StarBot-v0.2.1-win-x64-standalone.exe`, and creates a Desktop shortcut automatically.

## Quick start

### 1. Download the app

Download the [standalone Windows x64 app](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.5.1). The Android APK is available from [v0.2.0](https://github.com/nanf4679-NAV/StarBot-V0.2/releases/tag/v0.2.0).

On Windows 10/11 x64, run the standalone EXE. It bundles Python and the .NET 8 desktop runtime. Follow the 1-minute Onboarding Wizard on first launch to connect a local engine or API key and start chatting. On Android 8 or later, install the APK and pair it with your PC.

### 2. Run the browser interface from source

Install Python 3.11 or later, then run the following on Windows.

```powershell
git clone https://github.com/nanf4679-NAV/StarBot-V0.2.git starbot
cd starbot
.\START.cmd
```

### 3. Build the native clients

For Windows, install the x64 .NET 8 SDK and Python 3.11+. The script auto-detects Python and local `.dotnet` SDKs, builds `dist/StarBot-v0.2.6-preview.4-win-x64-standalone.exe`, and creates a Desktop shortcut automatically.

```powershell
python -m pip install pyinstaller cryptography iroh
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-desktop.ps1
```

For Android, install JDK 17+ and Android SDK Build-Tools. Set the paths to the build tools, platform `android.jar`, and your own keystore. Supply the key alias in `AGY_KEY_ALIAS` and the password in `AGY_ANDROID_SIGNING_PASSWORD`.

```powershell
python -B .\android\build.py --build-tools "$env:AGY_BUILD_TOOLS" --android-jar "$env:AGY_ANDROID_JAR" --keystore "$env:AGY_KEYSTORE" --alias "$env:AGY_KEY_ALIAS" --output .\dist\StarBot-Android.apk
```

### Optional local model and relay

From the source checkout, install the CPU runtime and GGUF model with the command below. Use `-Backend both` to add Vulkan with CPU fallback. The Vulkan path currently selects NVIDIA devices. A custom desktop profile can share a model directory by setting `AGY_LOCAL_ENGINE_DIR` to the same absolute path for the script and the desktop app. Set `AGY_LOCAL_MODEL_FILE` to use an existing GGUF file. Restart the app and select the built-in model for your assistant.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Setup-Local-Model.ps1 -Backend cpu
```

To keep chatting when the PC is offline, configure the [self-hosted relay](relay_server.py), an HTTPS endpoint, model credentials and device pairing. Tasks that need files on the PC can resume when it reconnects.

Run the Python tests with `python -B -m unittest discover -s tests`. Some integration tests use a browser, desktop capture or Docker.

Two Windows checks run on a private desktop with temporary data and require `pywin32`. The first uses a fake engine, .NET 8 Desktop SDK and local WebView2 dependencies. The second launches the supplied standalone build twice and checks recovery, original attachment bytes and window modes.

```powershell
python -B qa/desktop_offline.py
python -B qa/native_desktop_smoke.py dist/StarBot-v0.2.6-preview.4-win-x64-standalone.exe
```

Checkpoint rollback has size limits and may overwrite newer edits. Back up important files separately. Batch processing and knowledge indexing are most reliable with plain text in this version.

---

## Key Features

### 1. 100X Turbo Engine: 32-Way Subagents × Batch Map-Reduce × Zero-Wait Core
- **Batch processing** accepts files, a folder, web links, or one item per line. Each batch supports up to 100 items. Concurrency defaults to 16 and can be set to 4, 8, 16, 24, or 32. Generate a summary and export results in CSV, Markdown, or JSON.
- **Zero-Wait Execution Core**: Multi-tool read/search/RAG turns execute concurrently via `ThreadPoolExecutor` with a shared session/batch `ToolResultCache`; external Stdio MCP servers run in a **persistent warm process pool** (cutting subsequent calls from ~3,500ms to ~15ms); global Workbench concurrency expanded to 8 parallel rooms.
- **Smart Auto-Router (`⚡ 分流`)**: Instantly routes quick Q&A/translation/summarization to `dsv4.1` while keeping complex coding/architecture on flagship models, with a 1-click **"Re-run with Flagship"** escalation button on every fast-routed reply.
- **`Ctrl+K` Command Palette, Multi-Role Workflow Pipelines & Auto-Verify Self-Healing Loop**: Press `Ctrl+K` in the main window for instant **Clipboard Super-Actions** (translate, debug stack traces, summarize & copy back), 4 built-in **chained multi-role pipelines**, and an **Auto-Verify Loop** that runs your test/build command after edits and automatically feeds failures back to heal until green.
- **Three Unified Subagent Channels**: Antigravity ACP native stdio MCP (`--mcp-subagent`), OpenAI Function Calling (`spawn_subagents`), and universal explicit fan-out mode (`⚡ High-Concurrency Subagents`), scaling up to **32 workers** with shared RAG & cache.

### 2. Complete 6-Pillar Agent OS Engine
| Pillar | Module | Highlights |
| --- | --- | --- |
| **External MCP Hub** | [`agent_extensions.py`](agent_extensions.py) | Mount any external Stdio MCP Server (GitHub, Filesystem, SQLite, Fetch, custom scripts) via GUI with live `tools/list` probing and cross-channel syncing. |
| **Skills SOP Library** | [`agent_extensions.py`](agent_extensions.py) | Ships 5 built-in engineering SOPs (`/code-review`, `/bug-hunt`, `/research-brief`, `/doc-extract`, `/daily-digest`), supports `/skill-id` triggers, always-on pinning, and workspace `.agent/skills/*/SKILL.md` auto-discovery. |
| **Zero-Dep Local RAG** | [`agent_extensions.py`](agent_extensions.py) | Built on **SQLite FTS5 + CJK/EN tokenizer + BM25** ranking — index local codebases and document folders with zero external vector databases. |
| **Real Browser Engine (CDP)** | [`browser_agent.py`](browser_agent.py) | Zero-dependency native **RFC 6455 WebSocket + Edge/Chrome CDP** driver; supports headless-to-visible switching, indexed DOM snapshots (click, type, scroll, JS eval), persistent login profiles, and auto-recovery if the window is closed manually. |
| **Diff Checkpoints & Safety** | [`checkpoints.py`](checkpoints.py) / [`permissions.py`](permissions.py) | Three permission presets (`Strict`, `Balanced`, `Workspace Auto`), safe read-only/test command whitelist, hard blocker for destructive system commands, automatic pre-edit snapshots with Unified Diff viewer & rollback for supported edits, and `audit.jsonl` audit trail. |
| **Background Automations** | [`automations.py`](automations.py) | Persistent **daily schedule, fixed interval, 5-field Cron, and local folder-watch** triggers with slot-busy retry safety and desktop completion notifications. |

### 3. Pure-Native Multi-Device UX & Offline Cloud Relay
- **Tri-Mode Windows Native Shell**: Seamlessly switch between Full Workspace, Always-on-Top Compact Window, and Transparent Pixel Desktop Companion without losing drafts, active runs, or voice sessions.
- **Multi-Agent Team Collaboration**: 8 customizable specialist roles, private chat, group chat, Lead routing, multi-agent Swarm, `@` context references, `🗜 Compact` long-context summarization, and queued message sending during active runs.
- **Native Android Client + Offline Relay**:
  - When your PC is online, Android connects over pinned-certificate LAN TLS to control local workflows directly.
  - When your PC is powered off, Android seamlessly fails over to your self-hosted [`relay_server.py`](relay_server.py); local file tasks are queued as *Waiting for PC* and executed once upon reconnection.

---

## System Architecture

```mermaid
flowchart TD
    subgraph Clients["Pure-Native Clients"]
        Win[".NET 8 WPF Desktop<br/>Workspace / Compact / Desktop Pet"]
        And["Android 100% Native Client<br/>LAN TLS + Automatic Offline Failover"]
        Side["Antigravity Sidecar Plugin<br/>IDE Sidebar Integration"]
    end

    subgraph Core["Local Agent OS Engine (Python 3.11+ Stdlib)"]
        API["app.py / native_engine.py<br/>Loopback HTTP + Session Token Auth"]
        Orch["engine.py / agent_loop.py<br/>Multi-Role Routing · Swarm · Compaction"]
        Pool["subagent_pool.py<br/>Flagship × dsv4.1 2-10x Concurrency Pool"]
        Ext["agent_extensions.py<br/>Stdio MCP · Skills SOP · FTS5 Local RAG"]
        Safe["permissions.py / checkpoints.py<br/>3-Tier Policy · Hard Blocker · Diff Rollback"]
        Auto["browser_agent.py / automations.py<br/>Edge/Chrome CDP · Cron & Folder Watch"]
    end

    subgraph Models["Model Backends & Relay"]
        ACP["Antigravity ACP / Codex"]
        Cloud["OpenCode Go / xAI Grok / OpenAI-Compatible APIs"]
        Local["Ollama / LM Studio / llama.cpp"]
        Relay["relay_server.py (Optional Self-Hosted)<br/>Offline Cloud Continuation"]
    end

    Win --> API
    And -->|Online LAN TLS| API
    And -->|PC Offline Failover| Relay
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
    API <-->|Incremental Sync & Reconnect Replay| Relay
```

---

## UI Preview

> All screenshots were captured from clean isolated test directories with zero personal data, paths, or credentials.

| Native Agent Workspace | Batch Map-Reduce Workbench (Up to 32 Parallel Workers) |
| :---: | :---: |
| ![Agent Workspace](docs/screenshots/01-agent-workspace.png) | ![Batch Map-Reduce](docs/screenshots/09-batch-mapreduce.png) |

| `Ctrl+K` Command Palette & Pipelines | High-Concurrency `deepseek-v4.1-flash` Subagent Pool |
| :---: | :---: |
| ![Command Palette](docs/screenshots/10-command-palette.png) | ![Subagent Pool](docs/screenshots/02-dsv41-subagent-pool.png) |

| External Stdio MCP Center | Skills SOP Library |
| :---: | :---: |
| ![MCP Center](docs/screenshots/03-mcp-extensions.png) | ![Skills SOP](docs/screenshots/04-skills-sop.png) |

| Pre-Edit Unified Diff & 1-Click Rollback | 3-Tier Permissions & Command Whitelist |
| :---: | :---: |
| ![Diff Rollback](docs/screenshots/05-diff-rollback.png) | ![Permissions Policy](docs/screenshots/06-permissions-policy.png) |

| Background Automations & Folder Watcher | Real Browser Engine (Edge / Chrome CDP) |
| :---: | :---: |
| ![Automations](docs/screenshots/07-automations.png) | ![Browser CDP](docs/screenshots/08-browser-cdp.png) |

---

## Privacy & Security Guarantee

1. **Zero Embedded Credentials**: This repository contains zero API keys, OAuth tokens, personal URLs, or chat histories. Configure your own model keys or local CLIs (Antigravity ACP / Codex / Ollama) inside the UI on first launch.
2. **Local OS-Level Encryption**: On Windows, sensitive API keys and voice credentials are encrypted per current Windows user via **Windows DPAPI** in the credentials folder of the active desktop profile.
3. **Full Security & Architecture Docs**: See [SECURITY.md](SECURITY.md) and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Project Layout

```text
.
├── app.py                   # Loopback HTTP API gateway & lightweight web preview
├── native_engine.py         # Embedded headless engine for WPF (includes --mcp-subagent)
├── engine.py                # Core orchestrator, SQLite store, multi-role routing & Swarm
├── agent_loop.py            # General Agent tool-calling loop with subagent fan-out
├── subagent_pool.py         # 32-way flagship × deepseek-v4.1-flash subagent pool (429 retry + MCP bridge)
├── turbo_engine.py          # 100X Turbo Engine: Batch Map-Reduce, Auto-Router, Pipelines & Clipboard Instant
├── agent_extensions.py      # External Stdio MCP, Skills SOP store & SQLite FTS5 RAG
├── browser_agent.py         # Zero-dependency RFC 6455 WebSocket + Edge/Chrome CDP engine
├── permissions.py           # 3-tier policy, safe command whitelist, hard blocker & audit.jsonl
├── checkpoints.py           # Pre-edit file snapshots, Unified Diff & 1-click rollback
├── automations.py           # Daily / interval / 5-field Cron / folder-watch scheduler
├── providers.py             # Antigravity ACP & local inference (Ollama / LM Studio / llama.cpp)
├── connectors.py            # Codex, OpenCode Go, xAI Grok & OpenAI-compatible API connectors
├── computer_use.py          # Local filesystem, shell & Windows desktop control with safety guards
├── voice.py                 # Real-time voice SDP exchange & voice task dispatch bridge
├── tablet.py                # Pinned-certificate LAN TLS bridge & Android pairing
├── relay_server.py          # Optional self-hosted cloud offline relay server
├── relay_sync.py            # Desktop-to-relay incremental sync & reconnect replay
├── roles.json               # Clean default 8-role template (zero keys / zero endpoints)
├── windows_native/          # .NET 8 WPF pure-native Windows desktop client (C#)
├── android/                 # 100% native Android client (Java) + Gradle-free build script
├── sidecars/                # Antigravity IDE Sidecar plugin
├── tests/                   # 124-case automated test suite
├── tools/pack_source.py     # Automated secret-free source packager
└── docs/                    # Architecture guide & sanitized UI screenshots
```

---

## License & Disclaimer

- The [project license](LICENSE) governs this version. Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).
- **Independence Notice**: StarBot is an independent source-available project and is not affiliated with, endorsed by, or officially connected to Google, Antigravity, OpenAI, DeepSeek, xAI, Alibaba Cloud, or any other third-party model provider.
