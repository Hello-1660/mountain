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
    ├── DockWindow.xaml/.cs  Dock 窗口（直角条 + 底部高亮边框 / 背景 Acrylic·Solid·Transparent / hover 滑动小横线 / 时钟 / 托盘 / 拖拽 / 启动逻辑）
    ├── DockAcrylicBackdrop.cs Dock 专用 SystemBackdrop：强制 IsInputActive 的真实 DWM 亚克力（挂在 SystemBackdropElement 上）
    ├── SettingsView.xaml/.cs 主窗口内嵌设置页（首页分组条目 + 外观 / 启动方式 / Dock 外观 / 应用管理 / 关于与更新）
    ├── Controls/AppIconView 图标显示控件（真图标 / 字形回退 / 失效角标 / Dock 模式）
    ├── Models/              运行时实体：AppEntry / AppGroup / AppEntryKind / UsageRecord
    ├── Data/PersistedModels JSON DTO：StoreFile / CatalogFile / UiSettingsDto / ScannedAppDto 等
    ├── Data/SampleData.cs   无 catalog 时的示例数据
    ├── Services/            全部后端服务（见下表）；AppEnvironment=打包探测+数据目录，StartupController=开机自启（打包 StartupTask/未打包 HKCU Run）
    ├── Interop/             Win32 P/Invoke：NativeMethods / ShellLink / AppActivation
    ├── ViewModels/          MainViewModel（启动台）、DockViewModel（Dock）
    ├── Assets/              应用与 MSIX 图标（AppIcon.ico、MountainLogo.png 512px 高清 About 图标等）
    └── Package.appxmanifest 包身份、startupTask、能力声明
```

注意：`ViewModels/MainPageViewModel.cs` 目前**未被任何 UI 引用**，是遗留占位文件，不必优先读。

## 4. 深入阅读顺序

1. `App.xaml.cs` — 启动流程、窗口管理、全局事件、主题分发。
2. `Services/AppServices.cs` — 服务容器，看有哪些后端能力。
3. `Services/CatalogService.cs` + `CatalogIdentity.cs` + `CatalogReferenceMigrator.cs` — 应用源扫描、身份去重、黑名单/恢复、旧引用迁移。
4. `MainPage.xaml.cs` + `ViewModels/MainViewModel.cs` — 启动台主交互；未选中分组时同窗口右侧显示 `SettingsView.xaml/.cs`（不再是 ContentDialog）。
5. `DockWindow.xaml.cs` + `ViewModels/DockViewModel.cs` — Dock 常驻、透明/纯色外观、时钟小组件、拖拽/置底、磁贴。
6. `Services/StoreService.cs` + `Data/PersistedModels.cs` — 持久化 schema 与读写。
7. `Services/IconService.cs` + `IconSourceSpec.cs` + `Interop/ShellLink.cs` — 图标来源/索引/缓存与快捷方式解析。
8. `Services/CatalogCachePolicy.cs` + `App.xaml.cs` / `AppServices.cs` / `DirectoryWatcherService.cs` — 缓存失效、看门狗、watcher、扫描合并。
9. `App.xaml`/`DockWindow.xaml` 的资源字典 — 主题、hover、字体。
10. `Package.appxmanifest` / `Mountain.csproj` / `AGENTS.md` — 打包与工具链。

## 5. 关键类型速查

| 文件 | 类型 | 职责 |
|---|---|---|
| `App.xaml.cs` | `App` | 静态 `Services` / `Window?` / `Dock`；`CatalogChanged` / `StoreChanged` / `LaunchStarting` / `LaunchCompleted` / `StartupStateChanged` / `NotifyCatalogChanged()`；`LaunchAppAsync`（所有入口共用，发启动提示事件）；`ShowSettings(category)`（显示窗口并在右侧打开设置）；启动扫描、watcher、20s 看门狗；`ShowLibrary`（首次按需 new MainWindow + `RestoreLauncherGeometry`，之后显示复用的窗口）/ `CloseLibrary`（隐藏复用）/ `ToggleLibrary` / `ExitApp`；启动台窗口大小+位置保存（`OnLauncherWindowClosing` / `Closed` / 400ms 防抖；隐藏前 `NotifyHidden()` 落盘设置编辑） |
| `Services/StoreService.cs` | `StoreService` | `store.json` / `catalog.json` / `usage.json` 原子读写；`Changed` 事件；分组 CRUD；启动记录 |
| `Services/CatalogService.cs` | `CatalogService` | 候选优先的全量扫描；`Refresh()` / `IsStale(maxAge)`；`Remove(id)` / `GetRemovedApps()` / `Restore(id)` / `AddManual(path)`；黑名单/墓碑迁移与 store 引用迁移；内部 `_gate` 锁 |
| `Services/CatalogIdentity.cs` | `CatalogIdentity` | 规范化目标路径（环境变量/引号/短名/符号链接）、AUMID 判定、去重键、图标 token+时间戳、墓碑 DTO 复制 |
| `Services/CatalogReferenceMigrator.cs` | `CatalogReferenceIndex` / `CatalogReferenceMigrator` | 旧 exe id / `.lnk` 路径 / AUMID → 当前规范 id 索引；迁移 Dock / Groups / Aliases / AppOrder |
| `Services/CatalogCachePolicy.cs` | `CatalogCachePolicy` | 缓存过期策略：`ScannedAt`/版本/快捷方式/exe/图标 mtime；20s 轮询、5min 最大缓存时长 |
| `Services/DirectoryWatcherService.cs` | `DirectoryWatcherService` | 监听用户/公共开始菜单与桌面的 `*.lnk`；800ms 防抖；`Error`（缓冲溢出）也触发重扫；64KB 缓冲 |
| `Services/IconService.cs` | `IconService` | `EnsureIconAsync` / `GetCachedPath` / `PruneUnused` / `ClearCache`；文件图标 `SHDefExtractIconW` + `SHGetFileInfo`；打包应用 `aumid:` token → `PackageManager` → `AppListEntry.DisplayInfo.GetLogo`（PNG，裁透明边后归一到 128px）；v4 缓存键含路径/索引/尺寸/mtime/长度，打包应用含 AUMID+包版本 |
| `Services/IconSourceSpec.cs` | `IconSourceSpec` | 图标 token 契约 `path,index`（负索引=资源 ID）；兼容旧纯路径；解析快捷方式 `IconLocation` |
| `Services/LaunchService.cs` | `LaunchService` | 按 Kind 走 Packaged / Win32 / ShellExecute 三条启动路径，成功后写使用记录；`OpenInFileExplorer(entry)` 用 `SHParseDisplayName` + `SHOpenFolderAndSelectItems` 在资源管理器中定位（Win32 优先选中真实 exe，失效时回退 Path；Packaged 选中 `shell:AppsFolder\<AUMID>`；Url 返回 false） |
| `Services/HotkeyService.cs` | `HotkeyService` | 后台线程 RegisterHotKey(Alt+Shift+M)，持续 PeekMessage 消息循环 |
| `Services/DockLayoutService.cs` | `DockLayoutService` | Dock 永久置底（HWND_BOTTOM）+ 每秒重压；跳过任务栏/不抢焦点 |
| `Services/ThemeService.cs` | `ThemeService` | 广播 `ElementTheme`；运行期**不改** `Application.RequestedTheme`（WinUI 3 会挂起） |
| `Services/AppServices.cs` | `AppServices` | 容器；`ScanAsync()` 合并扫描（不重叠，期间请求追加一次）；图标缓存清理 |
| `ViewModels/MainViewModel.cs` | `MainViewModel` | 应用列表、搜索/分组过滤、持久化别名、固定 Dock、从启动台移除应用、目录变化时重载分组/导航（主题在 `App.ApplyTheme` + `SettingsView`）；`LaunchCommand` 调 `App.LaunchAppAsync`；成功且 `ui.closeLauncherAfterLaunch` 为 true 时 `App.CloseLibrary()`（仅启动台入口，Dock 启动不经此处） |
| `ViewModels/DockViewModel.cs` | `DockViewModel` | 固定项列表（按规范 Id/AUMID/Path 匹配目录并去重）、图标大小/间距、背景材质（Acrylic/Solid）与时钟显示、外观持久化、启动/打开启动台事件 |
| `Controls/AppIconView.xaml.cs` | `AppIconView` | 真图标/字形回退/失效角标；`DockStyle` 决定 Dock 磁贴样式 |
| `SettingsView.xaml/.cs` | `SettingsView` | 主窗口内嵌设置页（UserControl，和应用列表同级显示在右侧）：首页是 Windows 设置风格的分组条目（图标+标题/副标题+箭头，「查找设置」过滤）；五个详情页：外观 / 启动方式（含开机自启）/ Dock 外观 / 应用管理 / 关于与更新。`Activate(category)` / `Deactivate()` / `HandleBack()` 由 `MainPage.OpenSettings` 调用；滑杆 350ms 防抖保存 + 窗口隐藏前 `PersistPendingEdits()` |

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
- **图标缓存（v4，默认 128px）**：
  - `ShellLinkFactory` 用 `WScript.Shell` 读取目标/参数/工作目录/**IconLocation**（速度约 200ms/211 个链接）；AUMID 快捷方式回退 `Shell.Application` 的 `TargetParsingPath`。
  - catalog 的 `IconKey` 是 `IconSourceSpec` token：`有效图标路径,index`（自定义 `.ico`/dll 优先，否则目标 exe；负 index 是资源 ID，如 `imageres.dll,-114`）；旧数据纯路径按 index=0。`iconStamp` 记录有效图标文件 mtime。
  - `IconService` 的缓存键 v4 = `SHA256(v4|来源路径|索引|尺寸|mtimeTicks|文件长度|（.lnk 还含 lnk mtime/长度、解析目标路径+mtime+长度、有效图标路径+索引+mtime+长度）)[..16].png`；`GetCachedPath` 与 `EnsureIcon` 共用 `BuildRequest`，必定一致。**默认尺寸 `DefaultIconSize = 128`**（原来 48 在 150% DPI 下 48 DIP 需 72 物理像素，会被放大发糊）；`EnsureIconAsync` / `GetCachedPath` / `PruneUnused` 都走同一个默认值，改尺寸需三处一起改。
  - 提取（文件）：显式索引/自定义图标优先 `SHDefExtractIconW`，失败回退 `SHGetFileInfo`（不加 `SHGFI_ADDOVERLAYS`，无箭头）；`.lnk` 作为来源时会解析有效图标，目标 exe 更新也会换键。\n  - 提取（打包/系统应用）：`CatalogService.ScanStoreApps` 给仅来自 PackageManager 的行写 `IconKey = IconSourceSpec.CreatePackagedToken(aumid, packageVersion)`（`aumid:{AUMID}|v={ver}`，`IconStamp=0`，`CatalogCachePolicy` 跳过其文件校验）。`IconService.BuildRequest` 先识别 `aumid:` token，Key 含 AUMID+版本+尺寸；`IconSourceSpec.Parse` 对 `aumid:` 返回 default，避免 `TryGetTargetPath`/迁移器把它当 exe 路径。`TrySavePackagedLogo` 用 `PackageManager.FindPackagesForUser("", familyName)` → 匹配 `AppUserModelId` → `DisplayInfo.GetLogo(Size)` → `OpenReadAsync` 读 PNG，`SavePackagedLogo` 再 `FindOpaqueBounds` 裁掉包 Logo 自带的大片透明边并等比绘制到 128px（否则内容只占格子 40%，设置/记事本图标会很小）。
  - 更新流程：exe / `.ico` 被原地更新（mtime 或长度变化）或快捷方式 IconLocation 变化 → 目录过期/全量刷新 → UI 重载时 `GetCachedPath` 新键未命中 → `LoadIconsAsync` 生成新 PNG → 新缓存键生效；旧 PNG 由 `PruneUnused` 在刷新后清理。若文件内容变了但 mtime 与长度都不变，无法用该签名察觉（可删 `icons` 或调用 `ClearCache`）。
  - 缓存 PNG 被手动删除/损坏时，`GetCachedPath` 返回 null，`LoadIconsAsync` 会按当前键重新提取并生成；**文件内容变化但 mtime 与长度均不变是已知盲区**。
- **移除/恢复**：
  - `Remove(id)`：从 Apps 移除，把条目详情（名称/Path/TargetPath/IconKey/token/时间戳）存入 `removedApps` 墓碑，并把规范 Id 加入 `removed` 黑名单。
  - `RefreshCore` 先扫描全部候选，再把旧 `removed`（exe id / 旧 `.lnk` 路径 / AUMID）和旧 `removedApps` 按候选刷新为规范详情（旧版只有 id 的黑名单也会补出友好名称与真实路径），最后才按黑名单过滤；未匹配候选的旧 id 保留文件名友好名/占位并继续生效。
  - `Restore(id)`：在 `_gate` 内扫描候选 → 清除指向同一应用的所有黑名单别名/墓碑 → 复用候选重新 `RefreshCore` → 确认应用确实回到 Apps 才返回 `true`；未安装/快捷方式失效时回滚黑名单与墓碑并返回 `false`。支持旧版只有 id 的黑名单、已移除的手动项。
  - UI：设置页 `AppManagementPanel` →「已移除的应用」内联列表，显示友好名称/路径；点击「重新添加」在后台 `Task.Run(() => Catalog.Restore(id))`，忙碌期间仅该行显示“正在重新添加…”并禁用全部按钮，行内显示成功/失败状态，成功后 `App.NotifyCatalogChanged()` + 启动台/导航即时重载，失败保留行；弹窗打开期间订阅 `CatalogChanged` 实时重建。移除/恢复均会同步 Dock 等界面。

### 6.3 设置与窗口位置

- `store.json → ui`：`dockIconSize` / `dockSpacing` / `dockBackdrop`（Acrylic|Solid）/ `dockShowClock` / `launchOnDoubleClick` / `closeLauncherAfterLaunch`（默认 false）/ `dockX,Y` / `launcherX,Y` / `launcherWidth,launcherHeight`（全为物理像素；-1 = 未保存）。启动台**只保存窗口大小+位置**。
- Dock 拖拽结束立即 `SavePosition()`；启动台 `AppWindow.Changed`（`DidPositionChange || DidSizeChange`，仅 Restored 态）400ms 防抖写 `launcherX/Y/Width/Height`；隐藏复用的 `Closing` 与 `ExitApp` 也立即保存。
- `Store.Changed` → `StoreChanged` 事件 → Dock/启动台设置刷新；`CatalogChanged` → 列表刷新。
- 开机自启统一走 `StartupController`（SettingsView 与托盘菜单都能切换）：MSIX 用 `StartupTask`；未打包 exe 写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Mountain = "<exe>"`。登录后只显示 Dock。托盘切换后 `App.NotifyStartupStateChanged()` → DockWindow 刷新托盘勾选缓存、SettingsView 摘要刷新；`SettingsView.Activate` 每次进入都重新读取系统状态。

### 6.4 设置页与启动台布局

- **启动台（精简后）**：顶部是标题区（左侧 `ViewModel.HeaderTitle` 当前分组名/搜索词 + `HeaderSubtitle` 数量，右侧 330 DIP 定宽 `AutoSuggestBox`），不再是一条通栏搜索框；`MainViewModel.RefreshVisibleEntries` 末尾同步这两个 `[ObservableProperty]`（搜索时标题 `“词”的搜索结果`、副标题 `找到 N 个应用`）。左侧 NavigationView 列出分组 + Footer「新建分组」+ 内置「设置」（`IsSettingsVisible=True`，中文 Content/AutomationName 在 `MainPage_Loaded` 覆盖）。主题快捷按钮、设置齿轮、侧栏「已移除的应用」全部移入设置页；`ItemInvoked` 判断 `args.IsSettingsInvoked` 后调用 `OpenSettings(null)`：`LibraryView` 隐藏、`SettingsPane` 显示、内置设置项选中；`SelectionChanged` 中 `args.IsSettingsSelected` 直接返回（不改 ViewModel.SelectedNavId），点左侧任意分组则 `CloseSettingsPane()` 切回应用列表。设置页打开时若 `RebuildNavigationItems()` 由目录刷新触发，仍会把内置设置项选回（不丢设置页）。`OpenSettings(category)` 也是托盘/Dock「设置…」的入口（`App.ShowSettings(category)`；Dock 右键直接进 "dock" 详情）。
- **设置页（已内嵌，不再是 ContentDialog）**：`SettingsView` 是 `MainPage` 里 `NavigationView.Content` 的第二个子视图（与 `LibraryView` 同级，Visibility 切换，同窗口右侧直接显示）。**首页**：标题「设置」+ 说明 + `SettingsSearchBox`（按行文本过滤，空结果显示“没有找到匹配的设置”）+ 按「个性化 / 启动与 Dock / 应用 / 关于」分组的 `SettingsRowButtonStyle` 行（图标 + 15px 半粗标题 + 12px 次色副标题 + 右箭头 E76C；副标题实时显示主题 / 启动方式与开机自启 / Dock 参数 / 应用数量 / 版本）。**详情页**：`BackButton`（E72B「设置」）+ 28px 标题 + 副标题 + `ContentScrollViewer`，5 个面板 `AppearancePanel / LaunchPanel / DockPanel / AppManagementPanel / AboutPanel`（原对话框里的主题卡片、Dock 滑杆、应用管理等卡片迁入；`DockPanel` 只放 Dock 外观卡，`LaunchPanel` = 启动方式 + 启动应用后关闭启动台开关 + 开机自启）。`ShowCategory(index)` 按 0..4 切换面板与标题；`HandleBack()` 详情→首页；再按 Esc 由 `MainPage.OnKeyDown` 退回应用列表。切换主题调用 `App.ApplyTheme` + `ApplyThemeToView`（主窗口根元素 + SettingsRoot 同步 RequestedTheme）；启动方式、Dock 滑杆、背景材质与时钟开关在切换主题、刷新/添加/恢复应用前、离开设置页（`Deactivate`）或窗口隐藏前 `PersistPendingEdits`（幂等，仅变化写 store）；滑杆 ValueChanged 还起 350ms 防抖 `_pendingEditSaveTimer`。开机自启通过 `StartupTask` 并给出被用户/策略禁用时的提示；每次 `Activate` 都重新读取系统状态（托盘/任务管理器可能改过）。原 ContentDialog 的 `ShowAsync(XamlRoot)` / `_isOpen` 重入保护已删除。
- **Dock 外观（最新）**：Dock 是**直角矩形**（`DockCornerRadius=0`，无窗口 region），只有 Grid 最上层 `Height=1` 的底部 Border 用新 `DockBottomBorderBrush`（暗 #66FFFFFF / 浅 #4D000000，比原 separator 亮）横跨全宽，两端平直。上下内边距：`RootPadTop=4`、`RootPadBottom=12`（底部更大，给 hover 横线留空间），XAML StackPanel Margin `14,4,14,12`；`ApplyDockSize` 的 `heightDip = max(TileSize, clock?44) + RootPadTop + RootPadBottom + 4`（图标 48 时 102px@150%）。**背景材质三种**（`DockViewModel.DockBackdropMode`：`Acrylic` / `Solid` / `Transparent`，`UiSettingsDto.DockBackdrop` 字符串）：Acrylic = `DockAcrylicBackdrop` 挂在元素级 `BackdropElement`（SystemBackdropElement），GlassLayer+SolidLayer 均隐藏（玻璃层仅 `IsAcrylic` 可见，纯色层仅 `IsSolid` 可见）；Solid = 元素级亚克力仍在但被不透明 SolidLayer 盖住；Transparent = 清空 `BackdropElement.SystemBackdrop`、把 **Window 级** `SystemBackdrop` 设为 `DockTransparentBackdrop`（alpha=0 的 `Windows.UI.Composition.CompositionColorBrush`，通过 `Windows.UI.Composition.Compositor` + CoreMessaging `CreateDispatcherQueueController` 创建）并调用 `DwmEnableBlurBehindWindow`（`DWM_BB_ENABLE|DWM_BB_BLURREGION`，1x1 区域，无实际模糊）——这是 WinUI 3 真正透到桌面的必要条件（只设元素级透明 brush 或 null 会呈黑色）；切回 Acrylic/Solid 时 `SystemBackdrop=null` + 重新挂元素级亚克力 + `DwmEnableBlurBehindWindow(false)`。`UpdateBackdrop()` 由 ViewModel.PropertyChanged(DockBackdropMode) 驱动。**hover 指示**：`DockTileButtonStyle` 删掉 HoverLayer（PointerOver 不再显示任何磁贴），只留 PressedLayer；所有磁贴和启动台按钮加 `PointerEntered/Exited` → `Tile_PointerEntered` 用 `button.TransformToVisual(RootBorder).TransformPoint` 算出按钮中心，y = 按钮底 + 4（放在加大后的底部留白区，不贴图标下沿）；根部 `HoverIndicator` Border（`Width=ViewModel.HoverIndicatorWidth = round(clamp(IconRenderSize*0.5,12,28))`，Height=4，CornerRadius=2，AccentFillColorDefaultBrush，`TranslateTransform x:Name=HoverIndicatorTransform`）的 X 用 `DoubleAnimation(220ms, CubicEase EaseOut, EnableDependentAnimation=true)` 从上一个位置滑到新位置；`Tile_PointerExited` 起 220ms 的 `_hoverIndicatorHideTimer` 延时隐藏（期间进入别的磁贴就取消并滑过去），`OnHoverIndicatorHideTick` 停动画、Opacity=0。**磁贴/图标大小**：`DockViewModel.TileSize = IconSize`（按钮/命中区边长），`IconRenderSize = max(8, IconSize-8)`（图标绘制大小），`AppEntry.TileSize/IconRenderSize` 在 OnIconSizeChanged 与 Reload 里动态赋值；`DockWindow.ApplyDockSize` 宽高按 `ViewModel.TileSize` 计算，启动台按钮也用 `ViewModel.TileSize`。`TileMargin = ItemSpacing/2`；`RootPadH=14`、`BottomMargin=14`、`clockDip = DockShowClock ? 121 : 0`；`ClockWidget` 显示 `HH:mm` + `M月d日 周X`，Dock 内 10s DispatcherQueueTimer 本地刷新。设置页「背景材质」三选项 + 「显示时钟小组件」开关实时改 `DockViewModel.DockBackdropMode/DockShowClock` 并随 PersistPendingEdits 落盘。
- **应用管理**：顶部显示应用总数与上次扫描时间（监听 `App.CatalogChanged` 刷新）；「手动添加应用…」通过 WinRT `FileOpenPicker`（`InitializeWithWindow(App.WindowHandle)`）选程序/快捷方式/脚本/url/任意文件 → `CatalogService.AddManual` → `NotifyCatalogChanged`，InfoBar 区分新增/已存在/失败（手动项 `Manual=true`，重扫保留）；「立即刷新」调用 `App.RefreshCatalogAsync`，显示 ProgressRing 与成功/失败 InfoBar；「已移除的应用」为设置页内联列表（非嵌套 ContentDialog），复用 `GetRemovedApps` / `Restore` 的忙碌行/成功失败 InfoBar/`CatalogChanged` 实时重建逻辑。设置入口同时服务启动台内置设置项与 Dock/托盘「设置…」：`App.ShowSettings(category)` = `ShowLibrary()` + `MainWindow.ShowSettings` → `MainPage.OpenSettings(category)`（新建窗口也能同步打开；设置页已无 ContentDialog 重入问题）。
- **启动应用反馈**：所有启动入口统一走 `App.LaunchAppAsync(entry)`（先触发 `LaunchStarting`，`await Task.Delay(20)` 让 UI 渲染后调 `LaunchService.Launch`，再触发 `LaunchCompleted(entry, ok)`）。启动台 `MainPage` 用底部居中的 `LaunchInfoBar`（InfoBar：Informational → Success/Error，成功 2.2s / 失败 5s 自动关）；Dock 窗口不可见时 `DockWindow` 在磁贴上方弹 `Flyout`（启动后 `StoreChanged → DockViewModel.ReloadAll` 会重建按钮，所以 `LaunchFromDockAsync` 要等 80ms 再 `FindDockTileAnchor(entry)` 按 Id 找回新 Button；`ShouldConstrainToRootBounds=false` 才能浮到 Dock 窗口上方；1.8s/3.5s 自动收）。`MainViewModel.LaunchCommand` 现为 async `LaunchAsync`；`DockWindow.Tile_Click` 直接调 `LaunchFromDockAsync`（不再走 `DockViewModel.LaunchCommand`）。
- **已知 WinUI 标题栏 hover 残留**：点关闭按钮隐藏复用窗口后，鼠标已移开再打开，关闭按钮仍保持红色 hover，直到鼠标重新移入窗口。这是 Windows App SDK 的 ReunionCaptionControlsWindow 已知缺陷（microsoft-ui-xaml#10383，仍 open）；实测 WM_MOUSELEAVE / WM_MOUSEMOVE / SetWindowPos / 隐藏再显示 caption 子窗 / 最小化恢复都不能清除（只有真实鼠标移入才恢复），不是本项目代码可修的（保持框架行为，未加 hack）。
- **启动台侧边栏缩起状态**：\UiSettingsDto.SidebarCollapsed\（JSON \sidebarCollapsed\，默认 false=展开）。\MainPage\ 用 \RootNavigation.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, OnNavigationPaneOpenChanged)\ 监听汉堡按钮折叠/展开并写回 store；**恢复必须放在 \MainPage_Loaded\（构造期 NavigationView 应用模板会把 IsPaneOpen 重置为 true，且会误触发回调写回 expanded）**：\_sidebarStateRestored=false\ 时回调直接 return；Loaded 里 \ApplySavedSidebarState()\（\IsPaneOpen = !SidebarCollapsed\，带 \_applyingSidebarState\ 保护）后再置 \_sidebarStateRestored=true\。\DetachFromAppEvents\ 里 Unregister 回调。\n- **主题持久化**：`store.json → ui.theme` 存 `"System" | "Light" | "Dark"`；`App.ApplyTheme` 写入并广播，启动时读取。此前顶部主题按钮只在当前会话生效、重启回 System，现已修正。

## 7. 重要实现约定与坑

- **DPI 单位**：`AppWindow.Resize/Move/Position`、`DisplayArea.WorkArea` 是物理像素；XAML 的 `Width/Height/Margin` 是 DIP。Dock 尺寸用 DIP 计算后乘 scale。
- **x:Bind 默认 OneTime**：需要随设置变化的绑定必须写 `Mode=OneWay`（Dock 磁贴尺寸、启动台按钮字形、HeaderTitle/Subtitle 都踩过）。
- **标题栏按钮主题独立于 XAML**：`MainWindow` 的 `TitleBar` 控件跟随根元素 `RequestedTheme`，但系统绘制的最小化/最大化/关闭按钮由 `AppWindow.TitleBar.PreferredTheme` 决定。`MainWindow` 构造函数订阅根元素 `ActualThemeChanged`，按解析后的 `ActualTheme` 同步 `TitleBarTheme.Light/Dark`（Default=跟随系统 要用 ActualTheme，不能按请求值猜）；否则亮色模式下按钮仍是白色字形，白底白字看不清。
- **标题栏/材质**：无边框窗口上 Mica 会变黑；Dock 用 `DockAcrylicBackdrop`（真实 DWM 亚克力）+ 低 alpha 主题渐变（纯色模式换不透明渐变层），另有 `DockTransparentBackdrop`（纯透明：窗口级 alpha=0 CompositionBrush + DwmEnableBlurBehindWindow 1x1；必须走 `Windows.UI.Composition.Compositor`，WinUI 3 的 `ICompositionSupportsSystemBackdrop.SystemBackdrop` 属性就是 Windows.UI.Composition.CompositionBrush 类型；首次使用要先 P/Invoke `CreateDispatcherQueueController` 建 Windows.System.DispatcherQueue，纯 `new Compositor()` 会抛错）。`SetupWindow` 仍用 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND`（挡 DWM 圆角/阴影）、`DWMWA_BORDER_COLOR=COLOR_NONE` + 去 WS_BORDER。`GlassLayer`/`SolidLayer` 的 Visibility 由 `DockViewModel.GlassVisibility/SolidVisibility` x:Bind OneWay 控制：Acrylic 只 GlassLayer、Solid 只 SolidLayer、Transparent 两者都 Collapsed；`BackdropElement` 在 Acrylic/Solid 挂亚克力，Transparent 时清空并改用窗口级透明 backdrop。
- **Dock 置底**：`HWND_BOTTOM`，所以会被应用窗口盖住，这是预期；靠热键/托盘唤起启动台。
- **WinUI 事件顺序**：松手时先来一个 `IsLeftButtonPressed=false` 的 `PointerMoved`，不能在该分支清拖拽状态，否则 `SavePosition()` 不执行。
- **主题**：运行期修改 `Application.Current.RequestedTheme` 会挂起；只给窗口根元素设 `ElementTheme`，笔刷放在 `ThemeDictionaries`。
- **图标**：`IconService` 对文件用 Win32 `SHDefExtractIconW` + `SHGetFileInfo`（MSIX 下 WinRT StorageFile 访问 Program Files 会被拒），对 `aumid:` token 用 `PackageManager`/`AppListEntry.DisplayInfo.GetLogo` + 裁透明边；`GetCachedPath` 与 `EnsureIcon` 必须共用 `BuildRequest`，任何一侧单独改键规则都会导致“缓存永远不命中/串图”。自定义图标与负索引已纳入 token；`IconKey` 不再等同于 exe 路径，去重必须用 `TargetPath`。\n- **图标异步回填**：`MainViewModel.LoadIconsAsync` / `DockViewModel.LoadIconAsync` 生成缓存后给 `AppEntry.IconPath` 赋值（`[ObservableProperty]`）。`Controls/AppIconView` 现在订阅 `Entry.PropertyChanged`（`IconPath` / `IsValid` / `IconGlyph`）→ 回填后立即 `Update()` 换上真图标；不订阅的话首次生成（缓存被清空/新装/新装应用）时先显示字形回退，必须切换分组或搜索重建容器才会变。——这是“很多应用没有图标”的另一半根因。
- **目录版本**：`CatalogFile.CurrentVersion = 3` 且 `Refresh` 必须写 `Version=3`；`CatalogCachePolicy.IsStale` 对 `Version<3` 一律判过期（用于旧缓存一次性升级重扫），漏写会造成每 20s 全量扫描循环。
- **缓存失效边界**：`CatalogCachePolicy.IsPackaged` 只跳过 `Path` 为空的纯商店应用；AUMID 快捷方式（Kind=Packaged + Path=.lnk）仍需校验 Path/图标 mtime。`stamp==0` 表示扫描时已知缺失（如失效手动项），不能再触发“缺失→过期”，否则看门狗死循环。
- **store 迁移时序**：`RefreshCore` 在 `SaveCatalog` 之前完成 `CatalogReferenceMigrator` 并只在变化时保存 store；`CatalogChanged` 到达 UI 时，MainViewModel 必须同时重载 entries + Groups/Nav + aliases（只重载 entries 会表现为分组少项/别名消失）。
- **托盘**：H.NotifyIcon.WinUI 默认 `ContextMenuMode=PopupMenu` 会把 MenuFlyout 转成 Win32 原生菜单，只执行 `MenuFlyoutItem.Command`，**不会触发 `Click`**（旧托盘菜单项点了没反应的根因）。现在 TaskbarIcon `MenuActivation="None"`，`RightClickCommand = new RelayCommand(ShowTrayMenu)`，在代码里用 `H.NotifyIcon.Core.PopupMenu` 逐次构建原生菜单并挂 `Click`（`PopupMenu.Show` 阻塞 TrackPopupMenuEx，选中项 Click 在菜单关闭后执行）；`PopupMenuItem.Checked/Enabled` 来自缓存的 `StartupController` 状态（`_trayStartupEnabled/_trayStartupKnown`），`App.StartupStateChanged` 时刷新。不要再往 TaskbarIcon 上加 ContextFlyout + Click 的写法。
- **UI 自动化**：`winapp ui click/invoke --right` 前需要 `winapp ui focus -w <hwnd>`；截图优先 `winapp ui screenshot -w <hwnd> --focus`。

## 8. 常用操作指南

| 要做什么 | 去哪里改 |
|---|---|
| 加一个设置项 | `Data/PersistedModels.cs` 的 `UiSettingsDto` + `SettingsView.xaml/.cs` 对应详情面板加控件 + 保存时写 store（主题用 `App.ApplyTheme`，Dock/启动方式用 `PersistPendingEdits`）；若需新分类，在 `SettingsView.xaml` 首页加 `SettingsRowButtonStyle` 行并扩展 `CategoryKeys` / `ShowCategory` |
| 加一个应用数据源 | `CatalogService.Scan*` 里加扫描来源，并在 `CatalogIdentity.DedupeKey` 里定义身份；必要时扩展 `DirectoryWatcherService` 监听目录、`CatalogCachePolicy` 校验文件 |
| 改启动台列表/搜索 | `ViewModels/MainViewModel.cs` 的 `ReloadFromCatalog` / `RefreshVisibleEntries`；`MainPage.xaml` 的 GridView |
| 改 Dock 外观/磁贴 | `DockWindow.xaml` 的 `Grid.Resources`（`DockAcrylicBackgroundBrush`/`DockSolidBackgroundBrush`/`DockPressedBrush`/`DockBottomBorderBrush`、`DockTileButtonStyle`（PointerOver 无磁贴，仅 PressedLayer）、`HoverIndicator`、`ClockWidget`、底部 1px Border）+ `DockWindow.xaml.cs` 的 `ApplyDockSize` / `StartClock` / `ShowHoverIndicator` / `UpdateBackdrop` / `SetDwmTransparency`；`TileSize = IconSize`、`IconRenderSize = max(8, IconSize-8)`、`HoverIndicatorWidth` 在 `DockViewModel`，背景材质三选项在 `DockBackdropMode` 与 `DockTransparentBackdrop.cs`，新增开关放 `UiSettingsDto` + `DockViewModel` + `SettingsView` 的 DockPanel |
| 改托盘菜单 | `DockWindow.xaml` 的 `TaskbarIcon`（`MenuActivation="None"`，无 ContextFlyout）+ `DockWindow.xaml.cs` 的 `ShowTrayMenu()`（每次重建 `PopupMenu`，用 `CreateMenuItem(text, action)` 加项） |
| 手动添加/刷新/已移除应用 | `SettingsView.xaml` 的 `AppManagementPanel` + `SettingsView.xaml.cs` 的 `AddAppButton_Click` / `RefreshAppsButton_Click` / `RestoreRemovedAppAsync`；App 侧 `RefreshCatalogAsync` / `NotifyCatalogChanged` |
| 换应用图标 | `Assets/` 下全套资源（AppIcon.ico 多尺寸 + Square/Store/Wide/Splash） |
| 加开机自启 | manifest 的 `uap5:startupTask` + `SettingsView` 的 `StartupToggle_Toggled` / 托盘 `ToggleStartupFromTrayAsync`（都要 `App.NotifyStartupStateChanged()`） |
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
- 图标缓存默认 128px（`IconService.DefaultIconSize`）；`PruneUnused` 也按 128 计算活跃键（未来新增其它尺寸需同时扩展）。
- 商店应用图标：无 `.lnk` 的纯 PackageManager 行现在用 `aumid:` token → 包 Logo；有 AUMID 快捷方式的商店应用（如 ChatGPT）仍优先使用 `.lnk` 的 Shell 图标。
- 正式发布签名（SignPath / CA 证书）尚未接入，当前只有自签名开发证书。
- `ViewModels/MainPageViewModel.cs` 是未使用的遗留文件。

## 11. 版本更新通知与官网（2026-12-18 新增）

- **官网静态站**：`website/`（index.html/styles.css/main.js/version.json/assets/downloads + README 部署说明）。目标域名 `https://mountain.dxinfeng.top`；更新清单 `https://mountain.dxinfeng.top/version.json`；当前安装包在 `website/downloads/Mountain-Setup-2.1.1-x64.exe`（2026-12-20 已部署到 `/var/www/mountain`，HTTPS 可用；公网 HTTP 仍被腾讯 webblock 拦截，详见 `website/README.md`）。
- **version.json 字段**：`version`（新版本号）、`downloadUrl`（https；本机联调允许 `http://127.0.0.1`）、`sha256`（安装器校验用）、`notes`（弹窗显示的更新内容）、`publishedAt`（可选）。发布新版要同时改 csproj `<Version>` 与 `installer/Mountain.iss` 的 MyAppVersion。
- **UpdateService**（`Services/UpdateService.cs`，`AppServices.Updates`）：`CheckAsync(manual)` 读 `version.json`，版本号必须大于 `Assembly.GetName().Version`；`manual=false` 受两道限制：① `store.ui.updateNotifications` 为 true 才自动检查；② `update-state.json` 的 `lastCheckUnix` 距今不足 24h 直接 TooSoon（手动检查忽略 24h 与跳过版本）。无论成功失败都会写 lastCheckUnix。`SkipVersion(version)` 写 `skippedVersion`（只忽略这一个版本，新版本号仍提示）。`UpdateService.ManifestUrl` 可用环境变量 `MOUNTAIN_UPDATE_MANIFEST_URL` 覆盖（本机联调）。
- **触发**：`App.OnLaunched` 里 `ScheduleStartupUpdateCheck` → 8 秒后自动 CheckAsync（不阻塞启动，不轮询；重启才进入下一次判定，且 24h 内不会再次请求）。发现新版 → `ShowUpdateDialogAsync`：若启动台没开则临时 ShowLibrary，等待 XamlRoot → `UpdateDialog.ShowAsync`；选“稍后”后如果启动台是它打开的会 CloseLibrary。设置页现在不是 ContentDialog，自动检查弹窗可直接盖在设置页上；`UpdateDialog._isShowing` 防止两个更新弹窗并发。
- **UpdateDialog**（`UpdateDialog.cs`）：标题“发现新版本 vX”，显示当前→新版本、更新说明 ScrollViewer、CheckBox“不再接收此版本更新”、按钮“立即更新 / 稍后”。勾选框在两种选择下都会 `SkipVersion`（只对自动检查生效）。立即更新 → 进度 ContentDialog（无按钮）→ `DownloadInstallerAsync` 下载到 `%LOCALAPPDATA%\Mountain\updates\Mountain-Setup-<version>-x64.exe`，校验 sha256（不匹配删文件并报错）→ **启动隐藏 PowerShell 助手** 等当前进程退出后，静默执行安装器 `'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /RELAUNCH=1'`；当前 app 用 `DispatcherQueue.TryEnqueue(App.ExitApp)` 退出（不要直接 `Process.Start` 后马上 ExitApp：Inno 的 Restart Manager 与 Exit 同时关窗会造成 `0xc000027b` CoreMessagingXP 崩溃；`/RELAUNCH=1` 靠 Inno `[Code] RelaunchAfterUpdate` 在静默安装后重新启动）。失败时弹“更新失败”提示。
- **“关于与更新”详情页**（SettingsView）：App 图标（`MountainLogo.png` 外包 `Border Width=52 Height=52 CornerRadius=10 Background=White`，WinUI 3 Border 会把 Image 裁成圆角矩形）+ 版本 + “访问官网”（默认浏览器打开 `https://mountain.dxinfeng.top`）；ToggleSwitch“获取新版本通知”（`ui.updateNotifications`，默认 true，`PersistPendingEdits` 保存；关闭后只停自动检查）；“检查更新”按钮走 `CheckAsync(manual:true)`，发现更新时直接用设置页的 XamlRoot 调 `UpdateDialog.ShowAsync`（设置已内嵌，不再需要先关掉再弹窗）；`UpdateDialog` 内置 `_isShowing` Interlocked 门，自动/手动检查不会同时弹两个 ContentDialog。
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

## 14. 2.1.0 发布（2026-12-19）

- 版本：`csproj <Version>2.1.0</Version>`、AssemblyVersion/FileVersion=2.1.0.0、app.manifest 2.1.0.0、Package.appxmanifest Identity Version=2.1.0.0；`installer/Mountain.iss` MyAppVersion/VersionInfoVersion 同步；`SettingsView.xaml` 版本兜底与 `UpdateService` 版本兜底 → 2.1.0。
- 功能：设置内嵌 `SettingsView`（Windows 设置风格首页 + 查找设置 + 5 个详情页）；`sidebarCollapsed` 持久化；托盘改用 `PopupMenu` 自建菜单修 Click；打包应用图标 `aumid:` token → PackageManager.GetLogo → 裁透明边 → 128px v4 缓存，`AppIconView` 订阅 Entry.PropertyChanged 让异步图标即时刷新；关于页 `Assets/MountainLogo.png` 512px；Dock 三材质（Acrylic/Solid/Transparent，透明走窗口级 `DockTransparentBackdrop` + `DwmEnableBlurBehindWindow` 1x1），直角 + 底部高亮线，`RootPadTop=4/RootPadBottom=12`，hover 删除磁贴改 220ms 滑动小横线（宽随图标大小）；启动反馈 LaunchStarting/Completed → 启动台 InfoBar / Dock Flyout。
- 产物：`dist/Mountain-Setup-2.1.0-x64.exe`（67,273,030 bytes，SHA-256 `5C6F84B0D964CE8AFE34D21DBFB71B1A3A7BE0ACF1D83DE4A15AA6FE4066E1FD`，VersionInfo 2.1.0.0 / River Side）。注意 `MountainLogo.png` 必须带 `CopyToPublishDirectory=PreserveNewest`，否则 publish 时只复制 AppIcon.ico，关于页 Logo 在安装版里会变空白（本轮踩过并已修）。
- 官网：`website/version.json` / `releases.json.current` 2.1.0，size 67273030，sizeText 64.2 MB，SHA 同上，notes 共 8 条；`index.html` 静态兜底（版本/文件名/SHA/摘要/两处 notes/哈希缩写 `5c6f84b0…66e1fd`/大小）同步；`downloads/` 仅保留 2.1.0 EXE 并移除 2.0.1；archive 维持 7 经典版不动。重拍 `assets/launcher-dark.webp`、`settings-about.webp`、`dock-dark.webp`、`og-cover.jpg`，index 文案同步 Dock 直角/三材质/滑动横线、设置内嵌、窗口复用；`styles.css` 的 dock 图片框去掉圆角/边框。`README.md` 版本、大小、哈希、JSON 示例与说明同步。
- 校验：`verify_release.py --site website` → OK（version=2.1.0 archive=7 stable=6 preview=1）；本地 Playwright `visual_test.cjs` 通过（currentVersion=v2.1.0、currentSha 新 SHA、downloadHref 新文件名、releaseItems=7、console/page errors 0）；部署后线上下载完整重算 SHA 一致（67,273,030 bytes），旧 2.0.1 URL 404，archive 7 项均 200。HTTPS 正常；公网 HTTP 仍被腾讯上游拦截未变。
- 客户端实测（unpackaged 2.1.0）：关于页显示「版本 2.1.0 / 作者 River Side / 当前版本 v2.1.0」且有 Logo；实际点击 Dock 材质 → `store.json.ui.dockBackdrop=Transparent` 后透出壁纸。**升级后 Dock 看起来仍是玻璃**：不是包错，是 `%LOCALAPPDATA%\Mountain\store.json` 的旧 `dockBackdrop` 仍为 Acrylic（另一个 debug MSIX 的 LocalState 设置不会迁移）；在「设置 → Dock 外观 → 背景材质 → 纯透明」切换一次即可，发布验证时已为当前运行的 2.1.0 切到 Transparent。
- GitHub：提交 main + tag `v2.1.0`，Release `v2.1.0` 上传 `Mountain-Setup-2.1.0-x64.exe`（make_latest=true），下载资产回算 SHA 与 Release body 一致。

## 15. 启动台搜索内存泄漏二次修复并发布 2.1.1（2026-12-20）

- 现象复现（2.1.0 原逻辑、Debug x64 隔离副本、真实目录 161 项/115 个可见项）：Dock 常驻进程 warmup private 105.9 MB → 首次打开启动台 135.5 MB → 第一轮逐字搜索（8 个词，逐字符输入并清空）后强制 GC 263.1 MB → 第二/三/四轮分别 375.8 / 490.5 / 615.8 MB，结束 623.1 MB；托管堆仅 4.5→~40 MB。主要增长是 WinUI 原生/控件侧，.NET GC 无法回收。
- 根因 1：`AppIconView` 订阅长期存活的 `AppEntry.PropertyChanged`，控件离开视觉树时不退订；搜索时 `MainViewModel.RefreshVisibleEntries` 每个字符都 new 一个 `ObservableCollection` 并替换 `GridView.ItemsSource`，旧项容器/控件被整批丢弃，又被条目的强事件引用钉住，连同图标位图、视觉树一起累积。修复：`AppIconView` 只在 Loaded→Unloaded 期间订阅并退订，图标路径未变时复用 `BitmapImage`；`VisibleEntries` 保持同一实例，`SyncVisibleEntries` 用 Remove/Move/Insert 原地同步过滤结果，不再整批重建列表。
- 根因 2：即使修掉搜索路径，WinUI 3（Windows App SDK 2.7.2）关闭或隐藏复用含模板的窗口仍会在进程内残留原生资源：候选 UB 首轮 GC 151.9 MB，之后换回窗口每轮约 +10 MB；仅释放/重建 RootFrame 页面也不能归零（152.3→163.7→176.5→189.0 MB）。
- 架构修复：拆成“常驻 Dock 进程 + 短命启动台子进程”。`LauncherBridge` 用按 exe 路径/会话隔离的命名管道传 `show/settings:<分类>/toggle/close/update`；Dock 进程不再创建 `MainWindow`，首次需要时才启动同 exe 的 `--mountain-launcher` 子进程；启动台窗口真关闭→子进程 `Application.Exit` 整个退出，系统回收全部 WinUI 原生/图形资源。子进程只加载启动台所需服务，不建 Dock/托盘/热键/后台扫描。`DataChangeWatcher` 监听 `store.json/catalog.json` 双向联动设置预览、主题、目录刷新；`SettingsView` 在子进程中按 store 显示摘要并落盘，Dock 常驻进程据文件变化重读；托盘打开前重读开机自启状态。更新退出用特殊退出码带 Dock 一起退出，安装助手同时等待两个 PID；Dock 异常退出时子进程通过 owner PID 自动退出。
- 验证（最终代码等价隔离副本，`winapp run` 打包 Debug，数据拷贝自 `%LOCALAPPDATA%\Mountain`）：① 8 轮连续逐字搜索同一子进程：Private 首开 142.3 MB，各轮清空后 141.28 / 139.58 / 139.30 / 140.00 / 140.80 / 139.36 / 140.31 / 140.18 MB，最终手动 GC 144.59 MB，随后关闭退出；② 4 次独立打开→搜索→关闭：Dock 主机每次关闭后 109.67 / 109.26 / 109.24 / 109.78 MB，子进程每次彻底消失，下一次为新 PID；③ 最终版（含图标 Loaded 刷新/复用）3 轮复测见证据 `latest3-*`；④ 功能：Dock 启动台按钮只启动一个子进程，重复点不重复开；真实 `set-value` 搜索「微信」显示 1 项且内存 138.5→139.0 MB；子进程设置里 Dock 图标 56→60 后 store=60、常驻 Dock 窗口 1167x114→1221x120；切浅色主题后 Dock 截图哈希变化；关闭窗口后子进程退出、主机仍存活；重开为新 PID 且内存回到 138.4 MB；`toggle` 管道关闭子进程；强杀主机后子进程自动退出。
- 证据：`.workbuddy/verify/evidence/memory-isolation-20261220/`（baseline 旧逻辑、候选 U/UB/R/I、4 轮主/子进程日志、8 轮压力日志、Dock 主题前后截图）。隔离验证阶段使用拷贝数据；发布前已清理 `.profiling` 临时目录，真实用户数据/经典版安装未动。
- 2.1.1 发布：csproj / app.manifest / Package.appxmanifest / installer / SettingsView 兜底 / UpdateService 兜底与 `version.json` 全部 2.1.1；自包含未打包 publish 显式 `PublishTrimmed=false`、`PublishReadyToRun=false`。产物 `dist/Mountain-Setup-2.1.1-x64.exe`：67,268,172 字节（64.2 MB），SHA-256 `8F1FBEDB83C332C0EBC8C7AA322B1F601036033F00BD3260FC9D1DD9AE1D7116`，VersionInfo FileVersion 2.1.1.0 / ProductVersion 2.1.1 / River Side。
- 官网：`version.json` / `releases.current` 2.1.1，size 67268172，SHA 同上，notes 共 3 条；`downloads/` 根只保留 2.1.1 EXE，archive 仍为 7 个经典版。`index.html` 静态兜底全部同步（版本/文件名/SHA/缩写 `8f1fbedb…1d7116`/摘要/两处 notes/日期），`README.md` 同步。按用户要求重拍 `assets/dock-dark.webp` 为新 2.1.1 Dock 实机 1167×114 截图（19:45 / 12月20日 周日，新透明层合成 Windows 11 壁纸），同步 index 三处 img 尺寸；`assets/settings-about.webp` 换成 2.1.1 实机关于页（1901×1162，版本 2.1.1 / 作者 River Side / 当前版本 v2.1.1），`og-cover.jpg` 重生成为 1200×630（v2.1.1 + 新 Dock）。两张新图与 OG 图片 URL 在 `index.html` 加 `?v=2.1.1`（规避 assets 的 7 天缓存）并同步 settings-about 的 img width=1901。
- 发布校验：`verify_release.py --site website` OK（version=2.1.1 archive=7 stable=6 preview=1）；本地 Playwright `visual_test.cjs` 通过（currentVersion=v2.1.1、新 SHA、downloadHref=/downloads/Mountain-Setup-2.1.1-x64.exe、releaseItems=7、移动端 scrollWidth=390、errors=[]）。部署后线上 manifest/HEAD 一致，完整下载 67,268,172 字节重算 SHA 一致，旧 2.1.0 URL 404，7 个归档 HEAD 均 200；线上 Playwright 通过（currentVersion=v2.1.1、releaseItems=7、previewFilter=1、settingsImage=1901×1162、console/page/request errors=0）；HTTPS 正常，公网 HTTP 上游拦截未变。
- 正式 unpackaged 2.1.1 客户端实测：Dock 按钮打开启动台子进程；设置关于页 `winapp ui search` 命中“版本 2.1.1 / 作者 River Side / 当前版本 v2.1.1”，点“检查更新”显示“当前已是最新版本 v2.1.1。”；关闭子窗口后子进程退出，仅 Dock 主机保留；测试用自己 PID 已停，用户旧的 2.1.0 进程与经典版未动。
- GitHub：提交 main + tag `v2.1.1`，Release `v2.1.1` 上传 `Mountain-Setup-2.1.1-x64.exe`（make_latest=true），下载资产回算 SHA 与 Release body 一致。

## 16. 启动台右键定位 / 启动后关闭启动台 / 关于图标圆角（2026-12-26）

- **右键「从文件夹中打开」**（`MainPage.BuildContextMenu` → `LaunchService.OpenInFileExplorer(entry)`）：Win32 先选真实目标 exe（`AppEntry.Id` 是规范化小写目标路径），exe 不存在再退回 `.lnk`/脚本/文件夹；Packaged 用 `SHParseDisplayName("shell:AppsFolder\\<AUMID>")` + `SHOpenFolderAndSelectItems(pidl,0,0,0)` 在 Applications 虚拟文件夹中选中（失败退回 .lnk / 打开 AppsFolder）；Url 不显示该项。`NativeMethods` 新增 `SHParseDisplayName` / `ILFree` / `SHOpenFolderAndSelectItems`。失败时启动台底部 InfoBar 显示「无法打开文件位置」。
- **设置 → 启动方式 →「启动应用后关闭启动台」**：`UiSettingsDto.CloseLauncherAfterLaunch`（JSON `closeLauncherAfterLaunch`，默认 false）→ `LaunchPanel` 新 `CloseLauncherAfterLaunchToggle`（`CloseLauncherAfterLaunchToggle_Toggled` → `PersistPendingEdits` 立即写 store）；`MainViewModel.LaunchAsync` 在 `App.LaunchAppAsync(entry)` 返回 true 且 store 值为 true 时 `App.CloseLibrary()`（关闭启动台短命子进程；Dock 磁贴启动不走这里）。首页启动方式摘要追加「· 启动后关闭启动台」。
- **关于页 Mountain 图标圆角**：`SettingsView.xaml` 的 `Image` 改由 `Border Width=52 Height=52 CornerRadius=10 Background=White` 包裹，WinUI 3 Border 会裁剪子 Image 的四角（WinUI `RectangleGeometry` 没有 RadiusX/RadiusY，不能照 WPF 写 Clip）。
- 验证（`.workbuddy/verify/publish-test` 自包含 publish + `--mountain-launcher --initial show`，临时改动后已把 store.json 还原）：右键菜单出现「从文件夹中打开」；Win32（Mountain → `E:\software\mountain\Mountain\Mountain.exe`）在 Explorer 中选中；Packaged（ChatGPT → Applications 文件夹选中 `OpenAI.Codex_2p2nqsd0c76g0!App`）；开关开 → store `closeLauncherAfterLaunch=true`、摘要更新 → 右键「启动」计算器后启动台子进程退出（CalculatorApp 已关）；关于页截图确认圆角。证据 `.workbuddy/verify/evidence-20261226/`。

## 17. 2.2.0 发布（2026-12-26）

- **版本元数据**：csproj `<Version>2.2.0</Version>`、`AssemblyVersion`/`FileVersion=2.2.0.0`、`InformationalVersion=2.2.0`；`app.manifest` 2.2.0.0；`Package.appxmanifest` Identity Version 2.2.0.0；`installer/Mountain.iss` MyAppVersion 2.2.0 / OutputBaseFilename `Mountain-Setup-2.2.0-x64` / VersionInfoVersion 2.2.0.0；`SettingsView.xaml` 兜底「版本 2.2.0 / 当前版本 v2.2.0」；`UpdateService` 兜底 `2.2.0`。作者/Publisher 仍为 River Side，未改。
- **本版功能**：① 启动台应用右键菜单新增「从文件夹中打开」→ `LaunchService.OpenInFileExplorer`（`SHParseDisplayName` + `SHOpenFolderAndSelectItems`：Win32 选中目标 exe / 回退入口文件，Packaged 选中 `shell:AppsFolder\<AUMID>`，Url 无此项，失败时 InfoBar 提示）；② 设置 → 启动方式新增「启动应用后关闭启动台」→ `UiSettingsDto.CloseLauncherAfterLaunch`（JSON `closeLauncherAfterLaunch`，默认 false）、`CloseLauncherAfterLaunchToggle`、`PersistPendingEdits` 立即写 store；`MainViewModel.LaunchAsync` 仅在 `App.LaunchAppAsync(entry)` 成功且 store 值为 true 时 `App.CloseLibrary()`（Dock 启动不走这边）；首页启动方式摘要追加「· 启动后关闭启动台」；③ 「关于与更新」的 Mountain 图标由 `Border Width=52 Height=52 CornerRadius=10 Background=White` 包裹裁成圆角矩形（WinUI 3 Border 会裁剪 Image 子元素；WinUI `RectangleGeometry` 无 RadiusX/RadiusY）。
- **仓库主页 README**：核心仓库根新增 `README.md`（项目介绍、功能、2.2.0 下载表与 SHA-256、使用、从源码构建、目录结构、作者），源码中的相对路径图片引用 `website/assets/...`；这是 WinUI 3 重写后根目录的第一个 README。
- **产物**：`dist/Mountain-Setup-2.2.0-x64.exe`：67,272,690 字节（64.2 MB），SHA-256 `6E92E270EEE560F201C920C990C714EFD910D3BD72B12A7D4EA03C7F80C134E6`，VersionInfo FileVersion 2.2.0.0 / ProductVersion 2.2.0 / CompanyName River Side；自包含未打包 publish 显式 `-p:PublishTrimmed=false -p:PublishReadyToRun=false`。
- **官网**：`website/version.json` 与 `website/releases.json` current → 2.2.0（date 2026-12-26，size 67272690，sizeText 64.2 MB，SHA 同上，notes 3 条，archive 7 个经典版未动）；`index.html` 全部 2.2.0 / 新 SHA / `6e92e270…c134e6` / 2026-12-26 / 两处 `data-current-notes` 同步；`sitemap.xml` lastmod → 2026-12-26；`website/README.md` 同步；`assets/settings-about.webp` 用 2.2.0 实机截图重拍（1902×1162，关于页圆角 Logo + 版本 2.2.0，Pillow quality=86；index 的 img width 同步 1902）；`assets/og-cover.jpg` 由 `website/_preview/og.html` + Playwright 重生成 1200×630（立即下载 v2.2.0），模板留存 `.workbuddy/site-build/og-template.html`；`downloads/` 根只留 2.2.0 EXE，archive 7 个经典版不变；旧 WinUI EXE URL（2.1.1、1.0.0.0）线上已 404。
- **校验**：`verify_release.py --site website` OK（version=2.2.0 archive=7 stable=6 preview=1）；本地 `visual_test.cjs`：errors=0、releaseItems=7、currentVersion=v2.2.0、currentSha/剪贴板一致、downloadHref=/downloads/Mountain-Setup-2.2.0-x64.exe、filterPreview=1、filterStable=6、mobile scrollWidth=390、reduced-motion 通过（lazy 的 settings 图未滚到 + 装饰性 overflow 与 2.1.1 基线一致）；部署后 `verify_online_220.py`：清单/HTML 一致、新 EXE HEAD 200 Content-Length 67272690、旧 WinUI 404、7 个归档 HEAD 200、完整下载重算 SHA 一致（187.5s）；线上 Playwright：console/page/request errors=0、currentVersion=v2.2.0、releaseItems=7、firstRelease=v1.4.0-preview.1、预览筛选 1、移动端 scrollWidth=390、隐私页 200。
- **客户端实测**：发布版 `dist\publish-unpackaged\win-x64-clean\Mountain.exe` 用 `winapp ui send-keys alt+shift+m --via send-input` 打开启动台；设置 → 关于与更新命中「版本 2.2.0 / 作者 River Side / 当前版本 v2.2.0」并截图；点「检查更新」4s 后显示「当前已是最新版本 v2.2.0。」；只停了本次测试的两个 PID。测试前已卸载旧的开发 MSIX 注册（`DC577CC7-ED60-47BF-848A-A9E5F894D506_2.1.1.0_x64__cj5w1zqassbce`）。证据 `.workbuddy/site-preview/`（ui-next-about*.png、local-visual-test-2.2.0.json、online-test-2.2.0.json 等）。
- **GitHub**：`main` + tag `v2.2.0` 推送；Release `v2.2.0` 上传 `Mountain-Setup-2.2.0-x64.exe`（make_latest=true）；根 `README.md` 随 main 推送（远端此前只有 website/README.md）。
