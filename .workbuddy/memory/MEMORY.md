# Mountain 长期项目约定

## 维护入口

- 项目 Skill：`.workbuddy/skills/mountain-dev/` —— 继续开发前先加载它
- 架构权威文档：`PLUGIN-ARCHITECTURE.md`（插件架构、契约、红线、Wave）
- **节点台账：`.workbuddy/memory/PROGRESS.md` —— 项目进度的唯一事实来源**

## 开工纪律（血泪教训，2026-11-08）

- **每次开工第一件事：`git log --oneline -5` + `git status`**，确认 HEAD 与工作区没被
  别的会话动过。曾因没对齐 HEAD，把另一会话已完成的 W2-1 覆盖重做（已 revert 恢复）。
- **提交前再确认一次 HEAD 未变**；若出现陌生提交，先 `git show` 读完再决定。
- **禁止在未读他人提交的情况下 `git add -A` 一把梭。**

## 节点机制

- 维护脚本：`python .workbuddy/skills/mountain-dev/scripts/node.py list|next|show|add|set|done|block`
- ID：`W{n}-{seq}`（架构改造）/ `PL-{seq}`（插件实现）；状态 pending/in_progress/done/blocked
- **标 done 的前置条件：验证证据齐备**（cargo check / cargo test --lib / tsc / npm run build
  + 启动基线对比）；只完成一部分就保持 in_progress，被外部卡住用 block
- 新建节点必须同时给出验收口径

## 代码约定

- 后端按职责拆模块，`lib.rs` 只做装配与命令注册
- 前端 IPC 调用统一收口在 `src/lib/api.ts`，组件里不出现裸 `invoke("...")`
- 前端状态与逻辑放 hooks，components 只渲染
- 每个 Wave 单独一个 commit，便于回滚

## 已知坑

- `tauri::Plugin` 不存在，正确路径是 `tauri::plugin::Plugin`
- `get_webview_window()` / `path()` 需要 `use tauri::Manager`
- `setup()` 里 `app` 是 `&mut App`，传给期望 `&AppHandle` 的函数用 `app.handle()`
- tsconfig 开了 `noUnusedLocals` / `noUnusedParameters`
- 启动耗时：Rust `atMs` 以进程起点为原点，前端以 WebView 导航起点为原点，跨端只比 `durMs`
- `library` 窗口 `visible=false` 但 React 已挂载，其副作用在启动时就会跑
