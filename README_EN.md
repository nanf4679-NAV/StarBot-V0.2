# StarBot (星穹小伴)

[简体中文](README.md) | **English**

> **Pure-Native Desktop + Mobile Multi-Agent AI Workbench** · `.NET 8 WPF` Starry Native Client × Zero-Framework Python Stdlib Engine × High-Concurrency `deepseek-v4.1-flash` Subagent Pool × Complete 6-Pillar Agent OS

[![License: MIT](https://img.shields.io/badge/License-MIT-7c3aed.svg)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-.NET%208%20WPF%20Native-3b82f6.svg)](windows_native/)
[![Backend](https://img.shields.io/badge/Engine-Python%203.11+%20Stdlib-10b981.svg)](app.py)
[![Android](https://img.shields.io/badge/Android-100%25%20Native%20Java%20Views-f59e0b.svg)](android/)

**StarBot** is an open-source, local-first multi-model AI Agent OS workbench.  
Instead of shipping a heavy Electron shell, StarBot delivers a **pure `.NET 8 WPF` starry-canvas desktop client** and a **100% native Android Java Views client**, powered by a lightweight Python standard-library engine featuring **high-concurrency subagent fan-out, external Stdio MCP servers, Skills SOPs, local SQLite FTS5 RAG, real Edge/Chrome CDP browser automation, pre-edit file Diff checkpoints with 1-click rollback, 3-tier permission & audit controls, background Cron/folder automations, and offline cloud relay continuity**.

---

## Key Features

### 1. 100X Turbo Engine: 32-Way Subagents × Batch Map-Reduce × Zero-Wait Core
- **Batch Map-Reduce Workbench (100 Files / URLs / Rows in One Shot)**: Drop an entire folder or dozens of PDF/Word/Excel/code files, paste up to 100 webpage URLs, or batch-process CSV/text lines with **4–32 parallel `deepseek-v4.1-flash` workers** (with automatic 429 exponential backoff retry & SSRF guards), followed by flagship Reduce synthesis and 1-click **Excel CSV (UTF-8 BOM) / Markdown / JSON** export.
- **Zero-Wait Execution Core**: Multi-tool read/search/RAG turns execute concurrently via `ThreadPoolExecutor` with a shared session/batch `ToolResultCache`; external Stdio MCP servers run in a **persistent warm process pool** (cutting subsequent calls from ~3,500ms to ~15ms); global Workbench concurrency expanded to 8 parallel rooms.
- **Smart Auto-Router (`⚡ 分流`)**: Instantly routes quick Q&A/translation/summarization to `dsv4.1` while keeping complex coding/architecture on flagship models, with a 1-click **"Re-run with Flagship"** escalation button on every fast-routed reply.
- **`Ctrl+K` Command Palette, Multi-Role Workflow Pipelines & Auto-Verify Self-Healing Loop**: Press `Ctrl+K` anywhere for instant **Clipboard Super-Actions** (translate, debug stack traces, summarize & copy back), 4 built-in **chained multi-role pipelines**, and an **Auto-Verify Loop** that runs your test/build command after edits and automatically feeds failures back to heal until green.
- **Three Unified Subagent Channels**: Antigravity ACP native stdio MCP (`--mcp-subagent`), OpenAI Function Calling (`spawn_subagents`), and universal explicit fan-out mode (`⚡ High-Concurrency Subagents`), scaling up to **32 workers** with shared RAG & cache.

### 2. Complete 6-Pillar Agent OS Engine
| Pillar | Module | Highlights |
| --- | --- | --- |
| **External MCP Hub** | [`agent_extensions.py`](agent_extensions.py) | Mount any external Stdio MCP Server (GitHub, Filesystem, SQLite, Fetch, custom scripts) via GUI with live `tools/list` probing and cross-channel syncing. |
| **Skills SOP Library** | [`agent_extensions.py`](agent_extensions.py) | Ships 5 built-in engineering SOPs (`/code-review`, `/bug-hunt`, `/research-brief`, `/doc-extract`, `/daily-digest`), supports `/skill-id` triggers, always-on pinning, and workspace `.agent/skills/*/SKILL.md` auto-discovery. |
| **Zero-Dep Local RAG** | [`agent_extensions.py`](agent_extensions.py) | Built on **SQLite FTS5 + CJK/EN tokenizer + BM25** ranking — index local codebases and document folders with zero external vector databases. |
| **Real Browser Engine (CDP)** | [`browser_agent.py`](browser_agent.py) | Zero-dependency native **RFC 6455 WebSocket + Edge/Chrome CDP** driver; supports headless-to-visible switching, indexed DOM snapshots (click, type, scroll, JS eval), persistent login profiles, and auto-recovery if the window is closed manually. |
| **Diff Checkpoints & Safety** | [`checkpoints.py`](checkpoints.py) / [`permissions.py`](permissions.py) | Three permission presets (`Strict`, `Balanced`, `Workspace Auto`), safe read-only/test command whitelist, hard blocker for destructive system commands, automatic pre-edit snapshots with Unified Diff viewer & **1-click full-run rollback**, and `audit.jsonl` audit trail. |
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

## Quick Start

### Prerequisites
- **Python 3.11+** (core engine & full 124-test suite run with zero mandatory third-party packages)
- **Windows 10/11 + .NET 8.0 SDK** (for building the pure-native WPF desktop client)
- Optional: `PyInstaller` + `cryptography` (single-file EXE bundling & LAN TLS certificates)
- Optional: JDK 17 + Android SDK Build-Tools (building the native Android APK)

### Option 1: Run Engine from Source

```powershell
git clone <your-repo-url> starbot
cd starbot

# Launch local engine + browser preview with an isolated data directory
python -B app.py --open --data-dir "$env:TEMP\starbot-data"
```

### Option 2: Build the Pure-Native Windows Single-File Client

```powershell
python -m pip install pyinstaller cryptography
.\build-desktop.ps1

# Output: .\dist\StarBot.exe (plus localized alias .\dist\星穹小伴.exe)
.\dist\StarBot.exe
```

### Option 3: Run the Full 124-Test Verification Suite

```powershell
python -B -m unittest discover -s tests -v
```

### Option 4: Self-Host Offline Cloud Relay & Build Native Android APK

```powershell
# 1. Start optional cloud relay (recommended behind an HTTPS reverse proxy)
python -B relay_server.py --host 127.0.0.1 --port 8787 --data-dir ./relay-data

# 2. Build 100% native Android APK
python -B .\android\build.py `
  --build-tools "$env:AGY_BUILD_TOOLS" `
  --android-jar "$env:AGY_ANDROID_JAR" `
  --keystore "$env:AGY_KEYSTORE" `
  --alias starbot `
  --output .\dist\StarBot-Android.apk
```

---

## Privacy & Security Guarantee

1. **Zero Embedded Credentials**: This repository contains zero API keys, OAuth tokens, personal URLs, or chat histories. Configure your own model keys or local CLIs (Antigravity ACP / Codex / Ollama) inside the UI on first launch.
2. **Local OS-Level Encryption**: On Windows, sensitive API keys and voice credentials are encrypted per current Windows user via **Windows DPAPI** under `%LOCALAPPDATA%\Agy Workbench\credentials\` and never written into source files or logs.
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

- Released under the **[MIT License](LICENSE)**. Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).
- **Independence Notice**: StarBot is an independent open-source project and is not affiliated with, endorsed by, or officially connected to Google, Antigravity, OpenAI, DeepSeek, xAI, Alibaba Cloud, or any other third-party model provider.
