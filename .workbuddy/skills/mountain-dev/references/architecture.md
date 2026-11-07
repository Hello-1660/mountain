# Mountain 技术架构

## 项目一句话

Mountain 是 Windows 桌面启动器：常驻屏幕底部的**便捷栏（dock）** + 可全局快捷键唤出的
**全部应用库（library）**。当前 v1.3.0，正在向插件式架构演进。

## 技术栈

| 层 | 选型 |
|---|---|
| 桌面壳 | Tauri v2（`tauri.conf.json`，bundle target = nsis） |
| 后端 | Rust 2021，crate 名 `tauri_app_lib` |
| 前端 | React 19 + TypeScript 5.8 + Vite 7 |
| 构建 | `npm run build`（`tsc && vite build`）；`npm run tauri dev` 跑桌面端 |
| 关键依赖 | `tauri-plugin-opener/dialog/window-state/autostart/global-shortcut`、`ureq`(native-tls)、`sha2`、`semver`、`windows` crate |

两个 WebviewWindow（都在 `tauri.conf.json`）：

| label | 可见性 | 尺寸 | 承载组件 |
|---|---|---|---|
| `dock` | 可见（默认） | 400×136 | `features/dock/DockBar` |
| `library` | **`visible=false`** | 1058×736 | `features/library/LibraryView` |

> ⚠️ `library` 虽然隐藏，但 WebView 已加载、React 已挂载 —— 它的副作用（目录加载、
> 首次扫描）**会在启动时跑**。这是当前启动开销的主要来源。

## 目录地图

```
src-tauri/src/          Rust 后端（按职责拆分的模块）
src/
  App.tsx               按窗口 label 分发 dock / library
  main.tsx              入口 + 启动打点
  types.ts              前后端共享类型
  lib/                  与 UI 无关的工具层
  hooks/                跨 feature 的通用 hook
  components/           跨 feature 的通用 UI 组件
  features/dock/        便捷栏
  features/library/     「全部应用」窗口（组件 / hooks / styles 三分）
  styles/tokens.css     设计令牌（皮肤插件的公开契约面）
```

## Rust 模块职责

| 模块 | 职责 |
|---|---|
| `lib.rs` | **只做装配**：插件注册、托盘装配、命令注册（`generate_handler!`）、主循环 |
| `main.rs` | 入口，`windows_subsystem = "windows"` |
| `models.rs` | 全部 Serde DTO（`AppStore` / `ScannedApp` / `AppCatalogDto` / …） |
| `paths.rs` | `app_data_dir` 与各持久化文件路径 |
| `util.rs` | `now_unix_ms`、`read_json_file` / `write_json_file` |
| `platform.rs` | Windows 细节：子进程隐藏控制台、dock `WS_EX_NOACTIVATE`；非 Windows 给空实现 |
| `store.rs` | `store.json`：便捷栏 / 分组 / 别名 / UI 开关；变更广播 `store-updated` |
| `catalog.rs` | `catalog.json`：开始菜单扫描、手动增删、移除黑名单 |
| `usage.rs` | `usage.json`：最近使用 / 启动最多；变更广播 `usage-updated` |
| `icons.rs` | 图标提取（内联 C# `PrivateExtractIcons` + Shell 兜底）与 PNG 缓存 |
| `launcher.rs` | 启动外部程序（CreateProcess → ShellExecute 回退以支持 UAC 提权） |
| `files.rs` | 文件元数据（详情面板） |
| `picker.rs` | 文件选择对话框 |
| `updater.rs` | GitHub Release 检查 / 下载 / 静默覆盖安装 |
| `windows.rs` | 便捷栏宽度自适应、库窗口显示 |
| `tray.rs` | 托盘图标与右键菜单 |
| `timing.rs` | 启动耗时分段打点（W0 引入，插件化的回归基线） |
| `plugins/` | **未创建（W1）**：manifest / dirs / registry / scan / skin / process / commands |

## 前端分层

| 目录 | 作用 |
|---|---|
| `lib/api.ts` | **后端命令的唯一调用入口**，组件里不散落 `invoke("xxx")` 字符串（25 个命令） |
| `lib/format.ts` | `formatBytes` / `formatScannedAt` / `fallbackNameFromPath` / `debounce` |
| `lib/appIconSrc.ts` | 绝对路径 → WebView 可加载的 asset URL |
| `hooks/` | `useDebouncedSave` · `useDismissable`（点外部/Esc 关闭）· `useDragSort` |
| `components/` | `BrandMark` · `CachedAppIcon` · `Toaster` · `icons` |
| `features/dock/` | `DockBar.tsx` + `dock.css` |
| `features/library/hooks/` | `useLibraryData`（数据层）· `useLibraryActions`（动作层）· `useLibraryDerived`（派生）· `useLibraryUi`（界面态）· `useLibraryKeyboard` · `useSettings` · `useFileDetail` · `useScopeSync` |
| `features/library/components/` | `LibraryHeader` `SearchField` `SettingsPopover` `GroupRail` `RecentStrip` `AppStage` `AppCard` `AppRow` `Inspector` `RowContextMenu` `LibraryModals` `Sortable` |
| `features/library/styles/` | `library.css` 为 `@import` 入口，下分 base/header/controls/rail/stage/inspector/popover/overlays |

数据加载与状态变更的边界：**hooks 管状态与逻辑，components 只渲染**。

## 落盘数据（`{app_data_dir}/`）

| 文件 | 内容 |
|---|---|
| `store.json` | 便捷栏、分组、别名、UI 显示开关 |
| `catalog.json` | 扫描到的应用目录 + `removed` 黑名单 |
| `usage.json` | 启动次数与最近使用时间 |
| `window-state.json` | 窗口位置尺寸（tauri-plugin-window-state） |
| `icons/` | 提取出的应用图标缓存（`{sha256}.v2.png`） |
| `plugins/` · `plugins.json` | **W1 新增**：插件目录与启用状态 |

## 文档指南

| 文档 | 路径 | 何时读 |
|---|---|---|
| 项目简介 + 签名入口 | `README.md` | 首次接手 |
| 代码签名政策 | `CODE-SIGNING-POLICY.md` | 涉及发布 / 签名 / 安装包 |
| **插件架构（唯一权威）** | `PLUGIN-ARCHITECTURE.md` | 任何插件相关工作 |
| **节点台账** | `.workbuddy/memory/PROGRESS.md` | 每次开工前、收工后 |
| 每日工作日志 | `.workbuddy/memory/YYYY-MM-DD.md` | 追溯历史决策 |
| 长期项目约定 | `.workbuddy/memory/MEMORY.md` | 约定 / 偏好 |

## 已知不变量与坑

1. `tauri::Plugin` 不存在 —— 正确路径是 **`tauri::plugin::Plugin`**
2. `get_webview_window()` / `path()` 需要 `use tauri::Manager`
3. `setup()` 回调里 `app` 是 `&mut App`，传给期望 `&AppHandle` 的函数要用 **`app.handle()`**
4. IPC 命令名必须与前端 `lib/api.ts` 完全一致（如 `show_library_window` 既是命令也被托盘直接调用）
5. `tsconfig.json` 开了 `noUnusedLocals` / `noUnusedParameters` —— 拆分后残留未用导入会直接编译失败
6. 启动耗时：Rust 阶段 `atMs` 以**进程起点**为原点，前端阶段以 **WebView 导航起点**为原点，
   **跨端只能比 `durMs`，不能相减**
7. 图标提取现状是**每个应用各起一个子进程**，首次安装时是启动最大头（W2-5 要改成批处理）
8. 皮肤的可覆写面 = `styles/tokens.css` 中 `:root` 的约 60 个 `--*` 变量
9. `library` 窗口有 `--ui-scale` 缩放（根元素 zoom 1.15），右键菜单定位需除以缩放系数
