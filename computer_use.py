"""纯标准库内置 Agent 工具链与 Windows Computer Use 引擎（零第三方依赖）。

让纯 API Key 模型（DeepSeek / 通义千问 / Kimi / 智谱 / 豆包 / OpenAI / Gemini / Grok / Ollama 等）
无需外部 CLI 也能拥有完整的自主工具调用与电脑操控能力：
- 通用安全工具：联网搜索、网页正文抓取、高精度计算、当前时间与系统状态
- 工作区与系统工具：目录浏览、文件读取、文件查找、代码全文检索、写入文件、PowerShell、剪贴板读写
- Windows Computer Use：全屏截图（纯标准库 PNG 编码 + 视觉模型注入）、窗口列表、切换窗口焦点、
  启动应用、鼠标移动/点击/双击/右键/拖拽/滚轮、Unicode 键盘输入（中英文免输入法干扰）、快捷键组合
"""

from base64 import b64encode
import ctypes
from datetime import datetime
import fnmatch
import html
import http.client
import ipaddress
import os
from pathlib import Path
import platform
import re
import socket
import ssl
import struct
import subprocess
import threading
import time
from urllib.parse import urljoin, urlsplit
import zlib

from machine import ToolError
from web_search import search_web as live_web_search


if os.name == 'nt':
    from ctypes import wintypes


# ---------------------------------------------------------------------------
# 工具元数据与分级定义
# ---------------------------------------------------------------------------
AGENT_TOOL_LABELS = {
    'web_search': '联网搜索',
    'fetch_url': '读取网页正文',
    'calculate': '精确计算',
    'get_time_and_system': '获取时间与系统信息',
    'list_dir': '查看目录文件',
    'read_file': '读取工作区文件',
    'find_files': '查找工作区文件',
    'search_text': '全仓正则搜索代码',
    'edit_file': '精准局部修改代码',
    'write_file': '写入工作区文件',
    'delete_file': '删除工作区文件',
    'git_tool': 'Git 版本控制',
    'todo_write': '更新任务执行清单',
    'run_powershell': '执行 PowerShell 命令',
    'open_path_or_url': '打开文件或网页',
    'clipboard_read': '读取剪贴板',
    'clipboard_write': '写入剪贴板',
    'generate_image': '生成图片',
    'screen_capture': '截取当前桌面屏幕',
    'list_windows': '获取桌面窗口列表',
    'focus_window': '切换前台窗口',
    'launch_app': '启动桌面程序',
    'mouse_click': '鼠标点击',
    'mouse_move': '移动鼠标指针',
    'mouse_drag': '鼠标拖拽',
    'mouse_scroll': '鼠标滚轮滚动',
    'keyboard_type': '键盘输入文本',
    'keyboard_hotkey': '按下快捷键组合',
    'wait_seconds': '等待界面响应',
    'spawn_subagent': '派发子智能体',
    'spawn_subagents_batch': '并行派发子智能体',
    'spawn_subagents': '并发派发子智能体',
    'knowledge_search': '检索本地知识库',
    'browser_open': '后台浏览器打开网页',
    'browser_snapshot': '读取网页 DOM 快照',
    'browser_screenshot': '截取网页视觉画面',
    'browser_click': '浏览器点击元素',
    'browser_type': '浏览器填写表单',
    'browser_scroll': '浏览器滚动页面',
    'browser_eval': '浏览器执行脚本',
    'browser_tabs': '管理浏览器标签页',
    'browser_back': '浏览器返回上一页',
    'browser_wait': '等待网页元素加载',
    'browser_close': '关闭后台浏览器',
    'cloud_pc_screen': '查看云电脑实时画面',
    'cloud_pc_action': '操控云电脑桌面',
    'cloud_pc_open_url': '云电脑浏览器打开网页',
    'cloud_pc_launch_app': '云电脑启动软件',
    'cloud_pc_run_task': '云电脑执行远程任务',
}

# 需要用户批准（或开启本次任务全部放行）的写操作与桌面操控动作
MUTATING_AGENT_TOOLS = {
    'edit_file',
    'write_file',
    'delete_file',
    'run_powershell',
    'open_path_or_url',
    'clipboard_write',
    'focus_window',
    'launch_app',
    'mouse_click',
    'mouse_move',
    'mouse_drag',
    'mouse_scroll',
    'keyboard_type',
    'keyboard_hotkey',
    'browser_click',
    'browser_type',
    'browser_eval',
}

SAFE_BUILTIN_TOOL_NAMES = ('web_search', 'fetch_url', 'calculate', 'get_time_and_system', 'todo_write', 'generate_image')
BROWSER_TOOL_NAMES = (
    'browser_open', 'browser_snapshot', 'browser_screenshot', 'browser_click',
    'browser_type', 'browser_scroll', 'browser_eval',
    'browser_tabs', 'browser_back', 'browser_wait', 'browser_close',
)
WORKSPACE_TOOL_NAMES = (
    'list_dir', 'read_file', 'find_files', 'search_text',
    'edit_file', 'write_file', 'delete_file', 'git_tool',
    'run_powershell', 'open_path_or_url',
    'clipboard_read', 'clipboard_write',
)
COMPUTER_USE_TOOL_NAMES = (
    'screen_capture', 'list_windows', 'focus_window', 'launch_app',
    'mouse_click', 'mouse_move', 'mouse_drag', 'mouse_scroll',
    'keyboard_type', 'keyboard_hotkey', 'wait_seconds',
)


def build_openai_tool_schemas(enabled_names, *, subagent_max_tasks: int = 12, subagent_max_conc: int = 16):
    """按当前已授权工具集合生成标准 OpenAI Function Calling tools 数组。"""
    cap_tasks = max(1, min(32, int(subagent_max_tasks or 12)))
    cap_conc = max(1, min(32, int(subagent_max_conc or 16)))
    specs = {
        'web_search': (
            '联网搜索最新公开资料、新闻、百科、文档或实时信息。',
            {
                'type': 'object',
                'properties': {
                    'query': {'type': 'string', 'description': '要搜索的关键词或问题'},
                    'limit': {'type': 'integer', 'description': '返回结果条数（1-6，默认 5）'},
                },
                'required': ['query'],
            },
        ),
        'fetch_url': (
            '读取指定公开 HTTP/HTTPS 网页的正文纯文本内容（自动去除 HTML 标签与脚本）。',
            {
                'type': 'object',
                'properties': {
                    'url': {'type': 'string', 'description': '完整的 http:// 或 https:// 网址'},
                },
                'required': ['url'],
            },
        ),
        'calculate': (
            '执行高精度十进制数学四则运算（支持括号、小数和负数）。',
            {
                'type': 'object',
                'properties': {
                    'expression': {'type': 'string', 'description': '算术表达式，如 (128.5 + 37.2) * 3'},
                },
                'required': ['expression'],
            },
        ),
        'get_time_and_system': (
            '获取当前本机精确日期时间、星期、操作系统、屏幕分辨率和当前工作目录信息。',
            {'type': 'object', 'properties': {}},
        ),
        'list_dir': (
            '列出当前本机工作目录（或其子目录）内的文件与文件夹。',
            {
                'type': 'object',
                'properties': {
                    'path': {'type': 'string', 'description': '相对工作目录的子路径，默认 "."'},
                },
            },
        ),
        'read_file': (
            '按行号精准读取工作区文本或代码文件（支持大文件，自动输出行号，可指定 start_line / end_line 分段阅读）。修改代码前务必先读取对应行。',
            {
                'type': 'object',
                'properties': {
                    'path': {'type': 'string', 'description': '相对工作目录的文件路径'},
                    'start_line': {'type': 'integer', 'description': '可选：起始行号（从 1 开始，默认 1）'},
                    'end_line': {'type': 'integer', 'description': '可选：结束行号（默认向后最多 400 行）'},
                },
                'required': ['path'],
            },
        ),
        'find_files': (
            '按文件名通配符（如 *.py、*.cs、*report*）递归搜索工作目录中的文件。',
            {
                'type': 'object',
                'properties': {
                    'pattern': {'type': 'string', 'description': '通配符，默认 "*"'},
                    'path': {'type': 'string', 'description': '起始相对子目录，默认 "."'},
                },
            },
        ),
        'search_text': (
            '全仓代码与文本检索引擎（支持普通关键词与正则表达式、文件后缀 glob 过滤、区分大小写与上下文行），返回 path:line 精确引用。',
            {
                'type': 'object',
                'properties': {
                    'query': {'type': 'string', 'description': '搜索关键词或正则表达式'},
                    'path': {'type': 'string', 'description': '起始相对子目录，默认 "."'},
                    'regex': {'type': 'boolean', 'description': '是否按正则表达式匹配，默认 false'},
                    'glob': {'type': 'string', 'description': '可选文件名过滤，如 "*.py" 或 "*.ts"'},
                    'case_sensitive': {'type': 'boolean', 'description': '是否区分大小写，默认 false'},
                    'context_lines': {'type': 'integer', 'description': '可选：附带前后上下文行数（0-3，默认 0）'},
                },
                'required': ['query'],
            },
        ),
        'edit_file': (
            'Claude Code 级精准局部代码修改工具：将已有文件中的 old_text 精确替换为 new_text（自动保留换行风格、自动留存写前 Diff 检查点支持一键回滚）。修改已有文件时优先用 edit_file 而非整文件覆写。',
            {
                'type': 'object',
                'properties': {
                    'path': {'type': 'string', 'description': '相对工作目录的目标文件路径'},
                    'old_text': {'type': 'string', 'description': '要被替换的原始精确代码片段（含缩进）'},
                    'new_text': {'type': 'string', 'description': '替换后的新代码片段'},
                    'replace_all': {'type': 'boolean', 'description': '若文件内多处匹配是否全部替换，默认 false（要求唯一匹配）'},
                },
                'required': ['path', 'old_text', 'new_text'],
            },
        ),
        'write_file': (
            '在工作目录中创建新文件或整文件覆写 UTF-8 文本文件（覆盖已有文件需设 overwrite=true；修改已有大文件请优先用 edit_file）。',
            {
                'type': 'object',
                'properties': {
                    'path': {'type': 'string', 'description': '相对工作目录的目标文件路径'},
                    'text': {'type': 'string', 'description': '完整的文件文本内容'},
                    'overwrite': {'type': 'boolean', 'description': '若文件已存在是否允许覆盖，默认 false'},
                },
                'required': ['path', 'text'],
            },
        ),
        'delete_file': (
            '安全删除工作区内的指定文件（删除前自动留存检查点快照，可随时一键回滚恢复）。',
            {
                'type': 'object',
                'properties': {
                    'path': {'type': 'string', 'description': '相对工作目录的文件路径'},
                },
                'required': ['path'],
            },
        ),
        'git_tool': (
            '在当前工作目录执行 Git 版本控制与代码差异分析（只读支持 status/diff/log/branch/show；写操作支持 add/commit/restore/checkout/stash）。',
            {
                'type': 'object',
                'properties': {
                    'action': {'type': 'string', 'enum': ['status', 'diff', 'log', 'branch', 'show', 'add', 'commit', 'restore', 'checkout', 'stash']},
                    'args': {'type': 'string', 'description': '可选附加参数，如 "--staged" 或 "-m \\"fix: bug\\""'},
                },
                'required': ['action'],
            },
        ),
        'todo_write': (
            '更新当前复杂任务的结构化执行清单（Todo Plan），让用户实时看到每一步进度（pending / in_progress / completed）。',
            {
                'type': 'object',
                'properties': {
                    'todos': {
                        'type': 'array',
                        'items': {
                            'type': 'object',
                            'properties': {
                                'title': {'type': 'string', 'description': '简短步骤描述'},
                                'status': {'type': 'string', 'enum': ['pending', 'in_progress', 'completed']},
                            },
                            'required': ['title', 'status'],
                        },
                    },
                },
                'required': ['todos'],
            },
        ),
        'generate_image': (
            '根据画面描述调用图片生成模型生成高质量图片，自动作为内联图片产物直接展示在聊天流中（可选同步保存到工作区路径）。',
            {
                'type': 'object',
                'properties': {
                    'prompt': {'type': 'string', 'description': '详细的画面描述提示词（建议描述主体、风格、构图、光线与细节）'},
                    'size': {'type': 'string', 'description': '可选图片尺寸：1024x1024、1536x1024、1024x1536、1792x1024 等'},
                    'output_path': {'type': 'string', 'description': '可选：同时保存到工作区的相对文件路径（如 images/hero.png）'},
                },
                'required': ['prompt'],
            },
        ),
        'run_powershell': (
            '在当前工作目录（或指定子目录）执行 Windows PowerShell 命令并返回标准输出（适合运行单测、编译、构建、安装依赖与脚本，超时可调至 180 秒）。',
            {
                'type': 'object',
                'properties': {
                    'script': {'type': 'string', 'description': '要执行的 PowerShell 脚本内容'},
                    'cwd': {'type': 'string', 'description': '可选：相对工作目录的子目录，默认 "."'},
                    'timeout': {'type': 'integer', 'description': '可选：超时秒数（5–180，默认 45）'},
                },
                'required': ['script'],
            },
        ),
        'open_path_or_url': (
            '使用 Windows 默认应用打开指定网址（https://...）或工作区内的文件/文件夹。',
            {
                'type': 'object',
                'properties': {
                    'target': {'type': 'string', 'description': '公开网址（http/https）或工作区相对路径'},
                },
                'required': ['target'],
            },
        ),
        'clipboard_read': (
            '读取当前 Windows 系统剪贴板中的文本内容。',
            {'type': 'object', 'properties': {}},
        ),
        'clipboard_write': (
            '将指定文本写入 Windows 系统剪贴板。',
            {
                'type': 'object',
                'properties': {
                    'text': {'type': 'string', 'description': '要复制到剪贴板的文本'},
                },
                'required': ['text'],
            },
        ),
        'screen_capture': (
            '截取当前 Windows 桌面完整屏幕画面（或局部区域放大截屏），用于视觉观察界面元素与坐标位置。点击或操作桌面界面前请先截屏。',
            {
                'type': 'object',
                'properties': {
                    'crop': {
                        'type': 'array',
                        'items': {'type': 'number'},
                        'description': '可选局部放大区域 [x1, y1, x2, y2]（0-1000 归一化坐标），用于看清小字按钮',
                    },
                },
            },
        ),
        'list_windows': (
            '列出当前 Windows 桌面上所有可见窗口的标题、是否在前台以及窗口归一化坐标范围（0-1000）。',
            {'type': 'object', 'properties': {}},
        ),
        'focus_window': (
            '根据窗口标题关键词将指定 Windows 窗口置顶并激活焦点。',
            {
                'type': 'object',
                'properties': {
                    'title_keyword': {'type': 'string', 'description': '窗口标题中包含的关键词（不区分大小写）'},
                },
                'required': ['title_keyword'],
            },
        ),
        'launch_app': (
            '启动一个 Windows 桌面程序，如 notepad（记事本）、calc（计算器）、explorer（资源管理器）、msedge、chrome 或指定可执行程序名。',
            {
                'type': 'object',
                'properties': {
                    'app': {'type': 'string', 'description': '程序名称或路径，例如 notepad、calc、msedge'},
                    'args': {'type': 'string', 'description': '可选启动参数'},
                },
                'required': ['app'],
            },
        ),
        'mouse_click': (
            '移动鼠标到目标位置并点击。默认使用 0-1000 归一化坐标（x=0最左, x=1000最右, y=0最顶, y=1000最底）。',
            {
                'type': 'object',
                'properties': {
                    'x': {'type': 'number', 'description': '横坐标（norm1000 模式 0-1000，或 pixel 像素坐标）'},
                    'y': {'type': 'number', 'description': '纵坐标（norm1000 模式 0-1000，或 pixel 像素坐标）'},
                    'button': {'type': 'string', 'enum': ['left', 'right', 'middle'], 'description': '按键类型，默认 left'},
                    'clicks': {'type': 'integer', 'description': '点击次数（1 单击 / 2 双击），默认 1'},
                    'coord_mode': {'type': 'string', 'enum': ['norm1000', 'pixel'], 'description': '坐标系，默认 norm1000'},
                },
                'required': ['x', 'y'],
            },
        ),
        'mouse_move': (
            '将鼠标指针移动到指定位置。',
            {
                'type': 'object',
                'properties': {
                    'x': {'type': 'number', 'description': '横坐标'},
                    'y': {'type': 'number', 'description': '纵坐标'},
                    'coord_mode': {'type': 'string', 'enum': ['norm1000', 'pixel'], 'description': '坐标系，默认 norm1000'},
                },
                'required': ['x', 'y'],
            },
        ),
        'mouse_drag': (
            '按住鼠标左键从起点拖拽到终点。',
            {
                'type': 'object',
                'properties': {
                    'from_x': {'type': 'number', 'description': '起点横坐标'},
                    'from_y': {'type': 'number', 'description': '起点纵坐标'},
                    'to_x': {'type': 'number', 'description': '终点横坐标'},
                    'to_y': {'type': 'number', 'description': '终点纵坐标'},
                    'coord_mode': {'type': 'string', 'enum': ['norm1000', 'pixel'], 'description': '坐标系，默认 norm1000'},
                },
                'required': ['from_x', 'from_y', 'to_x', 'to_y'],
            },
        ),
        'mouse_scroll': (
            '滚动鼠标滚轮（正数向上滚，负数向下滚，如 -3 表示向下滚 3 格）。',
            {
                'type': 'object',
                'properties': {
                    'delta': {'type': 'integer', 'description': '滚动格数（正向上，负向下，范围 -20 到 20）'},
                    'x': {'type': 'number', 'description': '可选：滚动前先移动鼠标到此横坐标'},
                    'y': {'type': 'number', 'description': '可选：滚动前先移动鼠标到此纵坐标'},
                    'coord_mode': {'type': 'string', 'enum': ['norm1000', 'pixel']},
                },
                'required': ['delta'],
            },
        ),
        'keyboard_type': (
            '在当前焦点输入框中输入任意中文或英文文本（直接发送 Unicode 字符，不受输入法切换影响）。',
            {
                'type': 'object',
                'properties': {
                    'text': {'type': 'string', 'description': '要输入的文字内容'},
                    'press_enter': {'type': 'boolean', 'description': '输入完成后是否按回车键，默认 false'},
                },
                'required': ['text'],
            },
        ),
        'keyboard_hotkey': (
            '按下组合快捷键或功能键，例如 "ctrl+c"、"ctrl+v"、"ctrl+s"、"alt+tab"、"win+r"、"enter"、"esc"、"f5"。',
            {
                'type': 'object',
                'properties': {
                    'keys': {'type': 'string', 'description': '用 + 连接的按键组合，如 ctrl+a 或 enter'},
                },
                'required': ['keys'],
            },
        ),
        'wait_seconds': (
            '短暂等待 0.2 至 5 秒，等应用启动或网页加载完成后再继续观察屏幕。',
            {
                'type': 'object',
                'properties': {
                    'seconds': {'type': 'number', 'description': '等待秒数（0.2 到 5.0）'},
                },
                'required': ['seconds'],
            },
        ),
        'spawn_subagent': (
            '快速派发 1 个独立子智能体负责一项专项任务（如深度阅读某个模块源码、查证某条资料、分析报错或起草章节），结果返回后由你汇总。',
            {
                'type': 'object',
                'properties': {
                    'title': {'type': 'string', 'description': '简短任务标题'},
                    'instruction': {'type': 'string', 'description': '清晰自包含的任务指令与期望输出格式'},
                    'focus': {'type': 'string', 'enum': ['research', 'code', 'analyze', 'write', 'general']},
                },
                'required': ['title', 'instruction'],
            },
        ),
        'spawn_subagents_batch': (
            f'一次并发派发多个子智能体同时执行（单批最多 {cap_tasks} 个任务、最高 {cap_conc} 路真并发），适合并行调研多主题、同时读多个源码文件、多维度评审或拆分复杂任务并行处理。',
            {
                'type': 'object',
                'properties': {
                    'tasks': {
                        'type': 'array',
                        'minItems': 1,
                        'maxItems': cap_tasks,
                        'description': '需要并发执行的独立子任务数组。',
                        'items': {
                            'type': 'object',
                            'properties': {
                                'title': {'type': 'string', 'description': '简短任务标题'},
                                'instruction': {'type': 'string', 'description': '清晰自包含的执行要求'},
                                'focus': {'type': 'string', 'enum': ['research', 'code', 'analyze', 'write', 'general']},
                            },
                            'required': ['title', 'instruction'],
                        },
                    },
                    'max_concurrency': {
                        'type': 'integer',
                        'minimum': 1,
                        'maximum': cap_conc,
                        'description': '可选：本次并发路数上限',
                    },
                },
                'required': ['tasks'],
            },
        ),
        'spawn_subagents': (
            f'并发派发 1~{cap_tasks} 个高速子智能体并行工作（同时读不同源码文件、查不同资料、拆解多维度对比或并行起草多模块），汇总结果后一次性返回。',
            {
                'type': 'object',
                'properties': {
                    'tasks': {
                        'type': 'array',
                        'minItems': 1,
                        'maxItems': cap_tasks,
                        'description': '需要并发执行的独立子任务数组。',
                        'items': {
                            'type': 'object',
                            'properties': {
                                'title': {'type': 'string', 'description': '简短任务标题'},
                                'instruction': {'type': 'string', 'description': '清晰自包含的执行要求'},
                                'focus': {
                                    'type': 'string',
                                    'enum': ['research', 'code', 'analyze', 'write', 'general'],
                                },
                            },
                            'required': ['title', 'instruction'],
                        },
                    },
                    'max_concurrency': {
                        'type': 'integer',
                        'minimum': 1,
                        'maximum': cap_conc,
                        'description': '可选：本次并发路数上限',
                    },
                },
                'required': ['tasks'],
            },
        ),
        'knowledge_search': (
            '在用户已建索引的本地知识库（PDF/Word/Markdown/代码目录）中执行全文 BM25 语义片段检索，返回最相关的原文档出处与内容。',
            {
                'type': 'object',
                'properties': {
                    'query': {'type': 'string', 'description': '要检索的问题或关键词'},
                    'top_k': {'type': 'integer', 'description': '返回片段数（1-12，默认 6）'},
                },
                'required': ['query'],
            },
        ),
        'browser_open': (
            '通过真实本机 Edge/Chrome 浏览器（CDP）打开指定网页，默认在后台静默无头运行（不弹窗、不抢用户焦点），支持动态 JS 渲染与持久登录态；需要用户扫码登录或肉眼观看时可传 visible=true。',
            {
                'type': 'object',
                'properties': {
                    'url': {'type': 'string', 'description': '完整 http:// 或 https:// 网址'},
                    'visible': {'type': 'boolean', 'description': '是否显示前台窗口（默认 false，静默后台运行不打扰用户）'},
                },
                'required': ['url'],
            },
        ),
        'browser_snapshot': (
            '读取当前真实浏览器标签页的最新标题、网址、可见正文和带编号 [1][2]... 的交互元素列表。',
            {'type': 'object', 'properties': {}},
        ),
        'browser_screenshot': (
            '截取当前后台/前台浏览器的完整视觉画面并展示在聊天中（同时附带给视觉模型查看页面布局、图表或验证码）。',
            {'type': 'object', 'properties': {}},
        ),
        'browser_click': (
            '在真实浏览器中点击指定编号（如 "3"）或 CSS 选择器对应的按钮/链接，并返回点击后的最新页面快照。',
            {
                'type': 'object',
                'properties': {
                    'target': {'type': 'string', 'description': '元素编号（如 "3"）或 CSS 选择器'},
                },
                'required': ['target'],
            },
        ),
        'browser_type': (
            '在真实浏览器的指定输入框（编号或 CSS 选择器）中填入文本（兼容普通输入框与富文本编辑器），可选按回车提交。',
            {
                'type': 'object',
                'properties': {
                    'target': {'type': 'string', 'description': '输入框编号（如 "2"）或 CSS 选择器'},
                    'text': {'type': 'string', 'description': '要输入的文字'},
                    'press_enter': {'type': 'boolean', 'description': '输入后是否按回车键，默认 false'},
                },
                'required': ['target', 'text'],
            },
        ),
        'browser_scroll': (
            '向下或向上滚动真实浏览器页面并返回新可见内容。',
            {
                'type': 'object',
                'properties': {
                    'direction': {'type': 'string', 'enum': ['down', 'up'], 'description': '滚动方向，默认 down'},
                    'pixels': {'type': 'integer', 'description': '滚动像素数，默认 650'},
                },
            },
        ),
        'browser_eval': (
            '在当前浏览器页面上下文中执行只读或结构化提取 JavaScript 表达式并返回 JSON 结果。',
            {
                'type': 'object',
                'properties': {
                    'expression': {'type': 'string', 'description': '要执行的 JS 表达式'},
                },
                'required': ['expression'],
            },
        ),
        'browser_tabs': (
            '查看当前后台浏览器的全部标签页列表，或传 switch_to（编号/关键词）切换到指定标签页（如新打开的页面）。',
            {
                'type': 'object',
                'properties': {
                    'switch_to': {'type': 'string', 'description': '可选：要切换到的标签页编号（如 "2"）或标题/URL 关键词；留空仅列出全部标签页'},
                },
            },
        ),
        'browser_back': (
            '让后台浏览器返回上一页并返回最新页面快照。',
            {'type': 'object', 'properties': {}},
        ),
        'browser_wait': (
            '等待后台浏览器中某个 CSS 选择器元素或文字出现后再继续读取页面。',
            {
                'type': 'object',
                'properties': {
                    'selector': {'type': 'string', 'description': '可选：等待出现的 CSS 选择器'},
                    'text': {'type': 'string', 'description': '可选：等待页面中出现的文本'},
                    'timeout_s': {'type': 'number', 'description': '最多等待秒数（默认 8 秒）'},
                },
            },
        ),
        'browser_close': (
            '任务完成后关闭后台浏览器进程以释放内存。',
            {'type': 'object', 'properties': {}},
        ),
    }
    from cloud_pc_client import cloud_pc_openai_tool_schemas
    cloud_map = {item['function']['name']: item for item in cloud_pc_openai_tool_schemas()}
    tools = []
    for name in enabled_names:
        if name in specs:
            desc, params = specs[name]
            tools.append({
                'type': 'function',
                'function': {
                    'name': name,
                    'description': desc,
                    'parameters': params,
                },
            })
        elif name in cloud_map:
            tools.append(cloud_map[name])
    return tools


# ---------------------------------------------------------------------------
# 1. 安全公开网页抓取 & 联网搜索 & 系统状态
# ---------------------------------------------------------------------------
def _assert_public_url(url: str):
    if not isinstance(url, str) or not url.strip():
        raise ToolError('请提供完整的 http:// 或 https:// 网址。')
    parsed = urlsplit(url.strip())
    if parsed.scheme not in ('http', 'https') or not parsed.hostname or parsed.username is not None:
        raise ToolError('只支持读取公开的 http/https 网址。')
    host = parsed.hostname.strip().lower()
    if host in ('localhost', '127.0.0.1', '::1', '0.0.0.0') or host.endswith('.local'):
        raise ToolError('安全限制：禁止通过网页抓取访问本机或内网地址。')
    try:
        infos = socket.getaddrinfo(host, parsed.port or (443 if parsed.scheme == 'https' else 80), type=socket.SOCK_STREAM)
    except OSError as exc:
        raise ToolError(f'无法解析域名 {host}：{exc}') from exc
    for _, _, _, _, sockaddr in infos:
        ip = ipaddress.ip_address(sockaddr[0])
        if ip.is_private or ip.is_loopback or ip.is_link_local or ip.is_reserved or ip.is_multicast:
            raise ToolError('安全限制：目标地址解析为内网或回环 IP，已拦截。')
    return parsed


MAX_URL_REDIRECTS = 5


def fetch_public_url(url: str, *, max_chars: int = 10000, _redirects: int = 0) -> str:
    """抓取公开网页并提取标题和干净正文（限制最大重定向次数并逐跳执行 SSRF 拦截）。"""
    if _redirects > MAX_URL_REDIRECTS:
        raise ToolError(f'安全限制：网页重定向次数过多（超过 {MAX_URL_REDIRECTS} 次），已停止读取。')
    parsed = _assert_public_url(url)
    path = (parsed.path or '/') + (f'?{parsed.query}' if parsed.query else '')
    headers = {
        'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0 Safari/537.36',
        'Accept': 'text/html,application/xhtml+xml,text/plain,application/json;q=0.9,*/*;q=0.5',
        'Accept-Language': 'zh-CN,zh;q=0.9,en;q=0.8',
    }
    if parsed.scheme == 'https':
        conn = http.client.HTTPSConnection(parsed.hostname, parsed.port or 443, timeout=14,
                                           context=ssl.create_default_context())
    else:
        conn = http.client.HTTPConnection(parsed.hostname, parsed.port or 80, timeout=14)
    try:
        conn.request('GET', path, headers=headers)
        resp = conn.getresponse()
        if 300 <= resp.status < 400 and resp.getheader('Location'):
            loc = urljoin(url, resp.getheader('Location').strip())
            if loc.startswith('http://') or loc.startswith('https://'):
                conn.close()
                return fetch_public_url(loc, max_chars=max_chars, _redirects=_redirects + 1)
            raise ToolError('安全限制：禁止重定向至非 HTTP(S) 协议地址。')
        if resp.status != 200:
            raise ToolError(f'读取网页失败（HTTP {resp.status}）。')
        ctype = (resp.getheader('Content-Type') or '').lower()
        raw = resp.read(1_200_000)
    except ToolError:
        raise
    except (OSError, http.client.HTTPException) as exc:
        raise ToolError(f'连接网页失败：{exc}') from exc
    finally:
        conn.close()

    encoding = 'utf-8'
    m_cs = re.search(r'charset=([a-zA-Z0-9._-]+)', ctype)
    if m_cs:
        encoding = m_cs.group(1)
    try:
        text = raw.decode(encoding, errors='replace')
    except LookupError:
        text = raw.decode('utf-8', errors='replace')

    if 'html' in ctype or '<html' in text[:600].lower():
        title_m = re.search(r'<title[^>]*>(.*?)</title>', text, re.I | re.S)
        title = html.unescape(re.sub(r'\s+', ' ', title_m.group(1))).strip() if title_m else ''
        cleaned = re.sub(r'<(script|style|noscript|svg|iframe)[^>]*>.*?</\1>', ' ', text, flags=re.I | re.S)
        cleaned = re.sub(r'<br\s*/?>', '\n', cleaned, flags=re.I)
        cleaned = re.sub(r'</(p|div|li|h[1-6]|tr|section|article)>', '\n', cleaned, flags=re.I)
        cleaned = re.sub(r'<[^>]+>', ' ', cleaned)
        cleaned = html.unescape(cleaned)
        lines = [re.sub(r'[ \t]+', ' ', ln).strip() for ln in cleaned.splitlines()]
        body = '\n'.join(ln for ln in lines if ln)
        header = f'网页标题：{title}\n网址：{url.strip()}\n\n' if title else f'网址：{url.strip()}\n\n'
        return (header + body)[:max_chars]
    return f'网址：{url.strip()}\n\n{text[:max_chars]}'


def run_web_search_tool(query: str, limit: int = 5) -> str:
    q = (query or '').strip()
    if not q:
        raise ToolError('请提供要搜索的关键词。')
    lim = max(1, min(6, int(limit or 5)))
    hits = live_web_search(q, limit=lim)
    if not hits:
        return f'联网搜索「{q}」暂未返回结果，请尝试换一组更简洁的关键词。'
    lines = [f'联网搜索「{q}」共找到 {len(hits)} 条实时结果：']
    for i, h in enumerate(hits, 1):
        lines.append(f'{i}. {h["title"]}\n   摘要：{h["snippet"]}\n   链接：{h["url"]}')
    return '\n'.join(lines)


def get_time_and_system_info(workspace_root='') -> str:
    now = datetime.now()
    weekdays = ('星期一', '星期二', '星期三', '星期四', '星期五', '星期六', '星期日')
    sw, sh = get_screen_size()
    lines = [
        f'当前本机时间：{now.strftime("%Y-%m-%d %H:%M:%S")}（{weekdays[now.weekday()]}）',
        f'操作系统：{platform.system()} {platform.release()} ({platform.machine()})',
    ]
    if sw and sh:
        lines.append(f'主屏幕物理分辨率：{sw} x {sh}')
    if workspace_root:
        lines.append(f'当前工作目录：{workspace_root}')
    return '\n'.join(lines)


# ---------------------------------------------------------------------------
# 2. 工作区递归查找与代码全文检索
# ---------------------------------------------------------------------------
_SKIP_DIRS = {'.git', 'node_modules', '__pycache__', '.venv', 'venv', 'bin', 'obj', 'dist', 'build', '.idea', '.vs'}


def find_workspace_files(workspace, pattern='*', rel_path='.'):
    base = workspace.resolve(rel_path or '.', exists=True)
    if not base.is_dir():
        raise ToolError('起始路径必须是目录。')
    pat = (pattern or '*').strip()
    found = []
    for root, dirs, files in os.walk(base):
        dirs[:] = sorted(d for d in dirs if d not in _SKIP_DIRS and not d.startswith('.'))
        for fn in sorted(files):
            if fnmatch.fnmatch(fn.lower(), pat.lower()):
                p = Path(root) / fn
                try:
                    rel = p.relative_to(workspace.root).as_posix()
                except ValueError:
                    continue
                found.append(rel)
                if len(found) >= 120:
                    return '\n'.join(found) + '\n（结果超过 120 项，已截断）'
    return '\n'.join(found) or f'在 {rel_path} 下未找到匹配「{pat}」的文件。'


def search_workspace_text(workspace, query: str, rel_path='.', *, regex: bool = False,
                          glob_pattern: str = '', case_sensitive: bool = False, context_lines: int = 0):
    q = (query or '').strip()
    if not q or len(q) > 300:
        raise ToolError('请提供 1-300 字符的搜索关键词或正则表达式。')
    base = workspace.resolve(rel_path or '.', exists=True)
    if not base.is_dir():
        raise ToolError('起始路径必须是目录。')
    flags = 0 if case_sensitive else re.IGNORECASE
    rx = None
    if regex:
        try:
            rx = re.compile(q, flags)
        except re.error as exc:
            raise ToolError(f'正则表达式语法错误：{exc}') from exc
    ql = q if case_sensitive else q.lower()
    glob_pat = (glob_pattern or '').strip()
    ctx_n = max(0, min(3, int(context_lines or 0)))
    hits = []
    scanned = 0
    for root, dirs, files in os.walk(base):
        dirs[:] = sorted(d for d in dirs if d not in _SKIP_DIRS and not d.startswith('.'))
        for fn in sorted(files):
            if glob_pat and not fnmatch.fnmatch(fn.lower(), glob_pat.lower()):
                continue
            p = Path(root) / fn
            try:
                if p.stat().st_size > 1_048_576:
                    continue
                raw = p.read_bytes()
            except OSError:
                continue
            if b'\x00' in raw[:2048]:
                continue
            scanned += 1
            if scanned > 2500:
                break
            try:
                text = raw.decode('utf-8-sig')
            except UnicodeDecodeError:
                text = raw.decode('gb18030', errors='replace')
            rel = p.relative_to(workspace.root).as_posix()
            lines = text.splitlines()
            for idx, line in enumerate(lines):
                matched = bool(rx.search(line)) if rx else (ql in (line if case_sensitive else line.lower()))
                if matched:
                    lno = idx + 1
                    if ctx_n > 0:
                        lo = max(0, idx - ctx_n)
                        hi = min(len(lines), idx + ctx_n + 1)
                        block = '\n'.join(
                            f'{rel}:{k + 1}{">" if k == idx else ":"} {lines[k].strip()[:180]}'
                            for k in range(lo, hi)
                        )
                        hits.append(block)
                    else:
                        hits.append(f'{rel}:{lno}: {line.strip()[:180]}')
                    if len(hits) >= 120:
                        return '\n'.join(hits) + '\n（匹配超过 120 条，已截断，建议用 glob 或子目录进一步缩小范围）'
    return '\n'.join(hits) or f'未在 {rel_path} 下找到匹配「{q}」的内容（已扫描 {scanned} 个文件）。'


# ---------------------------------------------------------------------------
# 3. 纯 Win32 API Windows Computer Use 引擎（零依赖截屏/窗口/键鼠/剪贴板）
# ---------------------------------------------------------------------------
_DPI_INIT = False
_WIN32_APIS = None


def _win32():
    """初始化独立 WinDLL 实例并显式声明 64 位安全的 argtypes/restype，防止指针截断。"""
    global _WIN32_APIS
    if _WIN32_APIS is not None:
        return _WIN32_APIS
    u32 = ctypes.WinDLL('user32', use_last_error=True)
    g32 = ctypes.WinDLL('gdi32', use_last_error=True)
    k32 = ctypes.WinDLL('kernel32', use_last_error=True)

    u32.GetSystemMetrics.argtypes = [ctypes.c_int]
    u32.GetSystemMetrics.restype = ctypes.c_int
    u32.GetDC.argtypes = [wintypes.HWND]
    u32.GetDC.restype = wintypes.HDC
    u32.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
    u32.ReleaseDC.restype = ctypes.c_int
    u32.GetForegroundWindow.argtypes = []
    u32.GetForegroundWindow.restype = wintypes.HWND
    u32.IsWindowVisible.argtypes = [wintypes.HWND]
    u32.IsWindowVisible.restype = wintypes.BOOL
    u32.GetWindowTextLengthW.argtypes = [wintypes.HWND]
    u32.GetWindowTextLengthW.restype = ctypes.c_int
    u32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    u32.GetWindowTextW.restype = ctypes.c_int
    u32.GetWindowRect.argtypes = [wintypes.HWND, ctypes.c_void_p]
    u32.GetWindowRect.restype = wintypes.BOOL
    u32.IsIconic.argtypes = [wintypes.HWND]
    u32.IsIconic.restype = wintypes.BOOL
    u32.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
    u32.ShowWindow.restype = wintypes.BOOL
    u32.BringWindowToTop.argtypes = [wintypes.HWND]
    u32.BringWindowToTop.restype = wintypes.BOOL
    u32.SetForegroundWindow.argtypes = [wintypes.HWND]
    u32.SetForegroundWindow.restype = wintypes.BOOL
    u32.SetCursorPos.argtypes = [ctypes.c_int, ctypes.c_int]
    u32.SetCursorPos.restype = wintypes.BOOL
    u32.SendInput.argtypes = [wintypes.UINT, ctypes.c_void_p, ctypes.c_int]
    u32.SendInput.restype = wintypes.UINT
    u32.OpenClipboard.argtypes = [wintypes.HWND]
    u32.OpenClipboard.restype = wintypes.BOOL
    u32.EmptyClipboard.argtypes = []
    u32.EmptyClipboard.restype = wintypes.BOOL
    u32.CloseClipboard.argtypes = []
    u32.CloseClipboard.restype = wintypes.BOOL
    u32.GetClipboardData.argtypes = [wintypes.UINT]
    u32.GetClipboardData.restype = ctypes.c_void_p
    u32.SetClipboardData.argtypes = [wintypes.UINT, ctypes.c_void_p]
    u32.SetClipboardData.restype = ctypes.c_void_p

    g32.CreateCompatibleDC.argtypes = [wintypes.HDC]
    g32.CreateCompatibleDC.restype = wintypes.HDC
    g32.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
    g32.CreateCompatibleBitmap.restype = wintypes.HBITMAP
    g32.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
    g32.SelectObject.restype = wintypes.HGDIOBJ
    g32.SetStretchBltMode.argtypes = [wintypes.HDC, ctypes.c_int]
    g32.SetStretchBltMode.restype = ctypes.c_int
    g32.SetBrushOrgEx.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_void_p]
    g32.SetBrushOrgEx.restype = wintypes.BOOL
    g32.StretchBlt.argtypes = [
        wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
        wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
        wintypes.DWORD,
    ]
    g32.StretchBlt.restype = wintypes.BOOL
    g32.BitBlt.argtypes = [
        wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
        wintypes.HDC, ctypes.c_int, ctypes.c_int,
        wintypes.DWORD,
    ]
    g32.BitBlt.restype = wintypes.BOOL
    g32.GetDIBits.argtypes = [
        wintypes.HDC, wintypes.HBITMAP, wintypes.UINT, wintypes.UINT,
        ctypes.c_void_p, ctypes.c_void_p, wintypes.UINT,
    ]
    g32.GetDIBits.restype = ctypes.c_int
    g32.DeleteObject.argtypes = [wintypes.HGDIOBJ]
    g32.DeleteObject.restype = wintypes.BOOL
    g32.DeleteDC.argtypes = [wintypes.HDC]
    g32.DeleteDC.restype = wintypes.BOOL

    k32.GlobalAlloc.argtypes = [wintypes.UINT, ctypes.c_size_t]
    k32.GlobalAlloc.restype = ctypes.c_void_p
    k32.GlobalLock.argtypes = [ctypes.c_void_p]
    k32.GlobalLock.restype = ctypes.c_void_p
    k32.GlobalUnlock.argtypes = [ctypes.c_void_p]
    k32.GlobalUnlock.restype = wintypes.BOOL
    k32.GlobalFree.argtypes = [ctypes.c_void_p]
    k32.GlobalFree.restype = ctypes.c_void_p

    _WIN32_APIS = (u32, g32, k32)
    return _WIN32_APIS


def _ensure_dpi_aware():
    global _DPI_INIT
    if _DPI_INIT or os.name != 'nt':
        return
    _DPI_INIT = True
    u32, _, _ = _win32()
    try:
        # Per-Monitor DPI Aware v2，保证高分屏下截屏与鼠标坐标 100% 像素精确对齐
        u32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
        u32.SetProcessDpiAwarenessContext.restype = wintypes.BOOL
        u32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
    except Exception:
        try:
            ctypes.windll.shcore.SetProcessDpiAwareness(2)
        except Exception:
            try:
                u32.SetProcessDPIAware()
            except Exception:
                pass


def get_screen_size():
    if os.name != 'nt':
        return 0, 0
    _ensure_dpi_aware()
    u32, _, _ = _win32()
    return int(u32.GetSystemMetrics(0)), int(u32.GetSystemMetrics(1))


def _resolve_screen_xy(x, y, coord_mode='norm1000'):
    sw, sh = get_screen_size()
    if sw <= 0 or sh <= 0:
        raise ToolError('当前系统不支持 Windows 屏幕坐标定位。')
    try:
        fx = float(x)
        fy = float(y)
    except (TypeError, ValueError) as exc:
        raise ToolError('坐标 x 和 y 必须是数字。') from exc
    if coord_mode == 'pixel':
        px = int(round(fx))
        py = int(round(fy))
    else:
        px = int(round((max(0.0, min(1000.0, fx)) / 1000.0) * (sw - 1)))
        py = int(round((max(0.0, min(1000.0, fy)) / 1000.0) * (sh - 1)))
    px = max(0, min(sw - 1, px))
    py = max(0, min(sh - 1, py))
    return px, py, sw, sh


def _encode_png_rgb(width: int, height: int, rgb_bytes: bytes) -> bytes:
    """纯 Python 标准库 PNG 编码器（RGB 24-bit），零 Pillow 依赖。"""
    def chunk(tag: bytes, payload: bytes) -> bytes:
        body = tag + payload
        return struct.pack('>I', len(payload)) + body + struct.pack('>I', zlib.crc32(body) & 0xFFFFFFFF)

    stride = width * 3
    rows = bytearray()
    mv = memoryview(rgb_bytes)
    for y in range(height):
        rows.append(0)  # Filter type 0 (None)
        rows.extend(mv[y * stride:(y + 1) * stride])
    ihdr = struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)
    idat = zlib.compress(bytes(rows), level=5)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', ihdr) + chunk(b'IDAT', idat) + chunk(b'IEND', b'')


def capture_screen_png(*, max_width: int = 1280, crop=None):
    """使用原生 Win32 GDI 截取主屏幕（支持可选 0-1000 归一化区域局部放大裁切），编码为 PNG 字节流。"""
    if os.name != 'nt':
        raise ToolError('桌面截屏功能仅支持 Windows 系统。')
    _ensure_dpi_aware()
    u32, g32, _ = _win32()
    sw, sh = get_screen_size()
    if sw <= 0 or sh <= 0:
        raise ToolError('无法读取屏幕分辨率。')

    sx, sy, cw, ch = 0, 0, sw, sh
    if isinstance(crop, (list, tuple)) and len(crop) == 4:
        try:
            nx1, ny1, nx2, ny2 = [max(0.0, min(1000.0, float(v))) for v in crop]
            if nx2 > nx1 + 10 and ny2 > ny1 + 10:
                sx = int(round((nx1 / 1000.0) * sw))
                sy = int(round((ny1 / 1000.0) * sh))
                cw = max(16, int(round(((nx2 - nx1) / 1000.0) * sw)))
                ch = max(16, int(round(((ny2 - ny1) / 1000.0) * sh)))
                cw = min(cw, sw - sx)
                ch = min(ch, sh - sy)
        except (TypeError, ValueError):
            pass

    if cw > max_width:
        dw = max_width
        dh = max(1, int(round(ch * (max_width / cw))))
    else:
        dw, dh = cw, ch

    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_ = [
            ('biSize', wintypes.DWORD),
            ('biWidth', wintypes.LONG),
            ('biHeight', wintypes.LONG),
            ('biPlanes', wintypes.WORD),
            ('biBitCount', wintypes.WORD),
            ('biCompression', wintypes.DWORD),
            ('biSizeImage', wintypes.DWORD),
            ('biXPelsPerMeter', wintypes.LONG),
            ('biYPelsPerMeter', wintypes.LONG),
            ('biClrUsed', wintypes.DWORD),
            ('biClrImportant', wintypes.DWORD),
        ]

    class BITMAPINFO(ctypes.Structure):
        _fields_ = [('bmiHeader', BITMAPINFOHEADER), ('bmiColors', wintypes.DWORD * 3)]

    hdc_screen = u32.GetDC(None)
    if not hdc_screen:
        raise ToolError('无法获取 Windows 屏幕设备上下文。')
    hdc_mem = g32.CreateCompatibleDC(hdc_screen)
    hbm = g32.CreateCompatibleBitmap(hdc_screen, dw, dh)
    old_obj = g32.SelectObject(hdc_mem, hbm)
    try:
        SRCCOPY = 0x00CC0020
        HALFTONE = 4
        if dw != cw or dh != ch:
            g32.SetStretchBltMode(hdc_mem, HALFTONE)
            g32.SetBrushOrgEx(hdc_mem, 0, 0, None)
            ok = g32.StretchBlt(hdc_mem, 0, 0, dw, dh, hdc_screen, sx, sy, cw, ch, SRCCOPY)
        else:
            ok = g32.BitBlt(hdc_mem, 0, 0, dw, dh, hdc_screen, sx, sy, SRCCOPY)
        if not ok:
            raise ToolError('Windows GDI 截屏失败（可能处于锁屏或受保护的桌面）。')

        bmi = BITMAPINFO()
        bmi.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
        bmi.bmiHeader.biWidth = dw
        bmi.bmiHeader.biHeight = -dh  # top-down DIB
        bmi.bmiHeader.biPlanes = 1
        bmi.bmiHeader.biBitCount = 32
        bmi.bmiHeader.biCompression = 0  # BI_RGB

        buf = ctypes.create_string_buffer(dw * dh * 4)
        lines = g32.GetDIBits(hdc_mem, hbm, 0, dh, buf, ctypes.byref(bmi), 0)
        if lines == 0:
            raise ToolError('读取屏幕像素缓冲失败。')
        bgra = buf.raw
    finally:
        if old_obj:
            g32.SelectObject(hdc_mem, old_obj)
        if hbm:
            g32.DeleteObject(hbm)
        if hdc_mem:
            g32.DeleteDC(hdc_mem)
        u32.ReleaseDC(None, hdc_screen)

    # BGRA -> RGB 切片高速转换（纯字节切片，比 Python 逐像素循环快 100 倍！）
    rgb = bytearray(dw * dh * 3)
    rgb[0::3] = bgra[2::4]
    rgb[1::3] = bgra[1::4]
    rgb[2::3] = bgra[0::4]
    png_bytes = _encode_png_rgb(dw, dh, bytes(rgb))
    return {
        'png_bytes': png_bytes,
        'b64': b64encode(png_bytes).decode('ascii'),
        'mime': 'image/png',
        'screen_w': sw,
        'screen_h': sh,
        'img_w': dw,
        'img_h': dh,
    }


_GDIPLUS_LOCK = threading.Lock()
_GDIPLUS_READY = False
_GDIPLUS_TOKEN = None


def _ensure_gdiplus():
    """延迟单次初始化 Windows 原生 GDI+，用于零依赖高速 JPEG 帧编码。"""
    global _GDIPLUS_READY, _GDIPLUS_TOKEN
    if _GDIPLUS_READY:
        return True
    with _GDIPLUS_LOCK:
        if _GDIPLUS_READY:
            return True
        if os.name != 'nt':
            return False
        try:
            gdiplus = ctypes.windll.gdiplus
            ole32 = ctypes.windll.ole32
            kernel32 = ctypes.windll.kernel32

            class _GdiplusStartupInput(ctypes.Structure):
                _fields_ = [
                    ('GdiplusVersion', wintypes.UINT),
                    ('DebugEventCallback', ctypes.c_void_p),
                    ('SuppressBackgroundThread', wintypes.BOOL),
                    ('SuppressExternalCodecs', wintypes.BOOL),
                ]

            ole32.CreateStreamOnHGlobal.argtypes = [ctypes.c_void_p, wintypes.BOOL, ctypes.POINTER(ctypes.c_void_p)]
            ole32.GetHGlobalFromStream.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)]
            kernel32.GlobalSize.argtypes = [ctypes.c_void_p]
            kernel32.GlobalSize.restype = ctypes.c_size_t
            kernel32.GlobalLock.argtypes = [ctypes.c_void_p]
            kernel32.GlobalLock.restype = ctypes.c_void_p
            kernel32.GlobalUnlock.argtypes = [ctypes.c_void_p]
            gdiplus.GdiplusStartup.argtypes = [
                ctypes.POINTER(ctypes.c_void_p),
                ctypes.POINTER(_GdiplusStartupInput),
                ctypes.c_void_p,
            ]
            gdiplus.GdipCreateBitmapFromHBITMAP.argtypes = [
                ctypes.c_void_p,
                ctypes.c_void_p,
                ctypes.POINTER(ctypes.c_void_p),
            ]
            gdiplus.GdipSaveImageToStream.argtypes = [
                ctypes.c_void_p,
                ctypes.c_void_p,
                ctypes.c_void_p,
                ctypes.c_void_p,
            ]
            gdiplus.GdipDisposeImage.argtypes = [ctypes.c_void_p]

            token = ctypes.c_void_p()
            si = _GdiplusStartupInput(1, None, False, False)
            if gdiplus.GdiplusStartup(ctypes.byref(token), ctypes.byref(si), None) == 0:
                _GDIPLUS_TOKEN = token
                _GDIPLUS_READY = True
                return True
        except Exception:
            return False
    return False


def get_foreground_window_title() -> str:
    """读取当前焦点窗口标题（非阻塞、用于实时云电脑顶栏展示）。"""
    if os.name != 'nt':
        return ''
    try:
        u32, _, _ = _win32()
        hwnd = u32.GetForegroundWindow()
        if not hwnd:
            return ''
        length = u32.GetWindowTextLengthW(hwnd)
        if length <= 0:
            return ''
        buf = ctypes.create_unicode_buffer(length + 1)
        u32.GetWindowTextW(hwnd, buf, length + 1)
        return buf.value.strip()[:120]
    except Exception:
        return ''


def capture_screen_jpeg(*, max_width: int = 1080, quality: int = 72):
    """高速截取 Windows 实时屏幕并编码为低带宽 JPEG（~10ms、~30KB），失败时自动回退 PNG。"""
    if os.name != 'nt':
        raise ToolError('桌面截屏功能仅支持 Windows 系统。')
    if not _ensure_gdiplus():
        shot = capture_screen_png(max_width=max_width)
        return {
            'bytes': shot['png_bytes'],
            'b64': shot['b64'],
            'mime': 'image/png',
            'screen_w': shot['screen_w'],
            'screen_h': shot['screen_h'],
            'img_w': shot['img_w'],
            'img_h': shot['img_h'],
        }

    _ensure_dpi_aware()
    u32, g32, _ = _win32()
    gdiplus = ctypes.windll.gdiplus
    ole32 = ctypes.windll.ole32
    kernel32 = ctypes.windll.kernel32

    sw, sh = get_screen_size()
    if sw <= 0 or sh <= 0:
        raise ToolError('无法读取屏幕分辨率。')
    if sw > max_width:
        dw = max_width
        dh = max(1, int(round(sh * (max_width / sw))))
    else:
        dw, dh = sw, sh

    class _GUID(ctypes.Structure):
        _fields_ = [
            ('Data1', wintypes.DWORD),
            ('Data2', wintypes.WORD),
            ('Data3', wintypes.WORD),
            ('Data4', ctypes.c_ubyte * 8),
        ]

    class _EncoderParameter(ctypes.Structure):
        _fields_ = [
            ('Guid', _GUID),
            ('NumberOfValues', wintypes.ULONG),
            ('Type', wintypes.ULONG),
            ('Value', ctypes.c_void_p),
        ]

    class _EncoderParameters(ctypes.Structure):
        _fields_ = [('Count', wintypes.UINT), ('Parameter', _EncoderParameter * 1)]

    def _make_guid(d1, d2, d3, d4_hex):
        g = _GUID()
        g.Data1, g.Data2, g.Data3 = d1, d2, d3
        raw = bytes.fromhex(d4_hex)
        for i in range(8):
            g.Data4[i] = raw[i]
        return g

    clsid_jpeg = _make_guid(0x557CF401, 0x1A04, 0x11D3, '9A730000F81EF32E')
    guid_quality = _make_guid(0x1D5BE4B5, 0xFA4A, 0x452D, '9CDD5DB35105E7EB')

    hdc_screen = u32.GetDC(None)
    if not hdc_screen:
        raise ToolError('无法获取 Windows 屏幕设备上下文。')
    hdc_mem = g32.CreateCompatibleDC(hdc_screen)
    hbm = g32.CreateCompatibleBitmap(hdc_screen, dw, dh)
    old_obj = g32.SelectObject(hdc_mem, hbm)
    gp_bmp = ctypes.c_void_p()
    stream = ctypes.c_void_p()
    try:
        SRCCOPY = 0x00CC0020
        HALFTONE = 4
        if dw != sw or dh != sh:
            g32.SetStretchBltMode(hdc_mem, HALFTONE)
            g32.SetBrushOrgEx(hdc_mem, 0, 0, None)
            ok = g32.StretchBlt(hdc_mem, 0, 0, dw, dh, hdc_screen, 0, 0, sw, sh, SRCCOPY)
        else:
            ok = g32.BitBlt(hdc_mem, 0, 0, dw, dh, hdc_screen, 0, 0, SRCCOPY)
        if not ok:
            raise ToolError('Windows GDI 截屏失败（可能处于锁屏或受保护的桌面）。')
        # 必须在 GdipCreateBitmapFromHBITMAP 前把 hbm 从 hdc_mem 取消选入，防止 GDI 资源锁冲突
        if old_obj:
            g32.SelectObject(hdc_mem, old_obj)
            old_obj = None
        if gdiplus.GdipCreateBitmapFromHBITMAP(hbm, None, ctypes.byref(gp_bmp)) != 0 or not gp_bmp.value:
            raise ToolError('GDI+ 创建位图失败。')
        if ole32.CreateStreamOnHGlobal(None, True, ctypes.byref(stream)) != 0 or not stream.value:
            raise ToolError('创建内存流失败。')
        q_val = ctypes.c_ulong(max(30, min(95, int(quality))))
        ep = _EncoderParameters()
        ep.Count = 1
        ep.Parameter[0].Guid = guid_quality
        ep.Parameter[0].NumberOfValues = 1
        ep.Parameter[0].Type = 4
        ep.Parameter[0].Value = ctypes.addressof(q_val)
        if gdiplus.GdipSaveImageToStream(gp_bmp, stream, ctypes.byref(clsid_jpeg), ctypes.byref(ep)) != 0:
            raise ToolError('GDI+ JPEG 编码失败。')
        hglob = ctypes.c_void_p()
        ole32.GetHGlobalFromStream(stream, ctypes.byref(hglob))
        size = kernel32.GlobalSize(hglob)
        ptr = kernel32.GlobalLock(hglob)
        try:
            jpeg_bytes = ctypes.string_at(ptr, size) if (ptr and size > 0) else b''
        finally:
            if ptr:
                kernel32.GlobalUnlock(hglob)
        if not jpeg_bytes:
            raise ToolError('JPEG 编码输出为空。')
    finally:
        if gp_bmp.value:
            gdiplus.GdipDisposeImage(gp_bmp)
        if stream.value:
            try:
                vtbl = ctypes.cast(stream, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
                release_fn = ctypes.WINFUNCTYPE(ctypes.c_ulong, ctypes.c_void_p)(vtbl[2])
                release_fn(stream)
            except Exception:
                pass
        if old_obj:
            g32.SelectObject(hdc_mem, old_obj)
        if hbm:
            g32.DeleteObject(hbm)
        if hdc_mem:
            g32.DeleteDC(hdc_mem)
        u32.ReleaseDC(None, hdc_screen)

    return {
        'bytes': jpeg_bytes,
        'b64': b64encode(jpeg_bytes).decode('ascii'),
        'mime': 'image/jpeg',
        'screen_w': sw,
        'screen_h': sh,
        'img_w': dw,
        'img_h': dh,
    }


def list_desktop_windows(limit: int = 25):
    """枚举当前桌面上所有可见窗口及其标题与归一化坐标。"""
    if os.name != 'nt':
        raise ToolError('窗口管理功能仅支持 Windows 系统。')
    _ensure_dpi_aware()
    u32, _, _ = _win32()
    sw, sh = get_screen_size()
    fg = u32.GetForegroundWindow() or 0
    found = []

    class RECT(ctypes.Structure):
        _fields_ = [('left', wintypes.LONG), ('top', wintypes.LONG),
                    ('right', wintypes.LONG), ('bottom', wintypes.LONG)]

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def enum_cb(hwnd, _lparam):
        if not u32.IsWindowVisible(hwnd):
            return True
        length = u32.GetWindowTextLengthW(hwnd)
        if length <= 0:
            return True
        buf = ctypes.create_unicode_buffer(length + 1)
        u32.GetWindowTextW(hwnd, buf, length + 1)
        title = buf.value.strip()
        if not title:
            return True
        rect = RECT()
        if not u32.GetWindowRect(hwnd, ctypes.byref(rect)):
            return True
        w = rect.right - rect.left
        h = rect.bottom - rect.top
        if w < 40 or h < 30:
            return True
        cx = int(round(((rect.left + rect.right) / 2.0) / max(1, sw) * 1000))
        cy = int(round(((rect.top + rect.bottom) / 2.0) / max(1, sh) * 1000))
        found.append({
            'hwnd': int(hwnd),
            'title': title[:120],
            'active': int(hwnd) == int(fg),
            'rect': (rect.left, rect.top, rect.right, rect.bottom),
            'center_norm': (max(0, min(1000, cx)), max(0, min(1000, cy))),
        })
        return len(found) < limit

    u32.EnumWindows(enum_cb, 0)
    return found


def format_windows_list() -> str:
    wins = list_desktop_windows()
    if not wins:
        return '当前未检测到可见桌面窗口。'
    lines = ['当前可见桌面窗口（括号内为窗口中心 0-1000 归一化坐标）：']
    for idx, w in enumerate(wins, 1):
        tag = '【当前前台】' if w['active'] else ''
        cx, cy = w['center_norm']
        l, t, r, b = w['rect']
        lines.append(f'{idx}. {tag}{w["title"]}  — 中心({cx}, {cy}) 像素[{l},{t},{r},{b}]')
    return '\n'.join(lines)


def focus_desktop_window(title_keyword: str) -> str:
    kw = (title_keyword or '').strip()
    if not kw:
        raise ToolError('请提供要切换的窗口标题关键词。')
    wins = list_desktop_windows(limit=60)
    hit = next((w for w in wins if kw.lower() in w['title'].lower()), None)
    if not hit:
        raise ToolError(f'未找到标题包含「{kw}」的可见窗口。')
    u32, _, _ = _win32()
    hwnd = wintypes.HWND(hit['hwnd'])
    SW_RESTORE = 9
    if u32.IsIconic(hwnd):
        u32.ShowWindow(hwnd, SW_RESTORE)
    u32.BringWindowToTop(hwnd)
    u32.SetForegroundWindow(hwnd)
    return f'已将窗口置顶激活：{hit["title"]}'


_BLOCKED_LAUNCH_EXTS = {
    '.bat', '.cmd', '.ps1', '.psm1', '.vbs', '.vbe', '.js', '.jse', '.wsf', '.wsh',
    '.hta', '.scr', '.pif', '.com', '.msi', '.msp', '.msc', '.reg', '.cpl', '.lnk',
    '.url', '.inf', '.py', '.pyw', '.sh',
}


def launch_desktop_app(app: str, args: str = '') -> str:
    if os.name != 'nt':
        raise ToolError('启动桌面程序仅支持 Windows 系统。')
    target = (app or '').strip().strip('"').strip("'")
    if not target or len(target) > 260 or any(c in target for c in ('\n', '\r', '\0', '&', '|', ';', '`', '$', '<', '>')):
        raise ToolError('程序名称或路径格式无效。')
    # 拦截 UNC 远程共享路径（\\host\share 或 //host/share），防止 NTLM 凭据泄露或远程代码执行
    if target.startswith(('\\\\', '//')):
        raise ToolError('安全限制：禁止通过 launch_app 启动网络共享（UNC）路径。')
    # 拦截任意 URI 协议（如 ms-msdt:、file:、search-ms:、javascript:），仅允许合法 Windows 盘符路径（如 C:\...）
    if ':' in target:
        is_drive_path = len(target) >= 3 and target[0].isascii() and target[0].isalpha() and target[1] == ':' and target[2] in ('\\', '/') and ':' not in target[2:]
        if not is_drive_path:
            raise ToolError('安全限制：禁止通过 launch_app 调用自定义 URI 协议。')

    aliases = {
        '记事本': 'notepad.exe',
        'notepad': 'notepad.exe',
        '计算器': 'calc.exe',
        'calc': 'calc.exe',
        '画图': 'mspaint.exe',
        'mspaint': 'mspaint.exe',
        '资源管理器': 'explorer.exe',
        'explorer': 'explorer.exe',
        'edge': 'msedge.exe',
        'msedge': 'msedge.exe',
        '浏览器': 'msedge.exe',
        'chrome': 'chrome.exe',
        'cmd': 'cmd.exe',
        'powershell': 'powershell.exe',
        '任务管理器': 'taskmgr.exe',
    }
    exe = aliases.get(target.lower(), target)
    suffix = Path(exe).suffix.lower()
    if suffix in _BLOCKED_LAUNCH_EXTS:
        raise ToolError(f'安全限制：禁止通过 launch_app 直接执行脚本或系统外壳文件（{suffix}）。')
    if ('\\' in exe or '/' in exe) and suffix != '.exe':
        raise ToolError('安全限制：指定路径启动时仅允许本地 .exe 可执行程序。')
    if '\\' not in exe and '/' not in exe and suffix and suffix != '.exe':
        raise ToolError(f'安全限制：仅允许启动 .exe 程序，已拦截「{exe}」。')

    cmd = [exe] + ([args.strip()] if isinstance(args, str) and args.strip() else [])
    try:
        subprocess.Popen(cmd, shell=False, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError as exc:
        # 仅对内置白名单别名或已核实存在的本地 .exe 文件回退 os.startfile，严禁任意 ShellExecute
        safe_startfile = (
            exe in aliases.values()
            or (Path(exe).suffix.lower() == '.exe' and Path(exe).is_file())
        )
        if not safe_startfile:
            raise ToolError(f'无法启动程序「{target}」（仅允许 PATH 中可解析的 .exe 或已存在的本地 .exe 路径）。') from exc
        try:
            os.startfile(exe)
        except OSError as exc2:
            raise ToolError(f'无法启动程序「{target}」：{exc2}') from exc2
    time.sleep(0.45)
    return f'已启动程序：{exe}'


# --- Win32 SendInput 结构体（鼠标与键盘硬件级模拟） ---
if os.name == 'nt':
    ULONG_PTR = ctypes.c_uint64 if ctypes.sizeof(ctypes.c_void_p) == 8 else ctypes.c_uint32

    class _MOUSEINPUT(ctypes.Structure):
        _fields_ = [
            ('dx', wintypes.LONG),
            ('dy', wintypes.LONG),
            ('mouseData', wintypes.DWORD),
            ('dwFlags', wintypes.DWORD),
            ('time', wintypes.DWORD),
            ('dwExtraInfo', ULONG_PTR),
        ]

    class _KEYBDINPUT(ctypes.Structure):
        _fields_ = [
            ('wVk', wintypes.WORD),
            ('wScan', wintypes.WORD),
            ('dwFlags', wintypes.DWORD),
            ('time', wintypes.DWORD),
            ('dwExtraInfo', ULONG_PTR),
        ]

    class _HARDWAREINPUT(ctypes.Structure):
        _fields_ = [('uMsg', wintypes.DWORD), ('wParamL', wintypes.WORD), ('wParamH', wintypes.WORD)]

    class _INPUTUNION(ctypes.Union):
        _fields_ = [('mi', _MOUSEINPUT), ('ki', _KEYBDINPUT), ('hi', _HARDWAREINPUT)]

    class _INPUT(ctypes.Structure):
        _fields_ = [('type', wintypes.DWORD), ('u', _INPUTUNION)]


def _send_inputs(inputs):
    u32, _, _ = _win32()
    arr = (_INPUT * len(inputs))(*inputs)
    u32.SendInput(len(inputs), arr, ctypes.sizeof(_INPUT))


def mouse_move_to(x, y, coord_mode='norm1000') -> str:
    if os.name != 'nt':
        raise ToolError('鼠标控制仅支持 Windows 系统。')
    px, py, sw, sh = _resolve_screen_xy(x, y, coord_mode)
    u32, _, _ = _win32()
    u32.SetCursorPos(px, py)
    return f'已将鼠标移动到 ({px}, {py})（屏幕 {sw}x{sh}）'


_POINTER_MARKERS_LOCK = threading.Lock()
_POINTER_MARKERS: list[dict] = []
_POINTER_MARKER_SEQ = 0


def record_pointer_marker(px: int, py: int, action: str = '点击') -> dict:
    """记录最近一次本机电脑操控鼠标坐标，供桌面端透明穿透浮窗实时绘制点击涟漪。"""
    global _POINTER_MARKER_SEQ
    with _POINTER_MARKERS_LOCK:
        _POINTER_MARKER_SEQ += 1
        item = {
            'seq': _POINTER_MARKER_SEQ,
            'x': int(px),
            'y': int(py),
            'action': str(action or '点击'),
            'ts': int(time.time() * 1000),
        }
        _POINTER_MARKERS.append(item)
        if len(_POINTER_MARKERS) > 40:
            del _POINTER_MARKERS[:-40]
        return item


def list_pointer_markers(since_seq: int = 0) -> dict:
    with _POINTER_MARKERS_LOCK:
        items = [m for m in _POINTER_MARKERS if m['seq'] > since_seq]
        return {'seq': _POINTER_MARKER_SEQ, 'markers': items}


def mouse_click_at(x, y, button='left', clicks=1, coord_mode='norm1000') -> str:
    if os.name != 'nt':
        raise ToolError('鼠标点击仅支持 Windows 系统。')
    px, py, sw, sh = _resolve_screen_xy(x, y, coord_mode)
    btn = (button or 'left').lower()
    flags = {
        'left': (0x0002, 0x0004),
        'right': (0x0008, 0x0010),
        'middle': (0x0020, 0x0040),
    }.get(btn)
    if not flags:
        raise ToolError('鼠标按键仅支持 left / right / middle。')
    count = max(1, min(3, int(clicks or 1)))
    btn_zh = {'left': '左键', 'right': '右键', 'middle': '中键'}[btn]
    act_zh = '双击' if count == 2 else ('三击' if count == 3 else '单击')
    record_pointer_marker(px, py, f'{btn_zh}{act_zh}' if btn != 'left' or count > 1 else '点击')
    u32, _, _ = _win32()
    u32.SetCursorPos(px, py)
    time.sleep(0.04)
    down_f, up_f = flags
    for i in range(count):
        ev_down = _INPUT(type=0, u=_INPUTUNION(mi=_MOUSEINPUT(dwFlags=down_f)))
        ev_up = _INPUT(type=0, u=_INPUTUNION(mi=_MOUSEINPUT(dwFlags=up_f)))
        _send_inputs([ev_down, ev_up])
        if i + 1 < count:
            time.sleep(0.06)
    return f'已在屏幕像素 ({px}, {py}) 执行鼠标{btn_zh}{act_zh}（屏幕 {sw}x{sh}）'


def mouse_drag_between(from_x, from_y, to_x, to_y, coord_mode='norm1000') -> str:
    if os.name != 'nt':
        raise ToolError('鼠标拖拽仅支持 Windows 系统。')
    x1, y1, _, _ = _resolve_screen_xy(from_x, from_y, coord_mode)
    x2, y2, _, _ = _resolve_screen_xy(to_x, to_y, coord_mode)
    record_pointer_marker(x1, y1, '开始拖拽')
    u32, _, _ = _win32()
    u32.SetCursorPos(x1, y1)
    time.sleep(0.04)
    _send_inputs([_INPUT(type=0, u=_INPUTUNION(mi=_MOUSEINPUT(dwFlags=0x0002)))])
    steps = 12
    for i in range(1, steps + 1):
        nx = int(round(x1 + (x2 - x1) * (i / steps)))
        ny = int(round(y1 + (y2 - y1) * (i / steps)))
        u32.SetCursorPos(nx, ny)
        time.sleep(0.015)
    _send_inputs([_INPUT(type=0, u=_INPUTUNION(mi=_MOUSEINPUT(dwFlags=0x0004)))])
    record_pointer_marker(x2, y2, '松开拖拽')
    return f'已将鼠标从 ({x1}, {y1}) 拖拽至 ({x2}, {y2})'


def mouse_scroll_wheel(delta, x=None, y=None, coord_mode='norm1000') -> str:
    if os.name != 'nt':
        raise ToolError('鼠标滚轮控制仅支持 Windows 系统。')
    raw_d = int(delta or 0)
    # 兼容两种传参习惯：滚轮格数（如 -3）与 Win32 原始像素刻度（如 -360）
    if abs(raw_d) >= 60:
        steps = max(-20, min(20, int(round(raw_d / 120.0)) or (-1 if raw_d < 0 else 1)))
    else:
        steps = max(-20, min(20, raw_d))
    if x is not None and y is not None:
        px, py, _, _ = _resolve_screen_xy(x, y, coord_mode)
        u32, _, _ = _win32()
        u32.SetCursorPos(px, py)
        time.sleep(0.03)
    WHEEL_DELTA = 120
    MOUSEEVENTF_WHEEL = 0x0800
    ev = _INPUT(type=0, u=_INPUTUNION(mi=_MOUSEINPUT(mouseData=ctypes.c_uint32(steps * WHEEL_DELTA).value,
                                                     dwFlags=MOUSEEVENTF_WHEEL)))
    _send_inputs([ev])
    direction = '向上' if steps > 0 else '向下'
    return f'已{direction}滚动鼠标滚轮 {abs(steps)} 格'


_VK_MAP = {
    'ctrl': 0x11, 'control': 0x11, 'alt': 0x12, 'menu': 0x12, 'shift': 0x10,
    'win': 0x5B, 'lwin': 0x5B, 'super': 0x5B, 'cmd': 0x5B,
    'enter': 0x0D, 'return': 0x0D, 'tab': 0x09, 'esc': 0x1B, 'escape': 0x1B,
    'space': 0x20, 'backspace': 0x08, 'back': 0x08, 'delete': 0x2E, 'del': 0x2E,
    'insert': 0x2D, 'home': 0x24, 'end': 0x23, 'pageup': 0x21, 'pagedown': 0x22,
    'up': 0x26, 'down': 0x28, 'left': 0x25, 'right': 0x27,
    'prtsc': 0x2C, 'printscreen': 0x2C,
    **{f'f{i}': 0x6F + i for i in range(1, 13)},
    **{chr(c): c for c in range(ord('0'), ord('9') + 1)},
    **{chr(c).lower(): c for c in range(ord('A'), ord('Z') + 1)},
}


def _open_clipboard_retry(u32, retries: int = 8) -> bool:
    for _ in range(retries):
        if u32.OpenClipboard(None):
            return True
        time.sleep(0.035)
    return False


def keyboard_type_text(text: str, press_enter: bool = False) -> str:
    if os.name != 'nt':
        raise ToolError('键盘输入控制仅支持 Windows 系统。')
    if not isinstance(text, str) or not text or len(text) > 4000:
        raise ToolError('输入文本需为 1-4000 字符。')
    # 对中文 / 长文本优先采用「安全备份剪贴板 -> 写入 -> Ctrl+V -> 还原剪贴板」防丢字策略，失败时自动回退 SendInput Unicode
    has_non_ascii = any(ord(c) > 127 for c in text)
    if (has_non_ascii or len(text) > 48) and '\n' not in text:
        prev_clip = None
        try:
            prev_clip = read_clipboard_text()
        except Exception:
            prev_clip = None
        try:
            write_clipboard_text(text)
            time.sleep(0.04)
            keyboard_press_hotkey('ctrl+v')
            time.sleep(0.06)
            if press_enter:
                keyboard_press_hotkey('enter')
            if prev_clip and not prev_clip.startswith('（剪贴板'):
                time.sleep(0.06)
                try:
                    write_clipboard_text(prev_clip)
                except Exception:
                    pass
            preview = text if len(text) <= 40 else text[:40] + '…'
            return f'已键入文本：「{preview}」' + ('（并按下回车）' if press_enter else '')
        except Exception:
            pass
    KEYEVENTF_UNICODE = 0x0004
    KEYEVENTF_KEYUP = 0x0002
    events = []
    # 使用 UTF-16LE 编码单元发送 KEYEVENTF_UNICODE，完整支持中文、标点与 Emoji
    raw_u16 = text.encode('utf-16-le')
    for i in range(0, len(raw_u16), 2):
        code_unit = struct.unpack_from('<H', raw_u16, i)[0]
        if code_unit == 0x000A:  # \n -> Enter 键
            events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=0x0D))))
            events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=0x0D, dwFlags=KEYEVENTF_KEYUP))))
        elif code_unit == 0x000D:
            continue
        else:
            events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wScan=code_unit, dwFlags=KEYEVENTF_UNICODE))))
            events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wScan=code_unit, dwFlags=KEYEVENTF_UNICODE | KEYEVENTF_KEYUP))))
    if press_enter:
        events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=0x0D))))
        events.append(_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=0x0D, dwFlags=KEYEVENTF_KEYUP))))
    # 分批发送避免单次缓冲过大
    for idx in range(0, len(events), 120):
        _send_inputs(events[idx:idx + 120])
        time.sleep(0.01)
    preview = text if len(text) <= 40 else text[:40] + '…'
    return f'已键入文本：「{preview}」' + ('（并按下回车）' if press_enter else '')


def keyboard_press_hotkey(keys: str) -> str:
    if os.name != 'nt':
        raise ToolError('快捷键控制仅支持 Windows 系统。')
    parts = [p.strip().lower() for p in (keys or '').split('+') if p.strip()]
    if not parts or len(parts) > 4:
        raise ToolError('请提供有效的按键组合，例如 ctrl+c、alt+tab 或 enter。')
    vks = []
    for p in parts:
        vk = _VK_MAP.get(p)
        if vk is None:
            raise ToolError(f'不支持的按键名：{p}')
        vks.append(vk)
    KEYEVENTF_KEYUP = 0x0002
    events = [_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=vk))) for vk in vks]
    events += [_INPUT(type=1, u=_INPUTUNION(ki=_KEYBDINPUT(wVk=vk, dwFlags=KEYEVENTF_KEYUP))) for vk in reversed(vks)]
    _send_inputs(events)
    return f'已按下快捷键：{"+".join(parts)}'


def read_clipboard_text() -> str:
    if os.name != 'nt':
        raise ToolError('读取剪贴板仅支持 Windows 系统。')
    CF_UNICODETEXT = 13
    u32, _, k32 = _win32()
    if not _open_clipboard_retry(u32):
        raise ToolError('无法打开 Windows 剪贴板（可能正被其他程序占用）。')
    try:
        handle = u32.GetClipboardData(CF_UNICODETEXT)
        if not handle:
            return '（剪贴板中当前没有文字内容）'
        ptr = k32.GlobalLock(handle)
        if not ptr:
            return '（剪贴板中当前没有文字内容）'
        try:
            text = ctypes.wstring_at(ptr)
        finally:
            k32.GlobalUnlock(handle)
        return text[:12000] if text else '（剪贴板为空）'
    finally:
        u32.CloseClipboard()


def write_clipboard_text(text: str) -> str:
    if os.name != 'nt':
        raise ToolError('写入剪贴板仅支持 Windows 系统。')
    if not isinstance(text, str) or len(text) > 64000:
        raise ToolError('剪贴板文本长度超出限制（最多 64,000 字符）。')
    CF_UNICODETEXT = 13
    GMEM_MOVEABLE = 0x0002
    u32, _, k32 = _win32()

    raw = (text + '\0').encode('utf-16-le')
    hmem = k32.GlobalAlloc(GMEM_MOVEABLE, len(raw))
    if not hmem:
        raise ToolError('分配剪贴板内存失败。')
    ptr = k32.GlobalLock(hmem)
    ctypes.memmove(ptr, raw, len(raw))
    k32.GlobalUnlock(hmem)
    if not _open_clipboard_retry(u32):
        k32.GlobalFree(hmem)
        raise ToolError('无法打开 Windows 剪贴板。')
    try:
        u32.EmptyClipboard()
        u32.SetClipboardData(CF_UNICODETEXT, hmem)
    finally:
        u32.CloseClipboard()
    return f'已将 {len(text)} 字复制到 Windows 剪贴板。'
