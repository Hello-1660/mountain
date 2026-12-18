# Mountain 项目索引（AI 阅读版）

> 这个文件是给 AI / 新接手的人快速建立上下文用的。先看这里，再按“深入阅读顺序”打开源码。
> 产品需求基线见 `REQUIREMENTS.md`；WinApp CLI 用法见 `src/Mountain/AGENTS.md`。

## 1. 一句话定位

Mountain 是 Windows 11 桌面启动台：一个常驻桌面底层、不遮挡应用的 Dock + 一个可热键唤起的启动台窗口（搜索/分组/图标/别名/右键菜单），数据全部本地 JSON 持久化，WinUI 3 / .NET 10 单项目 MSIX 打包。

## 2. 技术栈与硬约束

| 项 | 值 |
|---|---|
| UI | WinUI 3（Windows App SDK 2.7.x）+ XAML + CommunityToolkit.Mvvm |
| 目标框架 | `net10.0-windows10.0.26100.0`；最低系统 `10.0.22000.0`（Win11 21H2+） |
| 打包 | 双模式：① MSIX 单项目（`winapp package`，devcert 自签）；② 未打包 exe 安装器 `installer/Mountain.iss`（Inno Setup，per-user，装到 `%LOCALAPPDATA%\Programs\Mountain`，输出 `dist/Mountain-Setup-2.0.1-x64.exe`） |
| 托盘 | `H.NotifyIcon.WinUI` 2.4.1，`TaskbarIcon` 放在 `DockWindow.xaml` 里 |
| DPI | 当前机器 150% 缩放；**AppWindow.Resize/Move/Position 与 DisplayArea.WorkArea 用物理像素，XAML DIP 要乘 `GetDpiForWindow/96`** |
| 数据目录 | `AppEnvironment.LocalDataDirectory`：MSIX→`ApplicationData.Current.LocalFolder`(LocalState)；未打包 exe→`%LOCALAPPDATA%\Mountain`。两者共用 StoreService。 |
| 测试 | 源码中无持久化单元测试；本次修复用 `.workbuddy/verify/Run-Verification.ps1`（独立 harness，不入库）+ `winapp ui` 实测 |

## 3. 目录地图

```
mountain/
├── REQUIREMENTS.md          产品需求基线（P0-P4、裁剪项）
├── AI_INDEX.md              本文件
├── dist/                    打包产物（gitignore；Mountain_*.msix + Mountain-Setup-*.exe + devcert.* + publish-unpackaged/）
├── installer/Mountain.iss   Inno Setup 单文件安装器脚本（未打包自包含 publish 输出 → Setup exe）
└── src/Mountain/
    ├── App.xaml / .cs       应用入口、静态服务、全局事件、启动台按需创建/隐藏复用/几何持久化
    ├── MainWindow.xaml/.cs  启动台窗口壳（TitleBar + RootFrame）
    ├── MainPage.xaml/.cs    启动台主 UI（搜索、分组导航、GridView、右键菜单、对话框）
    ├── DockWindow.xaml/.cs  Dock 窗口（16px 圆角玻璃条 / 时钟小组件 / 托盘 / 拖拽 / 启动逻辑）
    ├── DockAcrylicBackdrop.cs Dock 专用 SystemBackdrop：强制 IsInputActive 的真实 DWM 亚克力（挂在 SystemBackdropElement 上）
    ├── SettingsDialog.xaml/.cs Win11 Fluent 设置页（外观 / 启动与 Dock / 应用管理）
    ├── Controls/AppIconView 图标显示控件（真图标 / 字形回退 / 失效角标 / Dock 模式）
    ├── Models/              运行时实体：AppEntry / AppGroup / AppEntryKind / UsageRecord
    ├── Data/PersistedModels JSON DTO：StoreFile / CatalogFile / UiSettingsDto / ScannedAppDto 等
    ├── Data/SampleData.cs   无 catalog 时的示例数据
    ├── Services/            全部后端服务（见下表）；AppEnvironment=打包探测+数据目录，StartupController=开机自启（打包 StartupTask/未打包 HKCU Run）
    ├── Interop/             Win32 P/Invoke：NativeMethods / ShellLink / AppActivation
    ├── ViewModels/          MainViewModel（启动台）、DockViewModel（Dock）
    ├── Assets/              应用与 MSIX 图标（AppIcon.ico 等）
    └── Package.appxmanifest 包身份、startupTask、能力声明
```

注意：`ViewModels/MainPageViewModel.cs` 目前**未被任何 UI 引用**，是遗留占位文件，不必优先读。

## 4. 深入阅读顺序

1. `App.xaml.cs` — 启动流程、窗口管理、全局事件、主题分发。
2. `Services/AppServices.cs` — 服务容器，看有哪些后端能力。
3. `Services/CatalogService.cs` + `CatalogIdentity.cs` + `CatalogReferenceMigrator.cs` — 应用源扫描、身份去重、黑名单/恢复、旧引用迁移。
4. `MainPage.xaml.cs` + `ViewModels/MainViewModel.cs` — 启动台主交互；已移除应用与设置页在 `SettingsDialog.xaml/.cs`。
5. `DockWindow.xaml.cs` + `ViewModels/DockViewModel.cs` — Dock 常驻、透明/纯色外观、时钟小组件、拖拽/置底、磁贴。
6. `Services/StoreService.cs` + `Data/PersistedModels.cs` — 持久化 schema 与读写。
7. `Services/IconService.cs` + `IconSourceSpec.cs` + `Interop/ShellLink.cs` — 图标来源/索引/缓存与快捷方式解析。
8. `Services/CatalogCachePolicy.cs` + `App.xaml.cs` / `AppServices.cs` / `DirectoryWatcherService.cs` — 缓存失效、看门狗、watcher、扫描合并。
9. `App.xaml`/`DockWindow.xaml` 的资源字典 — 主题、hover、字体。
10. `Package.appxmanifest` / `Mountain.csproj` / `AGENTS.md` — 打包与工具链。

## 5. 关键类型速查

| 文件 | 类型 | 职责 |
|---|---|---|
| `App.xaml.cs` | `App` | 静态 `Services` / `Window?` / `Dock`；`CatalogChanged` / `StoreChanged` / `NotifyCatalogChanged()`；启动扫描、watcher、20s 看门狗；`ShowLibrary`（首次按需 new MainWindow + `RestoreLauncherGeometry`，之后显示复用的窗口）/ `CloseLibrary`（隐藏复用）/ `ToggleLibrary` / `ExitApp`；启动台窗口大小+位置保存（`OnLauncherWindowClosing` / `Closed` / 400ms 防抖） |
| `Services/StoreService.cs` | `StoreService` | `store.json` / `catalog.json` / `usage.json` 原子读写；`Changed` 事件；分组 CRUD；启动记录 |
| `Services/CatalogService.cs` | `CatalogService` | 候选优先的全量扫描；`Refresh()` / `IsStale(maxAge)`；`Remove(id)` / `GetRemovedApps()` / `Restore(id)` / `AddManual(path)`；黑名单/墓碑迁移与 store 引用迁移；内部 `_gate` 锁 |
| `Services/CatalogIdentity.cs` | `CatalogIdentity` | 规范化目标路径（环境变量/引号/短名/符号链接）、AUMID 判定、去重键、图标 token+时间戳、墓碑 DTO 复制 |
| `Services/CatalogReferenceMigrator.cs` | `CatalogReferenceIndex` / `CatalogReferenceMigrator` | 旧 exe id / `.lnk` 路径 / AUMID → 当前规范 id 索引；迁移 Dock / Groups / Aliases / AppOrder |
| `Services/CatalogCachePolicy.cs` | `CatalogCachePolicy` | 缓存过期策略：`ScannedAt`/版本/快捷方式/exe/图标 mtime；20s 轮询、5min 最大缓存时长 |
| `Services/DirectoryWatcherService.cs` | `DirectoryWatcherService` | 监听用户/公共开始菜单与桌面的 `*.lnk`；800ms 防抖；`Error`（缓冲溢出）也触发重扫；64KB 缓冲 |
| `Services/IconService.cs` | `IconService` | `EnsureIconAsync` / `GetCachedPath` / `PruneUnused` / `ClearCache`；`SHDefExtractIconW` + `SHGetFileInfo`；v3 缓存键含 `path,index` 与文件 mtime/长度 |
| `Services/IconSourceSpec.cs` | `IconSourceSpec` | 图标 token 契约 `path,index`（负索引=资源 ID）；兼容旧纯路径；解析快捷方式 `IconLocation` |
| `Services/LaunchService.cs` | `LaunchService` | 按 Kind 走 Packaged / Win32 / ShellExecute 三条启动路径，成功后写使用记录 |
| `Services/HotkeyService.cs` | `HotkeyService` | 后台线程 RegisterHotKey(Alt+Shift+M)，持续 PeekMessage 消息循环 |
| `Services/DockLayoutService.cs` | `DockLayoutService` | Dock 永久置底（HWND_BOTTOM）+ 每秒重压；跳过任务栏/不抢焦点 |
| `Services/ThemeService.cs` | `ThemeService` | 广播 `ElementTheme`；运行期**不改** `Application.RequestedTheme`（WinUI 3 会挂起） |
| `Services/AppServices.cs` | `AppServices` | 容器；`ScanAsync()` 合并扫描（不重叠，期间请求追加一次）；图标缓存清理 |
| `ViewModels/MainViewModel.cs` | `MainViewModel` | 应用列表、搜索/分组过滤、持久化别名、固定 Dock、从启动台移除应用、目录变化时重载分组/导航（主题在 `App.ApplyTheme` + `SettingsDialog`） |
| `ViewModels/DockViewModel.cs` | `DockViewModel` | 固定项列表（按规范 Id/AUMID/Path 匹配目录并去重）、图标大小/间距、背景材质（Acrylic/Solid）与时钟显示、外观持久化、启动/打开启动台事件 |
| `Controls/AppIconView.xaml.cs` | `AppIconView` | 真图标/字形回退/失效角标；`DockStyle` 决定 Dock 磁贴样式 |
| `SettingsDialog.xaml/.cs` | `SettingsDialog` | ContentDialog 内的 Win11 风格设置页：外观（主题卡片，持久化）、启动与 Dock（启动方式/Dock 大小间距/背景材质/时钟小组件/开机自启）、应用管理（手动添加/立即刷新/内联已移除应用恢复）；`ShowAsync(XamlRoot)` 静态入口 + `_isOpen` 重入保护 |

## 6. 关键数据流

### 6.1 启动

```
App.OnLaunched
  ├─ Services = new AppServices()  (Store.Changed -> DispatcherQueue -> StoreChanged)
  ├─ 不预创建 MainWindow（启动只显示 Dock；首次 ShowLibrary 时才 new MainWindow）
  ├─ Dock = new DockWindow() → ShowDock()（永久置底）
  ├─ HotkeyService.Start()（Alt+Shift+M）
  ├─ ScanAndNotifyAsync() → AppServices.ScanAsync()（合并/排队）→ CatalogService.Refresh()
  │     → 迁移旧 store 引用 → SaveStore → SaveCatalog(v3) → PruneIconCache → CatalogChanged
  ├─ Services.Watcher.Changed → ScanAndNotifyAsync()
  └─ 20s 看门狗：Catalog.IsStale(MaxCacheAge) 为真时 ScanAndNotifyAsync()
```

用户点 Dock 启动台按钮 / 托盘 / 热键 → `ShowLibrary()`：`Window is null` 时 `CreateLauncherWindow()`（new MainWindow → `RestoreLauncherGeometry` 恢复 `launcherWidth/Height + launcherX/Y` 并夹紧工作区 → 订阅 `AppWindow.Changed/Closing`、`Window.Closed` → 按 `_appliedTheme` 给新根元素补设 `RequestedTheme`）→ `appWindow.Show(); Window.Activate()`。
**隐藏复用（2.0.1 起）**：标题栏 X / Alt+F4 / 热键再按 / `CloseLibrary()` → `Window.Close()` → `Closing` 里先 `SaveLauncherGeometry` 落盘，再 `args.Cancel = true; sender.Hide()`（不销毁 Window）；下次 `ShowLibrary` 直接 `appWindow.Show(); Window.Activate()`。这样避开 Windows App SDK 2.7.2 / WinUI 3 关窗重建时 XamlRoot/视觉树泄漏（microsoft-ui-xaml#12833）导致的每次约 +15–20 MB；只有 App 退出（`_exiting`）时窗口才真正关闭，`Closed` 里 `Window = null` 并调用 `MainWindow.DetachFromAppEvents()`（含 `MainViewModel` 退订 `App.CatalogChanged/StoreChanged`）。窗口大小+位置仍持久化；搜索词等状态随复用窗口保留。

### 6.2 应用源（catalog）如何更新（重要）

- **全量重建 + 合并调度**：`AppServices.ScanAsync()` 保证同一时刻最多一次 `CatalogService.Refresh()`；扫描期间到达的任意多个 watcher/看门狗/启动请求只追加一次后续扫描。`Refresh()` 每次扫描桌面/公共桌面 + 用户/公共开始菜单的 `*.lnk` + `PackageManager` 商店应用 + 保留的 Manual 项；**先去重全部候选，再按黑名单过滤，最后整体替换 `catalog.json`（`version=3`）**。
- **触发时机**：
  1. 应用启动 → 始终全量刷新一次；
  2. `DirectoryWatcherService` 检测到四个目录内 `*.lnk` 的 Created/Deleted/Renamed/LastWrite（800ms 防抖）→ 全量刷新；watcher 缓冲溢出/内部 Error 也调度一次刷新；64KB 缓冲降低漏事件；
  3. App 的 20s 看门狗调用 `Catalog.IsStale(MaxCacheAge=5min)`：逐项校验快捷方式、目标 exe、有效图标文件的存在性和 mtime（以及目录年龄）；过期才触发合并刷新；
  4. 显式操作：`Remove` / `Restore` / `AddManual` 保存目录，UI 通过 `App.NotifyCatalogChanged()` 刷新其它界面；设置页「立即刷新」调用 `App.RefreshCatalogAsync()`，等价于合并扫描 + prune + Notify。
- **去重规则（`CatalogIdentity.DedupeKey`）**：AUMID 优先；否则按**规范化目标 exe 全路径**（展开环境变量、去引号、`Path.GetFullPath`、`GetFinalPathNameByHandle` 解析符号链接/8.3 短名、`GetLongPathName` 兜底、小写不变文化）——**不是按 `.lnk` 路径，也不是按 IconKey token**（token 可包含自定义 `.ico` 路径与索引）。没有目标时才退回 名称+发布者。来源优先级：桌面（用户/公共）> 开始菜单（用户/公共）> AppsFolder > PackageManager > 手动添加。AUMID 目标的快捷方式（如 `ChatGPT.lnk`）作为 `Kind=Packaged, Path=.lnk, Aumid=...` 候选参与去重，能胜过 PackageManager 行并继承 `.lnk` 的显示名/图标/路径映射。
- **旧引用迁移（`CatalogReferenceMigrator`）**：去重后的规范 Id 与旧版 store 的 `.lnk` 路径 Id 不同，因此每次刷新用「本次全部候选（含落选快捷方式、AUMID 快捷方式）+ 上一份 catalog」建索引，把 `store.json` 的 Dock（迁移并去重）、Groups（保留无法解析的旧项）、Aliases（小写规范 Id 键）和 AppOrder 重映射；只在确有变化时保存 store，所以第二次 Refresh 不重写 store。`MainViewModel` 在 `CatalogChanged` 时同时重载条目、分组、导航与别名。
- **应用换了位置 / 新增删除**：
  - 新增/删除/重命名/修改 `.lnk`：watcher 800ms 内全量重建（旧目标失效被跳过，新目标加入）。
  - 修改原 `.lnk` 指向新 exe（快捷方式路径不变）：索引按快捷方式路径把旧目录 Id 映射到新 Id，store 的 Dock/分组/别名随之迁移。
  - 只移动/删除 exe 而未改快捷方式：20s 看门狗发现 `TargetStamp` 对应的目标缺失/mtime 变化 → 触发全量刷新，旧条目被移除；新位置若有新/改好的 `.lnk` 则加入。**若既不改快捷方式也不新建快捷方式，只移动 exe 是无法自动猜出新位置的**（旧项会在校验后从应用源移除，重新建快捷方式或手动添加即可恢复）。
  - 新增/删除/更新图标文件：见下条；图标 mtime/路径/索引变化会令目录过期并触发刷新。
  - 商店应用安装/卸载：无独立 PackageManager 事件；由 5 分钟最大缓存年龄的周期全量刷新兜底（或其它 `.lnk` 变化提前触发）。
- **图标缓存（v3）**：
  - `ShellLinkFactory` 用 `WScript.Shell` 读取目标/参数/工作目录/**IconLocation**（速度约 200ms/211 个链接）；AUMID 快捷方式回退 `Shell.Application` 的 `TargetParsingPath`。
  - catalog 的 `IconKey` 是 `IconSourceSpec` token：`有效图标路径,index`（自定义 `.ico`/dll 优先，否则目标 exe；负 index 是资源 ID，如 `imageres.dll,-114`）；旧数据纯路径按 index=0。`iconStamp` 记录有效图标文件 mtime。
  - `IconService` 的缓存键 v3 = `SHA256(v3|来源路径|索引|尺寸|mtimeTicks|文件长度|（.lnk 还含 lnk mtime/长度、解析目标路径+mtime+长度、有效图标路径+索引+mtime+长度）)[..16].png`；`GetCachedPath` 与 `EnsureIcon` 共用 `BuildRequest`，必定一致。
  - 提取：显式索引/自定义图标优先 `SHDefExtractIconW`，失败回退 `SHGetFileInfo`（不加 `SHGFI_ADDOVERLAYS`，无箭头）；`.lnk` 作为来源时会解析有效图标，目标 exe 更新也会换键。
  - 更新流程：exe / `.ico` 被原地更新（mtime 或长度变化）或快捷方式 IconLocation 变化 → 目录过期/全量刷新 → UI 重载时 `GetCachedPath` 新键未命中 → `LoadIconsAsync` 生成新 PNG → 新缓存键生效；旧 PNG 由 `PruneUnused` 在刷新后清理。若文件内容变了但 mtime 与长度都不变，无法用该签名察觉（可删 `icons` 或调用 `ClearCache`）。
  - 缓存 PNG 被手动删除/损坏时，`GetCachedPath` 返回 null，`LoadIconsAsync` 会按当前键重新提取并生成；**文件内容变化但 mtime 与长度均不变是已知盲区**。
- **移除/恢复**：
  - `Remove(id)`：从 Apps 移除，把条目详情（名称/Path/TargetPath/IconKey/token/时间戳）存入 `removedApps` 墓碑，并把规范 Id 加入 `removed` 黑名单。
  - `RefreshCore` 先扫描全部候选，再把旧 `removed`（exe id / 旧 `.lnk` 路径 / AUMID）和旧 `removedApps` 按候选刷新为规范详情（旧版只有 id 的黑名单也会补出友好名称与真实路径），最后才按黑名单过滤；未匹配候选的旧 id 保留文件名友好名/占位并继续生效。
  - `Restore(id)`：在 `_gate` 内扫描候选 → 清除指向同一应用的所有黑名单别名/墓碑 → 复用候选重新 `RefreshCore` → 确认应用确实回到 Apps 才返回 `true`；未安装/快捷方式失效时回滚黑名单与墓碑并返回 `false`。支持旧版只有 id 的黑名单、已移除的手动项。
  - UI：侧栏「已移除的应用」弹出 ContentDialog，显示友好名称/路径；点击「重新添加」在后台 `Task.Run(() => Catalog.Restore(id))`，忙碌期间仅该行显示“正在重新添加…”并禁用全部按钮，行内显示成功/失败状态，成功后 `App.NotifyCatalogChanged()` + 启动台/导航即时重载，失败保留行；弹窗打开期间订阅 `CatalogChanged` 实时重建。移除/恢复均会同步 Dock 等界面。

### 6.3 设置与窗口位置

- `store.json → ui`：`dockIconSize` / `dockSpacing` / `dockBackdrop`（Acrylic|Solid）/ `dockShowClock` / `launchOnDoubleClick` / `dockX,Y` / `launcherX,Y` / `launcherWidth,launcherHeight`（全为物理像素；-1 = 未保存）。启动台**只保存窗口大小+位置**。
- Dock 拖拽结束立即 `SavePosition()`；启动台 `AppWindow.Changed`（`DidPositionChange || DidSizeChange`，仅 Restored 态）400ms 防抖写 `launcherX/Y/Width/Height`；隐藏复用的 `Closing` 与 `ExitApp` 也立即保存。
- `Store.Changed` → `StoreChanged` 事件 → Dock/启动台设置刷新；`CatalogChanged` → 列表刷新。
- 开机自启统一走 `StartupController`（SettingsDialog 与托盘菜单都能切换）：MSIX 用 `StartupTask`；未打包 exe 写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Mountain = "<exe>"`。登录后只显示 Dock。

### 6.4 设置页与启动台布局

- **启动台（精简后）**：顶部是标题区（左侧 `ViewModel.HeaderTitle` 当前分组名/搜索词 + `HeaderSubtitle` 数量，右侧 330 DIP 定宽 `AutoSuggestBox`），不再是一条通栏搜索框；`MainViewModel.RefreshVisibleEntries` 末尾同步这两个 `[ObservableProperty]`（搜索时标题 `“词”的搜索结果`、副标题 `找到 N 个应用`）。左侧 NavigationView 列出分组 + Footer「新建分组」+ 内置「设置」（`IsSettingsVisible=True`，中文 Content/AutomationName 在 `MainPage_Loaded` 覆盖）。主题快捷按钮、设置齿轮、侧栏「已移除的应用」全部移入设置页；`ItemInvoked` 判断 `args.IsSettingsInvoked` 后打开设置，`finally` 中 `RebuildNavigationItems()` 恢复原分组选中态（`SelectionChanged` 中 `args.IsSettingsSelected` 直接返回，避免把设置项当成失效分组导致空网格）。
- **设置页**：`SettingsDialog` 是 850×560 DIP 内容区的 ContentDialog（`ContentDialogMaxWidth=920` / `MaxHeight=720`），左侧分类栏「外观 / 启动与 Dock / 应用管理」，右侧独立 ScrollViewer。**没有底部“完成”大按钮**（不设 `CloseButtonText` / `DefaultButton`）：右上角 `CloseDialogButton`（×，AutomationProperties.Name=关闭设置）`Click → Hide()`，`PreviewKeyDown` 里 Esc → `Hide()`；“更改即时生效”提示文案已删。切换主题调用 `App.ApplyTheme`（保存 `Ui.Theme` 并广播 `ThemeService`，主窗口+Dock+对话框立即换肤；启动时 `App.OnLaunched` 在建好 Main/Dock 后套用持久化主题）；启动方式、Dock 滑杆、背景材质与时钟开关在切换主题、刷新/添加/恢复应用前与关闭时 `PersistPendingEdits`（幂等，仅变化写 store），避免 `StoreChanged` 把实时预览回退；开机自启通过 `StartupTask` 并给出被用户/策略禁用时的提示。
- **Dock 外观（最新）**：16px 圆角悬浮条（`DockCornerRadius` XAML 资源 = C# `DockWindow.DockCornerRadius` 常量，两处须同步）。**真实亚克力**由 `DockAcrylicBackdrop`（自定义 `SystemBackdrop` + `DesktopAcrylicController`）提供：Dock 使用 `WS_EX_NOACTIVATE` 永不激活，默认 `DesktopAcrylicBackdrop` 会因 `IsInputActive=false` 退化为 `#2C2C2C` 纯色抬底，所以自定义背景强制 `SystemBackdropConfiguration.IsInputActive=true`，并让 `Theme` 跟随 `ApplyTheme`。亚克力挂在 XAML 根 Grid 的 **`SystemBackdropElement`**（`BackdropElement`，元素级 `ContentExternalBackdropLink`；自带 `RectangleClip` 按 `CornerRadius` 裁圆角）上，**不再设 `Window.SystemBackdrop`**——窗口级底板由 DWM 按整窗矩形画，`SetWindowRgn` 裁不到它，圆角外会漏出一圈矩形底板。`SetupWindow` 另外设 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND` 关掉 DWM 系统圆角/窗口投影（此前圆角外那圈“突出阴影”就是 DWM 窗口阴影；单设 `DWMWA_NCRENDERING_POLICY` 无效）。`ApplyDockSize` 每次 Resize 后仍调用 `ApplyWindowShape`（`CreateRoundRectRgn` + `SetWindowRgn`，半径 = 16 DIP）兜底窗口默认底板/回退纯色底。通透模式（默认 `dockBackdrop=Acrylic`）用 `Kind=Thin` + 自定义 `TintColor/TintOpacity/LuminosityOpacity`（暗色 0.05/0.08、浅色 0.26/0.28）压低系统暗色 Acrylic 的深色 tint，只叠极淡的深/浅主题渐变蒙层（暗 #08/#0F、浅 #4D/#26）+ 顶部 rim 高光边，避免“透明了但还是一大块黑底”；纯色模式（`Solid`）用完全不透明深蓝灰/浅灰渐变覆盖。`DockWindow.ApplyDockSize` 按 `clockDip = DockShowClock ? 121 : 0` 计入 `ClockBlockWidth`，其余用 `RootPadH=14 / RootPadV=11 / BottomMargin=14`；`ClockWidget` 显示 `HH:mm` + `M月d日 周X`，由 Dock 内 10s `DispatcherQueueTimer` 本地刷新（无额外进程/网络，开销可忽略）。设置页「背景材质」（通透玻璃/纯色）与「显示时钟小组件」开关实时改 `DockViewModel.DockGlass/DockShowClock` 并随 `PersistPendingEdits` 落盘；真实 Acrylic 相对纯色/旧退化底实测内存差约 1–2MB 内。
- **应用管理**：顶部显示应用总数与上次扫描时间（监听 `App.CatalogChanged` 刷新）；「手动添加应用…」通过 WinRT `FileOpenPicker`（`InitializeWithWindow(App.WindowHandle)`）选程序/快捷方式/脚本/url/任意文件 → `CatalogService.AddManual` → `NotifyCatalogChanged`，InfoBar 区分新增/已存在/失败（手动项 `Manual=true`，重扫保留）；「立即刷新」调用 `App.RefreshCatalogAsync`，显示 ProgressRing 与成功/失败 InfoBar；「已移除的应用」为设置页内联列表（非嵌套 ContentDialog），复用 `GetRemovedApps` / `Restore` 的忙碌行/成功失败 InfoBar/`CatalogChanged` 实时重建逻辑。设置入口同时服务启动台内置设置项与 Dock/托盘「设置…」；托盘路径先 `App.ShowLibrary()` 确保 XamlRoot 所属窗口可见，`SettingsDialog._isOpen` 防止重复弹窗。
- **主题持久化**：`store.json → ui.theme` 存 `"System" | "Light" | "Dark"`；`App.ApplyTheme` 写入并广播，启动时读取。此前顶部主题按钮只在当前会话生效、重启回 System，现已修正。

## 7. 重要实现约定与坑

- **DPI 单位**：`AppWindow.Resize/Move/Position`、`DisplayArea.WorkArea` 是物理像素；XAML 的 `Width/Height/Margin` 是 DIP。Dock 尺寸用 DIP 计算后乘 scale。
- **x:Bind 默认 OneTime**：需要随设置变化的绑定必须写 `Mode=OneWay`（Dock 磁贴尺寸、启动台按钮字形、HeaderTitle/Subtitle 都踩过）。
- **标题栏按钮主题独立于 XAML**：`MainWindow` 的 `TitleBar` 控件跟随根元素 `RequestedTheme`，但系统绘制的最小化/最大化/关闭按钮由 `AppWindow.TitleBar.PreferredTheme` 决定。`MainWindow` 构造函数订阅根元素 `ActualThemeChanged`，按解析后的 `ActualTheme` 同步 `TitleBarTheme.Light/Dark`（Default=跟随系统 要用 ActualTheme，不能按请求值猜）；否则亮色模式下按钮仍是白色字形，白底白字看不清。
- **标题栏/材质**：无边框窗口上 Mica 会变黑；Dock 用 `DockAcrylicBackdrop`（真实 DWM 亚克力）+ 低 alpha 主题渐变（纯色模式换不透明渐变层），外加 1px 渐变 rim。**亚克力必须挂在 XAML 的 `SystemBackdropElement` 上**（元素级带圆角裁剪），不要挂 `Window.SystemBackdrop`：窗口级 DWM 底板是整窗矩形，`SetWindowRgn` 裁不到，圆角外会漏一圈底板。窗口阴影用 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND` 关掉（`SetWindowRgn` 半径 16 DIP 兜底）；去掉 `WS_BORDER` + DWM border color 才能没有 1px 白线。`GlassLayer`/`SolidLayer` 的 Visibility 由 `DockViewModel` 的 x:Bind OneWay 控制（`BackdropElement` 不隐藏、保持亚克力连接，Solid 模式下被不透明 `SolidLayer` 盖住），切换模式无需重建窗口。
- **Dock 置底**：`HWND_BOTTOM`，所以会被应用窗口盖住，这是预期；靠热键/托盘唤起启动台。
- **WinUI 事件顺序**：松手时先来一个 `IsLeftButtonPressed=false` 的 `PointerMoved`，不能在该分支清拖拽状态，否则 `SavePosition()` 不执行。
- **主题**：运行期修改 `Application.Current.RequestedTheme` 会挂起；只给窗口根元素设 `ElementTheme`，笔刷放在 `ThemeDictionaries`。
- **图标**：`IconService` 用 Win32 `SHDefExtractIconW` + `SHGetFileInfo`（MSIX 下 WinRT StorageFile 访问 Program Files 会被拒）；`GetCachedPath` 与 `EnsureIcon` 必须共用 `BuildRequest`，任何一侧单独改键规则都会导致“缓存永远不命中/串图”。自定义图标与负索引已纳入 token；`IconKey` 不再等同于 exe 路径，去重必须用 `TargetPath`。
- **目录版本**：`CatalogFile.CurrentVersion = 3` 且 `Refresh` 必须写 `Version=3`；`CatalogCachePolicy.IsStale` 对 `Version<3` 一律判过期（用于旧缓存一次性升级重扫），漏写会造成每 20s 全量扫描循环。
- **缓存失效边界**：`CatalogCachePolicy.IsPackaged` 只跳过 `Path` 为空的纯商店应用；AUMID 快捷方式（Kind=Packaged + Path=.lnk）仍需校验 Path/图标 mtime。`stamp==0` 表示扫描时已知缺失（如失效手动项），不能再触发“缺失→过期”，否则看门狗死循环。
- **store 迁移时序**：`RefreshCore` 在 `SaveCatalog` 之前完成 `CatalogReferenceMigrator` 并只在变化时保存 store；`CatalogChanged` 到达 UI 时，MainViewModel 必须同时重载 entries + Groups/Nav + aliases（只重载 entries 会表现为分组少项/别名消失）。
- **托盘**：`ToggleMenuFlyoutItem` 状态在 `TrayMenu_Opening` 里异步查 `StartupController`；托盘菜单的 Popup 不在主窗口树里，注意自动化时 `-w` 选对窗口。
- **UI 自动化**：`winapp ui click/invoke --right` 前需要 `winapp ui focus -w <hwnd>`；截图优先 `winapp ui screenshot -w <hwnd> --focus`。

## 8. 常用操作指南

| 要做什么 | 去哪里改 |
|---|---|
| 加一个设置项 | `Data/PersistedModels.cs` 的 `UiSettingsDto` + `SettingsDialog.xaml/.cs` 对应分类加卡片/控件 + 保存时写 store（主题用 `App.ApplyTheme`，Dock 用 `PersistPendingEdits`） |
| 加一个应用数据源 | `CatalogService.Scan*` 里加扫描来源，并在 `CatalogIdentity.DedupeKey` 里定义身份；必要时扩展 `DirectoryWatcherService` 监听目录、`CatalogCachePolicy` 校验文件 |
| 改启动台列表/搜索 | `ViewModels/MainViewModel.cs` 的 `ReloadFromCatalog` / `RefreshVisibleEntries`；`MainPage.xaml` 的 GridView |
| 改 Dock 外观/磁贴 | `DockWindow.xaml` 的 `Grid.Resources`（`DockAcrylicBackgroundBrush`/`DockSolidBackgroundBrush`/`DockRimBrush`、`DockTileButtonStyle`、`ClockWidget`）+ `DockWindow.xaml.cs` 的 `ApplyDockSize` / `StartClock`；新增开关放 `UiSettingsDto` + `DockViewModel` + `SettingsDialog` Dock 卡 |
| 改托盘菜单 | `DockWindow.xaml` 的 `TaskbarIcon.ContextFlyout` + `DockWindow.xaml.cs` 的 `Tray*` 处理器 |
| 手动添加/刷新/已移除应用 | `SettingsDialog.xaml` 的「应用管理」+ `SettingsDialog.xaml.cs` 的 `AddAppButton_Click` / `RefreshAppsButton_Click` / `RestoreRemovedAppAsync`；App 侧 `RefreshCatalogAsync` / `NotifyCatalogChanged` |
| 换应用图标 | `Assets/` 下全套资源（AppIcon.ico 多尺寸 + Square/Store/Wide/Splash） |
| 加开机自启 | manifest 的 `uap5:startupTask` + `SettingsDialog` / 托盘 `TrayAutoStart_Click` |
| 打包 | `winapp cert generate` + `winapp package ...`（见第 9 节） |

## 9. 命令速查

```bash
# 项目目录
cd /d/project/rust/mountain/src/Mountain

dotnet build -c Debug                       # 编译
dotnet run -c Debug                          # 打包身份启动（winapp run support）
winapp ui inspect -a Mountain --interactive  # 看可操作的 UI 元素
winapp ui click "QQ" -w <hwnd> --right       # 右键交互（先 focus）
winapp ui screenshot -w <hwnd> --focus -o shot.png

# 打包（仓库根目录）
winapp cert generate --manifest src/Mountain/Package.appxmanifest \
  --output dist/devcert.pfx --export-cer --if-exists Overwrite
winapp package src/Mountain/Mountain.csproj -c Release --arch x64 \
  --cert dist/devcert-river-side.pfx --self-contained \
  --output dist/Mountain_2.0.0.0_x64.msix
```

```bash
# 单文件 EXE 安装器（给别人下载用的推荐方式）
dotnet publish src/Mountain/Mountain.csproj -c Release -r win-x64 --self-contained true ^
  -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true ^
  -p:EnableMsixTooling=true -p:PublishTrimmed=false -p:PublishReadyToRun=false ^
  -o dist/publish-unpackaged/win-x64-clean
"C:\Users\20757\AppData\Local\Programs\Inno Setup 6\ISCC.exe" installer\Mountain.iss
```

**exe 安装器**：未打包+自包含（不需要 Windows App SDK 运行时、不需要证书信任、不需要管理员），per-user 安装到 `%LOCALAPPDATA%\Programs\Mountain`，带开始菜单项/卸载器；没有代码签名，下载后 SmartScreen 会提示“未知发布者”，点“更多信息 → 仍要运行”即可。
注意：`PublishTrimmed=false` 是必须的（trim 会把 WinRT 的 `ComInterfaceEntry` 等裁掉启动崩溃，且 JSON/动态存在 trim warning）；首次试过的 trim publish 已删。
旧 **MSIX**：安装前需把 `dist/devcert.cer` 装到「本地计算机 → 受信任的根证书颁发机构/受信任人」（需管理员），再双击 msix 或 `Add-AppxPackage`；否则报 0x800B010A。

## 10. 已知边界 / 待办

- 商店应用（PackageManager）没有独立安装/卸载监听；`Watchdog` 最长 5 分钟的周期全量刷新兜底，快捷方式变更仍约 800ms 生效。
- 手动添加目前通过文件选择器添加**已存在的文件**（exe/lnk/cmd/bat/url/任意文件）；暂不支持输入自定义命令、文件夹或选择已安装商店应用。`AddManual` 本身只要求文件存在；手动 `.url/.cmd` 依赖 ShellExecute。
- 只移动 exe、既不修改旧 `.lnk` 也不新建 `.lnk` 时无法自动发现新位置：旧项会因目标缺失在看门狗校验后被移除，需要重新建快捷方式或手动添加。
- 文件内容变更但 mtime 与长度均未变化时，mtime/长度签名无法察觉；可在图标缓存损坏/强制换图时调用 `IconService.ClearCache()`（暂未暴露 UI 按钮）。
- 图标缓存 v3 仅生成 48px；`PruneUnused` 按 48px 计算活跃键（未来新增其它尺寸需同时扩展）。
- 商店应用图标：无 `.lnk` 的纯 PackageManager 行目前走字形回退；有 AUMID 快捷方式的商店应用（如 ChatGPT）使用 `.lnk` 的 Shell 图标。
- 正式发布签名（SignPath / CA 证书）尚未接入，当前只有自签名开发证书。
- `ViewModels/MainPageViewModel.cs` 是未使用的遗留文件。

## 11. 版本更新通知与官网（2026-12-18 新增）

- **官网静态站**：`website/`（index.html/styles.css/main.js/version.json/assets/downloads + README 部署说明）。目标域名 `https://mountain.dxinfeng.top`；更新清单 `https://mountain.dxinfeng.top/version.json`；当前安装包在 `website/downloads/Mountain-Setup-2.0.1-x64.exe`（2026-12-19 已部署到 `/var/www/mountain`，HTTPS 可用；公网 HTTP 仍被腾讯 webblock 拦截，详见 `website/README.md`）。
- **version.json 字段**：`version`（新版本号）、`downloadUrl`（https；本机联调允许 `http://127.0.0.1`）、`sha256`（安装器校验用）、`notes`（弹窗显示的更新内容）、`publishedAt`（可选）。发布新版要同时改 csproj `<Version>` 与 `installer/Mountain.iss` 的 MyAppVersion。
- **UpdateService**（`Services/UpdateService.cs`，`AppServices.Updates`）：`CheckAsync(manual)` 读 `version.json`，版本号必须大于 `Assembly.GetName().Version`；`manual=false` 受两道限制：① `store.ui.updateNotifications` 为 true 才自动检查；② `update-state.json` 的 `lastCheckUnix` 距今不足 24h 直接 TooSoon（手动检查忽略 24h 与跳过版本）。无论成功失败都会写 lastCheckUnix。`SkipVersion(version)` 写 `skippedVersion`（只忽略这一个版本，新版本号仍提示）。`UpdateService.ManifestUrl` 可用环境变量 `MOUNTAIN_UPDATE_MANIFEST_URL` 覆盖（本机联调）。
- **触发**：`App.OnLaunched` 里 `ScheduleStartupUpdateCheck` → 8 秒后自动 CheckAsync（不阻塞启动，不轮询；重启才进入下一次判定，且 24h 内不会再次请求）。发现新版 → `ShowUpdateDialogAsync`：若启动台没开则临时 ShowLibrary，等待 XamlRoot → `UpdateDialog.ShowAsync`；选“稍后”后如果启动台是它打开的会 CloseLibrary。设置对话框开着时 `SettingsDialog.IsOpen` 跳过（ContentDialog 不能叠两个）。
- **UpdateDialog**（`UpdateDialog.cs`）：标题“发现新版本 vX”，显示当前→新版本、更新说明 ScrollViewer、CheckBox“不再接收此版本更新”、按钮“立即更新 / 稍后”。勾选框在两种选择下都会 `SkipVersion`（只对自动检查生效）。立即更新 → 进度 ContentDialog（无按钮）→ `DownloadInstallerAsync` 下载到 `%LOCALAPPDATA%\Mountain\updates\Mountain-Setup-<version>-x64.exe`，校验 sha256（不匹配删文件并报错）→ **启动隐藏 PowerShell 助手** 等当前进程退出后，静默执行安装器 `'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /RELAUNCH=1'`；当前 app 用 `DispatcherQueue.TryEnqueue(App.ExitApp)` 退出（不要直接 `Process.Start` 后马上 ExitApp：Inno 的 Restart Manager 与 Exit 同时关窗会造成 `0xc000027b` CoreMessagingXP 崩溃；`/RELAUNCH=1` 靠 Inno `[Code] RelaunchAfterUpdate` 在静默安装后重新启动）。失败时弹“更新失败”提示。
- **设置新增分类“关于与更新”**（SettingsDialog）：App 图标 + 版本 + “访问官网”（默认浏览器打开 `https://mountain.dxinfeng.top`）；ToggleSwitch“获取新版本通知”（`ui.updateNotifications`，默认 true，`PersistPendingEdits` 保存；关闭后只停自动检查）；“检查更新”按钮走 `CheckAsync(manual:true)`，发现更新时 `PendingUpdate=info`，状态文本提示“关闭设置后将弹出更新提示”，设置对话框关闭后 `ShowAsync` 用同一 XamlRoot 调 `UpdateDialog.ShowAsync`。
- **实测（unpackaged 安装版 + 本地 HTTP 假清单 9.9.9 + `MOUNTAIN_UPDATE_MANIFEST_URL`）**：启动 8s 后弹“发现新版本 v9.9.9”（截图）；勾“不再接收此版本更新” → 稍后 → `update-state.json.skippedVersion="9.9.9"`、启动台自动关闭只留 Dock；清跳过再试 → 立即更新 → 进度 100% → 旧进程退出（助手 21044 等待）→ 静默安装 → `/RELAUNCH=1` 新 PID 28484 启动（DLL hash 与 publish 一致，无 WER 崩溃）；手动“检查更新” → 状态文本更新 → 关闭设置 → 更新弹窗出现。所有测试后已卸载/清数据，旧 MSIX 调试版 LocalState 未动。
- **部署状态（2026-12-18）**：官网已部署到 `/var/www/mountain`，`https://mountain.dxinfeng.top/version.json` 可达，真实自动更新检查可用；公网 `http://` 仍被腾讯 webblock 拦截（服务器 80→443 跳转本身正常），待备案接入侧解除，详见 `website/README.md`。

## 12. 2.0.0 发布（2026-12-18）

- 版本：`csproj <Version>2.0.0</Version>`、`AssemblyVersion/FileVersion=2.0.0.0`、`app.manifest 2.0.0.0`、`Package.appxmanifest Identity Version=2.0.0.0`；`UpdateService.CurrentVersion` 显示时去掉末尾 `.0`（2.0.0.0 → 2.0.0）。
- 作者/发布者：`Authors/Company= River Side`、`Copyright=© 2026 River Side`；`Package.appxmanifest Publisher=CN=River Side`、`PublisherDisplayName=River Side`；`installer MyAppPublisher=River Side`、`AppCopyright=Copyright (C) 2026 River Side`；设置「关于与更新」新增「作者 River Side」；官网页脚/隐私页版权改为 River Side。
- 产物：`dist/Mountain-Setup-2.0.0-x64.exe`（67,128,950 bytes，SHA-256 `2BB4B2DC4496A918F4FD2C6B25863B93535EAC94AFE35FA8D583E4CEE8CF3AD4`），`dist/Mountain_2.0.0.0_x64.msix`（68,616,891 bytes，新自签证书 `dist/devcert-river-side.pfx/.cer`）。
- 官网：`releases.json current` 更新为 2.0.0；`archive` 保持仅 7 个经典版（Tauri 2），不展示上一代 WinUI 3 的 1.0.0.0 安装包，避免看起来像旧版未更新；旧 1.0.0.0 文件只留在本地 `dist/`，官网 `downloads/` 已移除；`version.json` 更新为 2.0.0；`assets/settings-about.webp` 与 `og-cover.jpg` 已换成 2.0.0 / River Side；页面与 README 版本、哈希、署名同步。

## 13. 2.0.1 启动台内存修复（2026-12-19）

- 版本：`csproj <Version>2.0.1</Version>`、`AssemblyVersion/FileVersion=2.0.1.0`、`app.manifest 2.0.1.0`、`Package.appxmanifest Identity Version=2.0.1.0`；`installer/Mountain.iss` 同步；设置页与 `UpdateService` 兜底显示版本同步。
- 根因：Windows App SDK 2.7.2（WinUI 3）在关闭含 Page / 列表模板内容的窗口时会泄漏原生 XamlRoot、岛和整棵视觉树（microsoft-ui-xaml#12833；相关 #12832、#7001）。修复 PR #13020 已合入 main 但未进入 2.7.2；实测托管对象 GC 后已不可达（约 2.3 MB），原生 private bytes 仍每轮 +15–20 MB。空窗口/纯文字窗口不涨，含模板项的窗口才涨。
- 应用层修复：`MainWindow` 去掉 `Closed` 与 `ActualThemeChanged` 的捕获 `this` lambda，改方法订阅 + 静态处理器调用 `DetachFromAppEvents`；`App.OnLauncherWindowClosing` 在 `!_exiting` 时 `args.Cancel = true; sender.Hide()`，**隐藏并复用同一窗口**，不再关窗重建（避免触发 WinUI 原生泄漏）。窗口只在 App 退出时真正关闭。
- 实测（`.workbuddy/memtest/publish` 的隔离 publish）：修复前 3 轮 private 115.5→155.6→183.6→201.4 MB；修复后连开 4 轮稳定在 161–163 MB，不再每轮增加。代价：关闭后窗口隐藏保留，内存不回到启动前 115 MB（换取不再增长）；要完全「真关闭并回收」需等 Windows App SDK 修复或拆独立进程。
- 产物：`dist/Mountain-Setup-2.0.1-x64.exe`（67,130,273 bytes，SHA-256 `B2D16AE487D41FE8DB9CDD0176484AF71E03E36481EB7F75AE39BEB11AFA4894`，VersionInfo 2.0.1.0 / River Side）。官网 `version.json` 与 `releases.json.current` 更新为 2.0.1，`archive` 保持 7 个经典版不动；`index.html` 静态兜底全部同步。
