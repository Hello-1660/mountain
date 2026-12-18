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
| 打包 | 单项目 MSIX；`Package.appxmanifest` 声明 `runFullTrust` + `uap5:startupTask`（TaskId=`MountainStartup`） |
| 托盘 | `H.NotifyIcon.WinUI` 2.4.1，`TaskbarIcon` 放在 `DockWindow.xaml` 里 |
| DPI | 当前机器 150% 缩放；**AppWindow.Resize/Move/Position 与 DisplayArea.WorkArea 用物理像素，XAML DIP 要乘 `GetDpiForWindow/96`** |
| 数据目录 | `Windows.Storage.ApplicationData.Current.LocalFolder.Path`（MSIX LocalState），不要用 `Environment.GetFolderPath`（会被重定向） |
| 测试 | 源码中无持久化单元测试；本次修复用 `.workbuddy/verify/Run-Verification.ps1`（独立 harness，不入库）+ `winapp ui` 实测 |

## 3. 目录地图

```
mountain/
├── REQUIREMENTS.md          产品需求基线（P0-P4、裁剪项）
├── AI_INDEX.md              本文件
├── dist/                    打包产物（gitignore；Mountain_*.msix + devcert.*）
└── src/Mountain/
    ├── App.xaml / .cs       应用入口、静态服务、全局事件、启动台显隐/位置持久化
    ├── MainWindow.xaml/.cs  启动台窗口壳（TitleBar + RootFrame）
    ├── MainPage.xaml/.cs    启动台主 UI（搜索、分组导航、GridView、右键菜单、对话框）
    ├── DockWindow.xaml/.cs  Dock 窗口（24px 玻璃胶囊 / 时钟小组件 / 托盘 / 拖拽 / 启动逻辑）
    ├── DockAcrylicBackdrop.cs Dock 专用 SystemBackdrop：强制 IsInputActive 的真实 DWM 亚克力
    ├── SettingsDialog.xaml/.cs Win11 Fluent 设置页（外观 / 启动与 Dock / 应用管理）
    ├── Controls/AppIconView 图标显示控件（真图标 / 字形回退 / 失效角标 / Dock 模式）
    ├── Models/              运行时实体：AppEntry / AppGroup / AppEntryKind / UsageRecord
    ├── Data/PersistedModels JSON DTO：StoreFile / CatalogFile / UiSettingsDto / ScannedAppDto 等
    ├── Data/SampleData.cs   无 catalog 时的示例数据
    ├── Services/            全部后端服务（见下表）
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
| `App.xaml.cs` | `App` | 静态 `Services` / `Window` / `Dock`；`CatalogChanged` / `StoreChanged` / `NotifyCatalogChanged()`；启动扫描、watcher、20s 看门狗；`ShowLibrary` / `HideLibrary` / `ToggleLibrary` / `ExitApp`；启动台位置保存 |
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
  ├─ MainWindow 创建并立即 Hide（启动只显示 Dock）
  ├─ Dock = new DockWindow() → ShowDock()（永久置底）
  ├─ HotkeyService.Start()（Alt+Shift+M）
  ├─ ScanAndNotifyAsync() → AppServices.ScanAsync()（合并/排队）→ CatalogService.Refresh()
  │     → 迁移旧 store 引用 → SaveStore → SaveCatalog(v3) → PruneIconCache → CatalogChanged
  ├─ Services.Watcher.Changed → ScanAndNotifyAsync()
  └─ 20s 看门狗：Catalog.IsStale(MaxCacheAge) 为真时 ScanAndNotifyAsync()
```

用户点 Dock 启动台按钮 / 托盘 / 热键 → `ShowLibrary()`：首次显示时恢复 `launcherX/Y`，显示并激活。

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

- `store.json → ui`：`dockIconSize` / `dockSpacing` / `dockBackdrop`（Acrylic|Solid）/ `dockShowClock` / `launchOnDoubleClick` / `dockX,Y` / `launcherX,Y`（位置均为物理像素，-1 = 未手动移动）。
- Dock 拖拽结束立即 `SavePosition()`；启动台移动后 `AppWindow.Changed` 400ms 防抖写 `launcherX/Y`；关闭/退出也都保存。
- `Store.Changed` → `StoreChanged` 事件 → Dock/启动台设置刷新；`CatalogChanged` → 列表刷新。
- 开机自启由 MSIX `StartupTask` 控制（SettingsDialog 与托盘菜单都能切换），登录后只显示 Dock。

### 6.4 设置页与启动台布局

- **启动台（精简后）**：顶部只保留搜索框；左侧 NavigationView 列出分组 + Footer「新建分组」+ 内置「设置」（`IsSettingsVisible=True`，中文 Content/AutomationName 在 `MainPage_Loaded` 覆盖）。主题快捷按钮、设置齿轮、侧栏「已移除的应用」全部移入设置页；`ItemInvoked` 判断 `args.IsSettingsInvoked` 后打开设置，`finally` 中 `RebuildNavigationItems()` 恢复原分组选中态（`SelectionChanged` 中 `args.IsSettingsSelected` 直接返回，避免把设置项当成失效分组导致空网格）。
- **设置页**：`SettingsDialog` 是 850×560 DIP 内容区的 ContentDialog（`ContentDialogMaxWidth=920` / `MaxHeight=720`），左侧分类栏「外观 / 启动与 Dock / 应用管理」，右侧独立 ScrollViewer。切换主题调用 `App.ApplyTheme`（保存 `Ui.Theme` 并广播 `ThemeService`，主窗口+Dock+对话框立即换肤；启动时 `App.OnLaunched` 在建好 Main/Dock 后套用持久化主题）；启动方式、Dock 滑杆、背景材质与时钟开关在切换主题、刷新/添加/恢复应用前与关闭时 `PersistPendingEdits`（幂等，仅变化写 store），避免 `StoreChanged` 把实时预览回退；开机自启通过 `StartupTask` 并给出被用户/策略禁用时的提示。
- **Dock 外观（最新）**：24px 圆角悬浮胶囊。**真实亚克力**由 `DockAcrylicBackdrop`（自定义 `SystemBackdrop` + `DesktopAcrylicController`）提供：Dock 使用 `WS_EX_NOACTIVATE` 永不激活，默认 `DesktopAcrylicBackdrop` 会因 `IsInputActive=false` 退化为 `#2C2C2C` 纯色抬底（在圆角外露黑框且看不到壁纸模糊），所以自定义背景强制 `SystemBackdropConfiguration.IsInputActive=true`，并让 `Theme` 跟随 `ApplyTheme`。`ApplyDockSize` 每次 Resize 后调用 `ApplyWindowShape`：用 `CreateRoundRectRgn` + `SetWindowRgn` 把**窗口本身**裁成 24 DIP 圆角，窗口默认底板/亚克力圆角外不再露出（纯色模式同样干净）。通透模式（默认 `dockBackdrop=Acrylic`）只叠低 alpha 的深/浅主题渐变蒙层 + 顶部 rim 高光边；纯色模式（`Solid`）用完全不透明深蓝灰/浅灰渐变覆盖。`DockWindow.ApplyDockSize` 按 `clockDip = DockShowClock ? 121 : 0` 计入 `ClockBlockWidth`，其余用 `RootPadH=14 / RootPadV=11 / BottomMargin=14`；`ClockWidget` 显示 `HH:mm` + `M月d日 周X`，由 Dock 内 10s `DispatcherQueueTimer` 本地刷新（无额外进程/网络，开销可忽略）。设置页「背景材质」（通透玻璃/纯色）与「显示时钟小组件」开关实时改 `DockViewModel.DockGlass/DockShowClock` 并随 `PersistPendingEdits` 落盘；真实 Acrylic 相对纯色/旧退化底实测内存差约 1–2MB 内。
- **应用管理**：顶部显示应用总数与上次扫描时间（监听 `App.CatalogChanged` 刷新）；「手动添加应用…」通过 WinRT `FileOpenPicker`（`InitializeWithWindow(App.WindowHandle)`）选程序/快捷方式/脚本/url/任意文件 → `CatalogService.AddManual` → `NotifyCatalogChanged`，InfoBar 区分新增/已存在/失败（手动项 `Manual=true`，重扫保留）；「立即刷新」调用 `App.RefreshCatalogAsync`，显示 ProgressRing 与成功/失败 InfoBar；「已移除的应用」为设置页内联列表（非嵌套 ContentDialog），复用 `GetRemovedApps` / `Restore` 的忙碌行/成功失败 InfoBar/`CatalogChanged` 实时重建逻辑。设置入口同时服务启动台内置设置项与 Dock/托盘「设置…」；托盘路径先 `App.ShowLibrary()` 确保 XamlRoot 所属窗口可见，`SettingsDialog._isOpen` 防止重复弹窗。
- **主题持久化**：`store.json → ui.theme` 存 `"System" | "Light" | "Dark"`；`App.ApplyTheme` 写入并广播，启动时读取。此前顶部主题按钮只在当前会话生效、重启回 System，现已修正。

## 7. 重要实现约定与坑

- **DPI 单位**：`AppWindow.Resize/Move/Position`、`DisplayArea.WorkArea` 是物理像素；XAML 的 `Width/Height/Margin` 是 DIP。Dock 尺寸用 DIP 计算后乘 scale。
- **x:Bind 默认 OneTime**：需要随设置变化的绑定必须写 `Mode=OneWay`（Dock 磁贴尺寸、启动台按钮字形都踩过）。
- **标题栏/材质**：无边框窗口上 Mica 会变黑；Dock 用 `DockAcrylicBackdrop`（真实 DWM 亚克力）+ 低 alpha 主题渐变（纯色模式换不透明渐变层），外加 1px 渐变 rim；窗口用 `SetWindowRgn` 裁圆角，否则 `WS_EX_NOACTIVATE` 下默认 Acrylic 退化为 #2C2C2C 黑底、在圆角外露一圈黑框。去掉 `WS_BORDER` + DWM border color 才能没有 1px 白线。`GlassLayer`/`SolidLayer` 的 Visibility 由 `DockViewModel` 的 x:Bind OneWay 控制，切换模式无需重建窗口。
- **Dock 置底**：`HWND_BOTTOM`，所以会被应用窗口盖住，这是预期；靠热键/托盘唤起启动台。
- **WinUI 事件顺序**：松手时先来一个 `IsLeftButtonPressed=false` 的 `PointerMoved`，不能在该分支清拖拽状态，否则 `SavePosition()` 不执行。
- **主题**：运行期修改 `Application.Current.RequestedTheme` 会挂起；只给窗口根元素设 `ElementTheme`，笔刷放在 `ThemeDictionaries`。
- **图标**：`IconService` 用 Win32 `SHDefExtractIconW` + `SHGetFileInfo`（MSIX 下 WinRT StorageFile 访问 Program Files 会被拒）；`GetCachedPath` 与 `EnsureIcon` 必须共用 `BuildRequest`，任何一侧单独改键规则都会导致“缓存永远不命中/串图”。自定义图标与负索引已纳入 token；`IconKey` 不再等同于 exe 路径，去重必须用 `TargetPath`。
- **目录版本**：`CatalogFile.CurrentVersion = 3` 且 `Refresh` 必须写 `Version=3`；`CatalogCachePolicy.IsStale` 对 `Version<3` 一律判过期（用于旧缓存一次性升级重扫），漏写会造成每 20s 全量扫描循环。
- **缓存失效边界**：`CatalogCachePolicy.IsPackaged` 只跳过 `Path` 为空的纯商店应用；AUMID 快捷方式（Kind=Packaged + Path=.lnk）仍需校验 Path/图标 mtime。`stamp==0` 表示扫描时已知缺失（如失效手动项），不能再触发“缺失→过期”，否则看门狗死循环。
- **store 迁移时序**：`RefreshCore` 在 `SaveCatalog` 之前完成 `CatalogReferenceMigrator` 并只在变化时保存 store；`CatalogChanged` 到达 UI 时，MainViewModel 必须同时重载 entries + Groups/Nav + aliases（只重载 entries 会表现为分组少项/别名消失）。
- **托盘**：`ToggleMenuFlyoutItem` 状态在 `TrayMenu_Opening` 里异步查 StartupTask；托盘菜单的 Popup 不在主窗口树里，注意自动化时 `-w` 选对窗口。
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
  --cert dist/devcert.pfx --self-contained \
  --output dist/Mountain_1.0.0.0_x64.msix
```

安装 MSIX 前需把 `dist/devcert.cer` 装到「本地计算机 → 受信任人」（需管理员），再双击 msix 或 `Add-AppxPackage`。

## 10. 已知边界 / 待办

- 商店应用（PackageManager）没有独立安装/卸载监听；`Watchdog` 最长 5 分钟的周期全量刷新兜底，快捷方式变更仍约 800ms 生效。
- 手动添加目前通过文件选择器添加**已存在的文件**（exe/lnk/cmd/bat/url/任意文件）；暂不支持输入自定义命令、文件夹或选择已安装商店应用。`AddManual` 本身只要求文件存在；手动 `.url/.cmd` 依赖 ShellExecute。
- 只移动 exe、既不修改旧 `.lnk` 也不新建 `.lnk` 时无法自动发现新位置：旧项会因目标缺失在看门狗校验后被移除，需要重新建快捷方式或手动添加。
- 文件内容变更但 mtime 与长度均未变化时，mtime/长度签名无法察觉；可在图标缓存损坏/强制换图时调用 `IconService.ClearCache()`（暂未暴露 UI 按钮）。
- 图标缓存 v3 仅生成 48px；`PruneUnused` 按 48px 计算活跃键（未来新增其它尺寸需同时扩展）。
- 商店应用图标：无 `.lnk` 的纯 PackageManager 行目前走字形回退；有 AUMID 快捷方式的商店应用（如 ChatGPT）使用 `.lnk` 的 Shell 图标。
- 正式发布签名（SignPath / CA 证书）尚未接入，当前只有自签名开发证书。
- `ViewModels/MainPageViewModel.cs` 是未使用的遗留文件。
