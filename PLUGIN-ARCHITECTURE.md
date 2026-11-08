# Mountain 插件式架构

> 状态：**全部完成**（W0~W5 + PL 系列）。IPC 面 25 → 38。
> 示例插件见 `examples/plugins/`；其中 5 个已作为内置插件随应用发布。

设置面板提供完整插件管理（列出 / 安装 / 卸载 / 启停 / 自定义设置）。
插件通过 `manifest.settings` 声明可编辑项，宿主把当前值注入 L1 插件的
`SearchContext.settings`；详见 `examples/plugins/README.md`。

## 内置插件清单（`src/plugins/builtin/`）

| 插件 | 能力 | 触发方式 |
|---|---|---|
| `app-search` | 应用搜索（名称/别名/路径） | 任意关键词 |
| `calculator` | 表达式求值、温度换算、金额格式化 | `= 12*3+8` / `37C` / `100USD` |
| `web-search` | 网页搜索、URL 直达 | `g xxx` / `bd xxx` / `bing xxx` / `bilibili.com` |
| `easter-egg` | 彩蛋图 | 完全匹配名单中的名字 |
| `system-commands` | 锁屏/睡眠/关机/重启/清空回收站 | 精确输入「锁屏」「关机」等 |

示例皮肤（`examples/plugins/`）：`aurora-skin`（极光配色）、
`liquid-glass`（液态玻璃：透明清透 + 镜面高光）、
`frosted-glass`（毛玻璃：均匀雾面、无镜面高光）。
后两者是两个独立皮肤插件，在设置面板一键切换 —— 纯 CSS 皮肤不自带状态开关，
皮肤列表本身就是切换 UI，这样契约最干净。
> 本文档是插件改造的唯一权威说明，实施以本文为准。

---

## 0. 前提：两类插件不要混淆

| | Tauri 构建期插件 | 应用运行期插件（本文目标） |
|---|---|---|
| 形态 | Rust crate，实现 `tauri::plugin::Plugin` | 目录 + `manifest.json` |
| 分发 | 编译进二进制 | 拷贝到 plugins 目录即用 |
| 典型 | `opener` / `dialog` / `autostart`（现有依赖） | 皮肤 / 搜索 / 扫描 |

**明确不做**：Rust 原生 dylib 插件。Windows ABI 不稳定、与 rustc 版本强耦合、
加载未签名 DLL 与 `CODE-SIGNING-POLICY.md` 冲突，收益不抵成本。

## 1. 能力分层

| 层 | 能做 | 加载方式 | 归属 |
|---|---|---|---|
| **L0 声明式** | 皮肤变量覆盖、glob 扫描源 | Rust 读文件，零代码执行 | 皮肤 / 扫描 |
| **L1 前端模块** | 自定义匹配、排序、渲染、动作 | 动态 `import()` | 搜索 / 皮肤动态 UI |
| **L2 外部进程** | 注册表、COM、Everything 等专用索引 | spawn + stdin/stdout JSON-RPC | 扫描 / 搜索 |

L2 必须声明 `permissions` 并**首次启用弹窗授权**。皮肤**永远走 L0**，不接受进程、不给 JS 执行权限。

## 2. 插件包格式

```
{app_data_dir}/plugins/
  mountain-skin-aurora/
    manifest.json
    skin.css          # L0
    preview.png
  everything-search/
    manifest.json
    index.mjs         # L1
    provider.ps1      # L2（可选）
```

### manifest.json（schemaVersion 1，三类共用）

```jsonc
{
  "schemaVersion": 1,
  "id": "com.example.everything-search",
  "name": "Everything 全局搜索",
  "version": "1.0.0",
  "author": "...",
  "kinds": ["search"],                  // skin | search | scan，可多选

  "contributes": {
    "skin":   { "css": "skin.css", "preview": "preview.png", "scopes": ["library", "dock"] },
    "search": { "id": "everything", "title": "Everything", "minLength": 2, "debounceMs": 120 },
    "scan":   { "sources": [
      { "id": "steam", "title": "Steam 游戏", "mode": "glob",
        "roots": ["%ProgramFiles(x86)%/Steam/steamapps/common/*"],
        "match": ["*.exe"], "exclude": ["*unins*"], "dedupeBy": "target" }
    ] }
  },

  "entry":   { "frontend": "index.mjs" },
  "process": { "command": "powershell", "args": ["-NoProfile", "-File", "provider.ps1"],
               "protocol": "jsonrpc-stdio", "timeoutMs": 8000 },

  "permissions": ["fs:read", "process:spawn"],
  "engines": { "mountain": ">=1.4.0" }
}
```

## 3. 三类扩展点契约

### 3.1 皮肤 —— `src-tauri/src/plugins/skin.rs`

```rust
struct SkinDto { id: String, name: String, css_text: String, preview_url: Option<String>, scopes: Vec<String> }
```

- Rust 读 CSS → 静态校验 → IPC `list_skins` / `read_skin_css` 下发
- 前端注入 `<style data-skin="id">`；优先级：**内置 Soft Aurora < 插件皮肤**，同名变量后者覆盖
- 校验红线：禁止远程 `@import`、`javascript:`、`expression()`；其余放行
  （CSS 不做运行时沙箱，靠静态校验 + 用户手动安装兜底）
- **公开契约面** = `src/styles/tokens.css` 的 `:root` 变量，分三组：
  - 基础：`--bg-*` / `--text-*` / `--accent*` / `--r-*` / `--s*` / `--sh-*`；
    其中 `--bg-pop` 是**所有浮层的统一底色**（搜索域下拉、右键菜单、
    toast、模态、设置浮层），默认深色；浅色皮肤改这一处即可全部适配
  - **窗口背景**：`--bg-void`（整窗底色）+ `--ambient-1/2/3`（三团光斑）、
    `--ambient-sheen` / `--ambient-sheen-soft`（扫光）、
    `--ambient-grain`（颗粒强度）、`--ambient-vignette` /
    `--ambient-vignette-top`（暗角）、`--ambient-logo`（水印色）、
    `--ambient-blob-blur`
  - **自绘标题栏**：`--titlebar-h` / `--titlebar-bg` / `--titlebar-fg` /
    `--titlebar-fg-hover` / `--titlebar-hover-bg` / `--titlebar-close-hover` /
    `--titlebar-border`

  只改 `--bg-void` 得到的是纯色底；要换"整套气氛"就把它和 `--ambient-*` 一起改。

  窗口本身设了 `transparent: true`（与 dock 一致）。因此把 `--bg-void` 设成
  **带 alpha 的 rgba** 就能透出桌面壁纸；再配 `--window-frost`（默认 `none`）
  与 `--window-frost-tint` 即可得到"透出桌面但看不清"的磨砂玻璃。
  默认皮肤仍用不透明 `--bg-void`，所以不开磨砂时观感与改造前一致。

  OS 级磨砂是**可选能力**，由 `--window-frost-os` 显式控制：
  `none`（默认）/ `acrylic` / `mica`。宿主用 `set_window_backdrop` 调
  `DWMWA_SYSTEMBACKDROP_TYPE`，**只对 library 生效，dock 保持纯透明**。
  皮肤是纯 CSS 不能调 IPC，由 `useActiveSkin` 读这个声明再翻译成 IPC。

  为什么不默认开：DWM 亚克力由系统合成器提供，**没有强度参数、一开就偏重**，
  与 CSS 层叠加容易糊过头。默认只用可精细调节的 CSS 轻磨砂；确实需要
  "连窗口背后的桌面一起模糊"时才显式写 `acrylic`。
  Windows 11 22H2 以下不支持时静默降级，CSS 磨砂仍然有效。

  **首帧**：固定配置 `active-skin.json` 记录皮肤 CSS 相对路径（切换时由
  `save_store` 改写）；宿主插件 `skin_boot.rs` 在每个 WebView 创建时读它并
  直接注入 `<style>`，找不到则回退默认路径。`index.html` 内联脚本与
  localStorage 仅作二次回退。
  两个窗口默认隐藏，前端皮肤注入完成后发 `frontend_ready` 才由后端 show
  （带 1.5s 兜底）。详见示例 README。

  **颜色混合**：`--window-frost` 接受完整滤镜链（`saturate` / `hue-rotate` /
  `sepia` / `brightness` / `contrast` / `grayscale`），这是唯一能与窗口背后
  像素发生色彩运算的 CSS 机制；另有 `--window-frost-tint` +
  `--window-frost-tint-blend`（`mix-blend-mode`）与 `--window-blend-mode`
  （`background-blend-mode`）负责 DOM 内部各层混合。注意 CSS blend mode
  **不跨窗口边界**，不与桌面壁纸做运算。
- 变量表达不了的材质（`backdrop-filter` / `inset` 高光 / 圆角阴影）允许写成
  限定在 `.lib-*` / `.dock-*` 的规则；**裸元素选择器（html / body / *）一律拒绝**
- 性能纪律：皮肤**不得新增玻璃层数**。应用本身已在四个面板各有一层
  `backdrop-filter`，卡片/列表项这类高频元素只能用半透明 + 高光，不能加 blur
- 插件挂到 `document.body` 的浮层必须**自带关键样式**（定位/层级/遮罩），
  不能假设宿主 CSS 的 stacking context 一定生效

### 3.2 搜索 —— `src/plugins/types.ts`

```ts
interface SearchPlugin {
  id: string;
  title: string;
  /** 返回空数组 = 本次不接管 */
  search(q: string, ctx: SearchContext): Promise<SearchResult[]>;
  render?(r: SearchResult): ReactNode;
  activate?(r: SearchResult): void;
}

interface SearchResult {
  id: string; title: string; subtitle?: string;
  iconPath?: string; kind: string; score?: number;
  /** 携带动作 —— "搜索即命令"，计算器/网页/系统命令都落在这个扩展点上 */
  action?: { type: "launch" | "openUrl" | "custom"; /* … */ };
}

interface SearchContext {
  signal: AbortSignal;   // 用于取消过长任务
  limit: number;         // 单次最多条数
  host: {                // 宿主上下文：内置应用搜索用，其它插件可忽略
    apps: ScannedApp[];  // 当前搜索域内的应用
    scopeId: string;
    aliases: Record<string, string>;
  };
}
```

前端模块分工（`src/plugins/`）：

| 文件 | 职责 |
|---|---|
| `types.ts` | 上述契约 + `SkinPlugin` / `LoadedPlugin` |
| `registry.ts` | 内置插件注册表（内置与外部对调用方同构） |
| `loader.ts` | 外部插件懒加载 + 失败隔离 |
| `execute.ts` | `SearchAction` 执行器 —— 插件只产出动作，不直接调后端 |
| `usePlugins.ts` | 插件元数据 + `plugins-changed` 订阅 |

- 内置 `builtin-app-search` 迁移自 `useLibraryDerived.filtered`
  （现逻辑：name / alias / path 三段 `includes`）
- 合并：并行 `Promise.allSettled`，单插件 **3s 熔断**；插件结果**独立分区 + 插件名标签**
- 插件抛错只禁用本次；连续失败 N 次自动停用并提示

### 3.3 扫描 —— `src-tauri/src/plugins/scan.rs`

```rust
pub trait ScanSource: Send + Sync {
    fn id(&self) -> &str;
    fn scan(&self, ctx: &ScanContext) -> Result<Vec<ScannedApp>, String>;
}
```

三种实现：

| 实现 | 来源 |
|---|---|
| `StartMenuSource` | 已迁移（W2-1），原 `catalog.rs` 内的实现已移除 |
| `GlobSource` | L0，读 manifest 的 `roots` / `match` / `exclude` |
| `ProcessSource` | L2，stdin `{"method":"scan"}` → stdout `{"apps":[...]}` |

`ScanOrchestrator`：并发跑启用源 → 合并 → 去重（path + target）→ 应用 `removed` 黑名单
→ 图标提取 → 写 `catalog.json`。现有 `refresh_catalog_blocking` 改为调用它。

## 4. 文件级改动清单

**Rust 新增** `src-tauri/src/plugins/`
`mod`（装配 + 生命周期）· `manifest`（校验）· `dirs` · `registry` ·
`scan` · `skin` · `process`（子进程客户端）· `commands`（IPC）

**Rust 修改**
- `catalog.rs`：去掉硬编码 PowerShell，改调 `ScanOrchestrator`
- `models.rs`：新增 `PluginDto` / `ScanSourceDto` / `SkinDto`
- `lib.rs`：注册 `list_plugins` / `set_plugin_enabled` / `scan_now` / `list_skins` / `read_skin_css`（IPC 面 23 → 28）

**前端新增** `src/plugins/`
`types.ts` · `registry.ts` · `loader.ts`（manifest 拉取 + 动态 import + 失败隔离）·
`usePlugins.ts` · `builtin/appSearch.ts` · `builtin/auroraSkin.ts`
**前端新增** `features/library/hooks/useSearch.ts`（聚合内置 + 插件结果）

**前端修改**
`useLibraryDerived`（改消费 useSearch）· `AppStage`（插件结果分区）·
`SettingsPopover`（新增「插件 / 皮肤」页签）

**新增数据** `plugins.json`（启用状态 + 授权记录），与 `store.json` 同目录

## 5. 生命周期与安全

- `discover`（扫目录 → 解析 → 校验 engines/permissions）→ `load` → `activate`
- 文件监听 → 变更发 `plugins-changed` 事件，前端热刷新
- **安全红线**：不做在线市场 / 远程安装；L2 参数用数组传参禁用 `cmd /c` 拼接；
  进程超时 8s、输出上限 5MB、条目上限 5000；单插件崩溃隔离，不拖垮主流程

## 6. 性能红线（必须守住）

1. plugins discover 放 `tauri::async_runtime::spawn`，**绝不进 `setup()` 同步路径**
2. 扫描源**并发**执行 + 单源 `timeoutMs` 超时即跳过；
   **L2 进程类扫描源默认不在启动时自动跑**，只在用户点「立即扫描」时触发
3. 前端插件模块**懒加载**（首次输入 / 首次渲染），启动只加载 manifest 元数据
4. 图标提取不进启动关键路径；W2 顺带把「N 次 PowerShell」改成**批量单次进程**

> 现状瓶颈（与插件无关）：`library` 窗口虽 `visible=false` 但 React 已挂载，
> catalog 为空时会跑全量 PowerShell 扫描 + **每个应用各起 1 个 PowerShell 提图标**。
> 这是当前启动的真正大头，W2 的批处理改造能把它从几十秒压到秒级。

## 6.5 启动基线

每个 Wave 结束都用 `npm run tauri dev` 复查这张表，作为"启动未劣化"的证据。

**W4 完成后（2026-11-08，热启动，插件目录为空）**

| 阶段 | 数值 | 说明 |
|---|---|---|
| `process.start` | @ 0.0ms | 进程起点 |
| `app.ready` | @ 447.9ms | Tauri 初始化 + 两个窗口创建 |
| `plugins.discover` | **0.5ms** | 插件发现（空目录） |
| `library:fe.module-eval` | @ 573.1ms | 以 WebView 导航起点为原点 |
| `dock:fe.module-eval` | @ 646.7ms | 同上 |
| `dock:fe.first-frame` | 2.9ms | 首帧渲染 |
| `dock:fe.dock.ready` | 15.7 ~ 27.7ms | **用户感知的启动终点** |
| `store.load` | 0.3ms（首次 8.3ms） | 读 `store.json` |
| `catalog.load` | 1.1ms（首次 13.9ms） | 读 `catalog.json` |
| `library:fe.catalog.ready` | 106.1ms | 库窗口目录就绪（含首屏） |

**与 W1 基线的对比只作参考，不能直接相减**：W1 那次 `dock:fe.module-eval` 是 4571ms，
本次 646.7ms —— 差 7 倍，原因是前者为 WebView2 冷启动 + 首次 bundle 解析，
后者已有缓存。**要比较启动是否劣化，必须保证冷/热条件一致。**

**四个读数前提：**

1. 插件系统的开销可忽略：`plugins.discover` 0.5ms，即使 W2~W4 加入了扫描源、皮肤、
   搜索三套代码，也没有进入启动关键路径。
2. **本次是"热启动"**：表中没有 `catalog.scan` / `catalog.icons`，说明命中目录缓存。
   首次安装（冷启动）会额外包含全量扫描 + 一次批量图标提取，两种基线**不可混谈**。
3. **同名阶段重复是 dev 现象**：`store.load` 出现 8 次、`catalog.load` 2 次 ——
   两个 WebView × React StrictMode 双调 effect（`useActiveSkin` 又各多读一次 store）。
   生产构建不会双调。
4. 前端阶段带 `<窗口label>:` 前缀；Rust 与前端 `atMs` 原点不同，**跨端只能比 `durMs`**。

## 7. 实施 Wave

| Wave | 内容 | 验收口径 |
|---|---|---|
| **W0** | 启动耗时插桩：`timing.rs` 分段打点 + `startup_report` / `mark_timing` IPC + `startup-timing` 事件 | `cargo check` + `build` 通过；能拿到真实基线数字；零业务改动 |
| **W1** | 契约与骨架：Rust `plugins/` 全套 + 前端 types/registry/loader；**不迁内置能力** | 空 plugins 目录启动零回归；耗时对比 W0 基线无劣化 |
| **W2** | 扫描插件化：三实现 + orchestrator；`catalog.rs` 改造；设置面板扫描源开关 | 开始菜单扫描结果**条目数、去重规则完全一致**；图标批处理优化生效 |
| **W3** | 搜索插件化：内置 appSearch 迁移 + useSearch 聚合 + AppStage 分区 | 现有搜索（name/alias/path）行为 100% 一致 |
| **W4** | 皮肤插件化：CSS 读取/校验/注入 + 皮肤选择与预览 | 内置皮肤还原度一致；示例皮肤插件可切换并持久化 |

每 Wave 结束跑 `cargo check` + `npm run build` + 启动耗时对比，单独一个 commit 便于回滚。

## 8. 插件路线图

> 核心洞察：现有「彩蛋」（搜名字弹图）与 `aliasOf` 别名本质就是插件，
> 改造成本近乎为零，是最合适的**样板插件**。
> 把 `SearchPlugin` 契约设计成能携带 `action`（**搜索即命令**），
> 计算器 / 网页 / 系统命令就能全落在同一个扩展点上。

### P0 —— 纯 L1、零新 IPC、立刻见效

| 插件 | 触发示例 |
|---|---|
| 网页 / URL 直达 | `g rust tauri`、直接输 `bilibili.com` |
| 计算器 + 单位换算 | `= 12*3+8`、`100USD`、`37C` |
| 系统命令 | 锁屏 / 休眠 / 关机 / 重启 / 清回收站 / 打开设置页 |
| 彩蛋（内置迁移） | 搜名字弹图 —— 零成本验证契约 |

### P1 —— 声明式 L0

| 插件 | 说明 |
|---|---|
| Steam / Epic / Xbox 游戏扫描 | 游戏几乎不在开始菜单，真实缺口；几行 glob 即可 |
| 亮色 / 高对比皮肤 | 现为 `color-scheme: dark` 单主题，亮色是高频诉求 |

### P2 —— 需 L2 或新 IPC

| 插件 | 说明 |
|---|---|
| UWP / Microsoft Store 应用扫描 | 现代应用目前扫不到，是真缺口；需 `Get-AppxPackage` |
| Everything 全盘文件搜索 | 让启动台搜文件而不只是应用 |
| 浏览器 PWA 扫描 | 已安装 PWA 也是"应用" |

### P3 —— 重，缓做
剪贴板历史、进程管理、工作流脚本。

### 明确不做
- 皮肤插件给 JS 执行权限（会让"换个皮肤"也要授权，权限模型崩塌）
- 在线插件市场（供应链风险 + 签名体系成本）
- 需要 UAC / 杀进程的高危插件（与 `CODE-SIGNING-POLICY.md` 冲突）

### 落地顺序
W1 骨架完成后**先写「计算器」这一个插件**：纯 L1、逻辑简单，
能最快暴露契约问题（结果合并、分区渲染、超时熔断、错误处理）。
它跑通了，P0 其余三个就是复制粘贴。
