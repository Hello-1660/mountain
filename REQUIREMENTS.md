# Mountain 启动器 · 重写需求文档

> 版本：v2.0（新项目起点，待用户修订后开工）
> 日期：2026-12-17
> 说明：这是 WinUI 3 重写版的需求基线。你直接修改本文档，改完即可开工。
> 旧代码（Tauri 2 + React + Rust）已整体归档，不在本分支保留。

---

## 0. 一句话目标

把 Mountain 从 Tauri 2 + React + Rust 双窗口启动器，用 **C# + WinUI 3（Windows App SDK）+ .NET 10** 完全重写；UI 采用 Windows 11 原生 Fluent 风格，完整适配亮色 / 暗色 / 跟随系统三种主题；在保留核心能力的前提下砍掉边缘功能。

---

## 1. 已定技术决策

| 项 | 决策 |
|---|---|
| UI 框架 | **WinUI 3**（Windows App SDK 2.7.x，官方原生 Fluent） |
| 语言 / 运行时 | C# + **.NET 10 LTS** |
| 架构 | MVVM（`CommunityToolkit.Mvvm`）+ 依赖注入 |
| 系统托盘 | `H.NotifyIcon.WinUI`（MIT，社区标配） |
| 全局热键 | Win32 `RegisterHotKey` P/Invoke |
| 窗口置底 / Dock 无边框 | `AppWindow` + Win32 interop（`SetWindowPos` / `SetWindowLongPtr`） |
| 拖拽排序 | `ListView` 原生 `CanReorderItems`（官方控件） |
| 开机自启 | MSIX `StartupTask`（打包层，与 UI 框架无关） |
| 打包 / 签名 | MSIX + SignPath Foundation（开源签名，沿用现有政策） |
| 应用内自更新 | **砍掉**，由 MSIX 分发渠道承担 |
| 主题 | 亮色 / 暗色 / 跟随系统，主题令牌统一，禁止硬编码颜色 |

### 为什么不用其它方案

- **Qt + FluentUI Pro**（曾考虑）：第三方仿 Fluent、C++/QML 非 C#、Pro 版付费、需打包 Qt 运行时——三项全占，已放弃。
- **WPF + Wpf.Ui**：仍是 C#，系统功能更省心，但 Fluent 观感靠社区库高仿、主题需手动切；相比 WinUI 3 的"官方原生 + 框架级主题"不占优。

### 官方控件覆盖（已核实，无需第三方 UI 库）

`NavigationView`（分组导航）、`AutoSuggestBox`/`TextBox`（搜索）、`ListView`/`GridView`/`ItemsView`（应用列表）、`MenuFlyout`（右键菜单）、`SplitView`/`InfoBar`（详情/状态）、`ToggleSwitch`（设置开关）、`TitleBar`、`TeachingTip`、`CommandBar` —— 启动台所需控件全部为官方内置，同一套 Fluent 语言，不会视觉割裂。

---

## 2. 功能范围

### 2.1 核心必留（产品定义，不可砍）

- **应用扫描**：桌面 / 公共桌面 / 当前用户开始菜单 / 所有用户开始菜单的 `.lnk`；去重（目标路径 + 快捷方式路径，桌面优先）；黑名单；图标提取与缓存；手动添加（exe/lnk/cmd/ps1 等）
- **启动行为**：优先用 `.lnk` 启动以保留参数和工作目录；失败回退 `ShellExecute`；每次启动记录时间与次数
- **Dock**：常驻、置底、不抢焦点、跳过任务栏、宽度自适应；单击启动；磁贴顺序持久化；拖动窗口；打开启动台
- **启动台**：搜索（名称/别名/路径）、范围切换、分组浏览、网格/列表视图、详情面板、右键菜单
- **组织**：全部/便捷/最近/最多/自定义分组；固定到 Dock；别名；拖拽排序（原生实现）
- **使用记录**：最近使用（上限 40）、启动最多（按累计次数）；可隐藏入口但继续记录
- **系统集成**：全局热键 `Alt+Shift+M` 呼出、托盘三项菜单、开机自启（登录后只显示 Dock）
- **主题**：亮色 / 暗色 / 跟随系统（新增）

### 2.2 已砍掉的功能

| 功能 | 原因 |
|---|---|
| 应用内检查更新 / 下载 / 静默安装 | MSIX 分发后不再需要，砍掉整套 GitHub API + 提权安装逻辑 |
| 网格 / 列表双视图切换 | 收敛为单一高密度视图（**待确认：保留哪种**） |
| Dock 磁贴邻近放大、启动反馈动画 | macOS 式效果与 Win11 原生语言冲突 |
| 使用记录 `Ctrl+点击` 多选 / 批量删除 | 简化为单条删除 + 清空（带确认） |
| 详情面板的文件元数据 / 复制路径 | 只留启动 / 固定 / 入组 / 别名四个动作 |
| 自绘标题栏 + 最大化按钮 | 改用 `TitleBar` 控件 + Mica 延伸 |

### 2.3 待你确认

- 别名是否保留？（增加详情面板与搜索复杂度，但属用户资产）
- 使用记录是否保留？（隐私考量 + 状态管理成本）
- 拖拽排序是否保留？（用户资产，原生实现成本不高）
- 「启动最多」入口是否保留？
- 网格 / 列表二选一，保留哪个？
- 最低支持系统：仅 Win11，还是 Win10 1809+？

---

## 3. 视觉与交互

- **材质**：启动台用 Mica，Dock 用 Acrylic / 透明
- **字体**：Segoe UI Variable（中文回退 Microsoft YaHei UI，等宽数字 Cascadia Mono）
- **配方**：按微软官方《构建新式 WinUI 3 桌面应用》的标准组合——Mica 背景 + 自定义标题栏 + NavigationView + InfoBar
- **明暗主题**：`RequestedTheme = Default` 跟随系统，显式选择时设 Light/Dark；`ActualTheme` 变化时联动托盘图标与 Dock；全部颜色走 `ThemeDictionaries` 令牌
- **交互**：键盘全程可达（`Ctrl+K` 聚焦搜索、`↑↓` 选择、`Enter` 启动、`Esc` 逐层关闭、`Alt+Shift+M` 呼出）

---

## 4. 数据与迁移

- 沿用 JSON 存储：Dock / 分组 / 别名 / 显示开关 / 应用顺序 → `store.json`；扫描结果 / 黑名单 → `catalog.json`；使用记录 → `usage.json`；图标 → `icons/`；窗口位置 → `window-state.json`
- 新路径：`%LOCALAPPDATA%\Mountain\`
- 实现 `LegacyMigrator`：首次启动读取旧目录（`%APPDATA%\com.mountain.launcher`），转换为新模型；迁移是一次性、可回滚的（保留旧文件备份）
- Schema 版本号 + 迁移链；损坏文件兜底默认值

---

## 5. 项目结构（建议）

```
Mountain.sln
└── src/Mountain/
    ├── App.xaml / App.xaml.cs           # 启动、DI、主题初始化
    ├── MainWindow.xaml                  # 启动台
    ├── DockWindow.xaml                  # 常驻 Dock（Win32 interop）
    ├── Models/  ViewModels/  Views/
    ├── Services/
    │   ├── CatalogService / LaunchService / IconService
    │   ├── UsageService / StoreService
    │   ├── HotkeyService / TrayService / ThemeService
    ├── Interop/                         # Win32 P/Invoke 封装
    ├── Data/                            # JSON 仓储 + LegacyMigrator
    └── Resources/                       # ThemeDictionaries / 图标 / 文案
```

---

## 6. 实施路线

| 阶段 | 内容 | 验收点 |
|---|---|---|
| P0 地基 | 脚手架、DI、MVVM、数据模型、JSON 仓储、LegacyMigrator、托盘/热键/置底技术验证 spike | 旧数据能导入；托盘、热键、置底三项验证通过 |
| P1 启动台 | NavigationView / 搜索 / 列表 / 详情 / 设置骨架、明暗主题令牌 | `Ctrl+K → 输入 → 启动` 全链路；明暗切换正确 |
| P2 Dock + 系统集成 | Dock interop、托盘菜单、全局热键、自启、窗口位置 | 置底不抢焦点；热键唤出；托盘三项可用 |
| P3 原生视觉打磨 | Mica / Acrylic、Fluent 细节、主题图标、DPI 回归 | 两主题 × 三档 DPI 截图回归，对比度达标 |
| P4 打包发布 | MSIX 打包、SignPath 签名、安装/升级/卸载验证 | 干净机器安装可跑，自启正常，卸载无残留 |

---

## 7. 验收清单

- [ ] 首次启动自动扫描，四个来源生效，重复项去重，黑名单有效
- [ ] 点击 / 键盘 / 右键 / 详情均可启动应用，`.lnk` 参数保留
- [ ] 搜索命中名称/别名/路径，范围切换正确
- [ ] 分组新建/重命名/删除、固定/移出、拖拽排序均持久化
- [ ] 最近/最多即时更新，40 条上限，隐藏入口不影响统计
- [ ] 托盘三项、`Alt+Shift+M`、窗口动作、`Esc` 关闭层级全部正确
- [ ] 重启后 Dock 顺序、分组、别名、视图偏好、窗口位置全部恢复
- [ ] 亮/暗/跟随系统三模式切换正确，无硬编码颜色，对比度达标
- [ ] 旧版用户数据成功迁移且可回滚
- [ ] 125% / 150% / 200% DPI 下界面无错位
- [ ] MSIX 安装可跑、自启正常、卸载无残留

---

## 附：不变量

- 产品定位不变：Windows 桌面启动器，不是另一个开始菜单
- 用户资产不丢：分组 / 固定 / 别名 / 顺序 / 使用记录（迁移保留）
- 核心路径不变：搜索 → 启动，键盘全程可达
- 系统融入不变：Dock 贴桌面层不抢焦点，启动台是明确的任务窗口
