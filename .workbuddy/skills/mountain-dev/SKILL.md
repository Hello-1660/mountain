---
name: mountain-dev
description: Mountain 桌面启动器（Tauri v2 + React 19）的持续开发维护技能。当需要在本仓库继续推进插件式架构改造、读写节点台账、查阅技术架构与模块职责、或执行验证与提交流程时，应使用本技能。触发场景包括「继续 Mountain 开发」「下一个节点」「当前进度」「插件架构」「标记节点完成」「新建节点」。
agent_created: true
---

# Mountain 项目维护与推进

## 目的

为 Mountain 桌面启动器仓库提供持续开发的上下文与操作规程：快速恢复项目全貌、
按节点台账推进插件式架构改造、并用统一的验证标准保证每一步可回滚、可验证。

## 何时使用

- 需要继续本项目的开发、重构或 bug 修复
- 需要知道「当前做到哪了 / 下一步做什么」
- 需要新建、补充、标记或阻塞节点
- 需要了解某段代码属于哪个模块、改动会影响什么
- 涉及插件架构（皮肤 / 搜索 / 扫描）
- 需要在改动后执行验证与提交

## 开工三步（每次会话都做）

1. **读进度**：`python .workbuddy/skills/mountain-dev/scripts/node.py next`
2. **读节点详情**：`python .workbuddy/skills/mountain-dev/scripts/node.py show <ID>` —— 重点看「验收口径」
3. **读背景**：本仓库根目录 `PLUGIN-ARCHITECTURE.md`（架构权威）+ `.workbuddy/memory/` 下最近的日志

不要凭记忆判断进度；`.workbuddy/memory/PROGRESS.md` 是唯一事实来源。

## 项目速览

Windows 桌面启动器：常驻底部的**便捷栏（dock）** + 快捷键唤出的**全部应用库（library）**。
v1.3.0，正在改造为插件式架构（皮肤 / 搜索 / 扫描三类运行期插件）。

- 后端 Rust（Tauri v2），`src-tauri/src/` 按职责拆成 17 个模块，`lib.rs` 只做装配
- 前端 React 19 + TS + Vite，`src/features/{dock,library}/` 按功能域组织，
  library 内部再分 `components/` · `hooks/` · `styles/`
- IPC 调用统一收口在 `src/lib/api.ts`（25 个命令），组件里不出现裸 `invoke("...")`
- 前端状态与逻辑放 hooks，components 只负责渲染

详细的模块职责、目录地图、落盘数据、已知坑：见 `references/architecture.md`。

## 推进方向

主线是**插件式架构**，分 5 个 Wave：W0 启动插桩 → W1 骨架 → W2 扫描 → W3 搜索 → W4 皮肤，
随后落地 P0~P3 插件（计算器 / 网页直达 / 系统命令 / 游戏扫描 / 皮肤包…）。

核心设计：搜索插件的返回值要能携带 `action`（**搜索即命令**），
使计算器、网页、系统命令都落在同一个扩展点上。

Wave 划分、能力分层（L0 声明式 / L1 前端模块 / L2 外部进程）、性能红线、插件路线图：
见 `references/roadmap.md`。任何实现细节以根目录 `PLUGIN-ARCHITECTURE.md` 为准。

## 节点操作

台账：`.workbuddy/memory/PROGRESS.md`（8 列表格）
脚本：`.workbuddy/skills/mountain-dev/scripts/node.py`

```bash
python .workbuddy/skills/mountain-dev/scripts/node.py list [--status pending]
python .workbuddy/skills/mountain-dev/scripts/node.py next
python .workbuddy/skills/mountain-dev/scripts/node.py show W1-1
python .workbuddy/skills/mountain-dev/scripts/node.py add  --id W1-5 --title "..." --deps W1-1 --ac "..."
python .workbuddy/skills/mountain-dev/scripts/node.py set  W1-5 --status in_progress
python .workbuddy/skills/mountain-dev/scripts/node.py done W1-5 --commit <sha>
python .workbuddy/skills/mountain-dev/scripts/node.py block W1-5 --reason "..."
```

四条时机规则（详细版见 `references/node-protocol.md`）：

- **读取**：开工前 `next` + `show`；不要凭记忆
- **新建**：拆分 Wave、发现计划外工作项、需求变更、登记风险 —— 且必须同时给出验收口径
- **补充**：验收口径含糊、发现新依赖、范围变化、拿到新信息 —— 补充不改状态
- **标记完成**：**验证证据齐备后**才可 `done`；只完成一部分就保持 `in_progress`；
  被外部因素卡住用 `block --reason`

## 验证与收工

标 `done` 前逐项打勾：

```bash
cd src-tauri && cargo check --message-format short   # Rust 编译
cd src-tauri && cargo test --lib                     # Rust 单测
npx tsc --noEmit                                     # 前端类型
npm run build                                        # 前端构建
npm run tauri dev                                    # 8 秒后读控制台「启动耗时基线」表
```

无法执行的项（如未启动桌面端）必须在汇报的「已知限制」里显式声明，禁止隐藏。

收工动作：更新节点状态 → 追加 `.workbuddy/memory/YYYY-MM-DD.md` 日志 →
长期约定同步 `MEMORY.md` → 每个 Wave 一个 commit →
按「变更摘要 / 验证证据 / 已知限制 / 下一步」汇报。

## 参考文件

| 文件 | 内容 |
|---|---|
| `references/architecture.md` | 技术栈、目录地图、Rust 与前端模块职责、落盘数据、文档指南、已知坑 |
| `references/roadmap.md` | Wave 划分、能力分层、性能红线、插件路线图与优先级 |
| `references/node-protocol.md` | 节点台账字段、命令速查、四种操作的时机规则、验证清单、收工流程 |
