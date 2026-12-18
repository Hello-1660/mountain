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
| 测试 | 仓库里没有单元测试；验证靠 `dotnet run` + `winapp ui` / 截屏 |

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
    ├── DockWindow.xaml/.cs  Dock 窗口、托盘菜单、拖拽、主题化样式、启动逻辑
    ├── SettingsDialog.cs    统一设置对话框（启动方式 / 图标大小间距 / 开机自启）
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
3. `Services/CatalogService.cs` — 应用源扫描、去重、移除/恢复。
4. `MainPage.xaml.cs` + `ViewModels/MainViewModel.cs` — 启动台主交互。
5. `DockWindow.xaml.cs` + `ViewModels/DockViewModel.cs` — Dock 常驻、拖拽/置底、磁贴。
6. `Services/StoreService.cs` + `Data/PersistedModels.cs` — 持久化 schema 与读写。
7. `Services/IconService.cs` + `Interop/ShellLink.cs` — 图标提取与缓存。
8. `App.xaml`/`DockWindow.xaml` 的资源字典 — 主题、hover、字体。
9. `Package.appxmanifest` / `Mountain.csproj` / `AGENTS.md` — 打包与工具链。

## 5. 关键类型速查

| 文件 | 类型 | 职责 |
|---|---|---|
| `App.xaml.cs` | `App` | 静态 `Services` / `Window` / `Dock`；`CatalogChanged` / `StoreChanged`；`ShowLibrary` / `HideLibrary` / `ToggleLibrary` / `ExitApp`；启动台位置保存 |
| `Services/StoreService.cs` | `StoreService` | `store.json` / `catalog.json` / `usage.json` 原子读写；`Changed` 事件；分组 CRUD；启动记录 |
| `Services/CatalogService.cs` | `CatalogService` | `Refresh()` 全量扫描（快捷方式 + PackageManager）；`Apps`；`Remove(id)` / `GetRemovedApps()` / `Restore(id)` / `AddManual(path)`；内部 `_gate` 锁 |
| `Services/DirectoryWatcherService.cs` | `DirectoryWatcherService` | 监听用户/公共开始菜单、用户/公共桌面的 `*.lnk`，800ms 节流触发 `Changed` |
| `Services/IconService.cs` | `IconService` | `EnsureIconAsync` / `GetCachedPath` / `ClearCache`；SHGetFileInfo 提图标，缓存键=路径+修改时间+尺寸 |
| `Services/LaunchService.cs` | `LaunchService` | 按 Kind 走 Packaged / Win32 / ShellExecute 三条启动路径，成功后写使用记录 |
| `Services/HotkeyService.cs` | `HotkeyService` | 后台线程 RegisterHotKey(Alt+Shift+M)，持续 PeekMessage 消息循环 |
| `Services/DockLayoutService.cs` | `DockLayoutService` | Dock 永久置底（HWND_BOTTOM）+ 每秒重压；跳过任务栏/不抢焦点 |
| `Services/ThemeService.cs` | `ThemeService` | 广播 `ElementTheme`；运行期**不改** `Application.RequestedTheme`（WinUI 3 会挂起） |
| `ViewModels/MainViewModel.cs` | `MainViewModel` | 应用列表、搜索/分组过滤、别名、固定 Dock、移除/恢复启动台应用、主题命令 |
| `ViewModels/DockViewModel.cs` | `DockViewModel` | 固定项列表、图标大小/间距、外观持久化、启动/打开启动台事件 |
| `Controls/AppIconView.xaml.cs` | `AppIconView` | 真图标/字形回退/失效角标；`DockStyle` 决定 Dock 磁贴样式 |
| `SettingsDialog.cs` | `SettingsDialog` | 启动方式、Dock 图标大小/间距、开机自启开关 |

## 6. 关键数据流

### 6.1 启动

```
App.OnLaunched
  ├─ Services = new AppServices()  (Store.Changed -> DispatcherQueue -> StoreChanged)
  ├─ MainWindow 创建并立即 Hide（启动只显示 Dock）
  ├─ Dock = new DockWindow() → ShowDock()（永久置底）
  ├─ HotkeyService.Start()（Alt+Shift+M）
  └─ ScanAndNotifyAsync() → CatalogService.Refresh() → SaveCatalog → CatalogChanged → MainViewModel/DockViewModel 重载
```

用户点 Dock 启动台按钮 / 托盘 / 热键 → `ShowLibrary()`：首次显示时恢复 `launcherX/Y`，显示并激活。

### 6.2 应用源（catalog）如何更新（重要）

- **全量重建，不是增量**：`CatalogService.Refresh()` 每次扫描桌面 + 开始菜单（用户/公共）+ `.lnk` + `PackageManager` 商店应用，保留 `Manual` 项，去重过滤后写回 `catalog.json`，并触发 `CatalogChanged`。
- **触发时机**：应用启动；`DirectoryWatcherService` 检测到 `*.lnk` 新建/删除/重命名/修改（用户/公共开始菜单 + 用户/公共桌面，800ms 节流）；调用 `Catalog.Refresh()` 的其他显式操作。
- **去重**：按 AUMID；否则按**目标 exe**（`IconKey` 或 `Id`）规范化小写，而不是按 `.lnk` 路径——多个快捷方式指向同一 exe 只保留一条（优先级：桌面 > 开始菜单 > PackageManager > 手动添加）。
- **应用换了位置**：旧 `.lnk` 目标失效会被跳过；新位置的 `.lnk` 被监听捕获后下一次全量扫描加入。没有 `.lnk` 变动的 exe 移动不会自动感知。
- **新增/删除应用**：对应的 `.lnk` 增删改触发监听 → 全量重建；商店应用的安装/卸载没有独立监听，通常在下次扫描时更新。
- **图标更新**：`IconService` 缓存键 = `SHA256(sourcePath|LastWriteTimeUtc|size|v2)[..16]`。exe 被更新（修改时间变化）后 `GetCachedPath` 返回 null → `LoadIconsAsync` 重新提取 PNG；旧 PNG 不会自动删除（`ClearCache()` 手动清）。图标来源优先解析 `.lnk` 的真实目标 exe，避免快捷方式小箭头。
- **移除/恢复**：`Remove(id)` 把条目移到 `catalog.removedApps` 并把 id 加入 `catalog.removed` 黑名单；`Refresh()` 会过滤黑名单；MainPage 侧栏「已移除的应用」可查看并 `Restore(id)` 恢复（清黑名单、重新校验路径有效性、放回 Apps）。

### 6.3 设置与窗口位置

- `store.json → ui`：`dockIconSize` / `dockSpacing` / `launchOnDoubleClick` / `dockX,Y` / `launcherX,Y`（位置均为物理像素，-1 = 未手动移动）。
- Dock 拖拽结束立即 `SavePosition()`；启动台移动后 `AppWindow.Changed` 400ms 防抖写 `launcherX/Y`；关闭/退出也都保存。
- `Store.Changed` → `StoreChanged` 事件 → Dock/启动台设置刷新；`CatalogChanged` → 列表刷新。
- 开机自启由 MSIX `StartupTask` 控制（SettingsDialog 与托盘菜单都能切换），登录后只显示 Dock。

## 7. 重要实现约定与坑

- **DPI 单位**：`AppWindow.Resize/Move/Position`、`DisplayArea.WorkArea` 是物理像素；XAML 的 `Width/Height/Margin` 是 DIP。Dock 尺寸用 DIP 计算后乘 scale。
- **x:Bind 默认 OneTime**：需要随设置变化的绑定必须写 `Mode=OneWay`（Dock 磁贴尺寸、启动台按钮字形都踩过）。
- **标题栏**：无边框窗口上 Mica 会变黑；Dock 用 `DesktopAcrylicBackdrop` + 主题渐变；去掉 `WS_BORDER` + DWM border color 才能没有 1px 白线。
- **Dock 置底**：`HWND_BOTTOM`，所以会被应用窗口盖住，这是预期；靠热键/托盘唤起启动台。
- **WinUI 事件顺序**：松手时先来一个 `IsLeftButtonPressed=false` 的 `PointerMoved`，不能在该分支清拖拽状态，否则 `SavePosition()` 不执行。
- **主题**：运行期修改 `Application.Current.RequestedTheme` 会挂起；只给窗口根元素设 `ElementTheme`，笔刷放在 `ThemeDictionaries`。
- **图标**：`IconService` 用 Win32 `SHGetFileInfo`（MSIX 下 WinRT StorageFile 访问 Program Files 会被拒）；`GetCachedPath` 与 `EnsureIcon` 的键规则必须一致。
- **托盘**：`ToggleMenuFlyoutItem` 状态在 `TrayMenu_Opening` 里异步查 StartupTask；托盘菜单的 Popup 不在主窗口树里，注意自动化时 `-w` 选对窗口。
- **UI 自动化**：`winapp ui click/invoke --right` 前需要 `winapp ui focus -w <hwnd>`；截图优先 `winapp ui screenshot -w <hwnd> --focus`。

## 8. 常用操作指南

| 要做什么 | 去哪里改 |
|---|---|
| 加一个设置项 | `Data/PersistedModels.cs` 的 `UiSettingsDto` + `SettingsDialog.cs` 加控件 + 保存时写 store |
| 加一个应用数据源 | `CatalogService.Refresh()` 里加扫描来源，并在 `DeduplicateAndFilter` 里定义去重键；必要时扩展 `DirectoryWatcherService` 监听目录 |
| 改启动台列表/搜索 | `ViewModels/MainViewModel.cs` 的 `ReloadFromCatalog` / `RefreshVisibleEntries`；`MainPage.xaml` 的 GridView |
| 改 Dock 外观/磁贴 | `DockWindow.xaml` 的 `Grid.Resources`（主题字典、`DockTileButtonStyle`）+ `DockWindow.xaml.cs` 的 `ApplyDockSize` |
| 改托盘菜单 | `DockWindow.xaml` 的 `TaskbarIcon.ContextFlyout` + `DockWindow.xaml.cs` 的 `Tray*` 处理器 |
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

- 商店应用（PackageManager）没有独立监听，安装/卸载通常下次扫描才更新。
- exe 本体被替换但 `.lnk` 没变时，图标在新缓存键下重取，但列表刷新仍依赖下一次扫描/重启。
- 旧图标 PNG 不自动清理，需要 `IconService.ClearCache()`。
- 正式发布签名（SignPath / CA 证书）尚未接入，当前只有自签名开发证书。
- `ViewModels/MainPageViewModel.cs` 是未使用的遗留文件。
