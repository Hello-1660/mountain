# Mountain 启动器 · 重写需求文档

> 版本：v2.2（需求已定稿，可开工）
> 日期：2026-12-17
> 说明：WinUI 3 重写版需求基线。v2.1 整合了《Windows 桌面启动台技术实现说明》的技术增量与用户裁决（Dock 智能置顶、补商店应用、砍双视图、加增量监听、引入 AUMID）；v2.2 确认最低系统为 Windows 11，不再兼容旧系统。
> 旧代码（Tauri 2 + React + Rust）已整体归档，不在本分支保留。

---

## 0. 一句话目标

把 Mountain 从 Tauri 2 + React + Rust 双窗口启动器，用 **C# + WinUI 3（Windows App SDK）+ .NET 10** 完全重写；UI 采用 Windows 11 原生 Fluent 风格，完整适配亮色 / 暗色 / 跟随系统三种主题；应用覆盖传统桌面程序与商店应用，在保留核心能力的前提下砍掉边缘功能。

---

## 1. 已定技术决策

| 项 | 决策 |
|---|---|
| UI 框架 | **WinUI 3**（Windows App SDK 2.7.x，官方原生 Fluent） |
| 语言 / 运行时 | C# + **.NET 10 LTS** |
| 架构 | MVVM（`CommunityToolkit.Mvvm`）+ 依赖注入 |
| 系统托盘 | `H.NotifyIcon.WinUI`（MIT，社区标配） |
| 全局热键 | Win32 `RegisterHotKey` P/Invoke（注册失败需提示） |
| 窗口层级 / Dock | `AppWindow` + Win32 interop；**Dock 智能置顶**（见 §2.1） |
| 拖拽排序 | `ListView` 原生 `CanReorderItems`（官方控件） |
| 开机自启 | MSIX `StartupTask`（打包层，与 UI 框架无关） |
| 打包 / 签名 | MSIX + SignPath Foundation（开源签名，沿用现有政策） |
| 应用内自更新 | **砍掉**，由 MSIX 分发渠道承担 |
| 主题 | 亮色 / 暗色 / 跟随系统，主题令牌统一，禁止硬编码颜色 |
| 应用标识 | **AUMID 一等公民**（商店应用必须，见 §2.1 / §4） |
| 最低系统 | **仅 Windows 11**（不做 Win10 兼容，见 §2.4） |
| 运行方式 | **不以管理员运行**（UIPI 会拦截与普通资源管理器的 Shell 交互） |

### 为什么不用其它方案

- **Qt + FluentUI Pro**（曾考虑）：第三方仿 Fluent、C++/QML 非 C#、Pro 版付费、需打包 Qt 运行时——三项全占，已放弃。
- **WPF + Wpf.Ui**：仍是 C#，系统功能更省心，但 Fluent 观感靠社区库高仿、主题需手动切；相比 WinUI 3 的"官方原生 + 框架级主题"不占优。
- 技术调研提到 C++/Win32 对鱼眼放大、窗口预览、最小化动画最稳；但这些效果已列入砍掉范围（见 §2.2），故不影响 WinUI 3 选型。

### 官方控件覆盖（已核实，无需第三方 UI 库）

`NavigationView`（分组导航）、`AutoSuggestBox`/`TextBox`（搜索）、`ListView`/`GridView`/`ItemsView`（应用列表）、`MenuFlyout`（右键菜单）、`SplitView`/`InfoBar`（详情/状态）、`ToggleSwitch`（设置开关）、`TitleBar`、`TeachingTip`、`CommandBar` —— 启动台所需控件全部为官方内置，同一套 Fluent 语言，不会视觉割裂。

---

## 2. 功能范围

### 2.1 核心必留（产品定义，不可砍）

- **应用扫描**（v2.1 扩展）：
  - 传统程序：桌面 / 公共桌面 / 当前用户开始菜单 / 所有用户开始菜单中的 `.lnk`，用 COM `IShellLink` + `IPersistFile` 解析（**不自行读二进制**），原样保留参数 / 工作目录 / 窗口显示方式
  - 商店应用：`shell:AppsFolder` 枚举 + `PackageManager` 读应用清单补齐，统一以 **AUMID** 标识；一个包可多入口，框架/资源包按清单跳过
  - **去重键优先级**：AUMID → 目标 exe 全路径（规范化大小写 / 短路径）→ 显示名 + 发布者
  - **过滤**：目标失效、卸载程序、帮助文档/网址、无入口框架包、用户隐藏项；过滤"卸载 xxx"类快捷方式
  - 用户 pin 项的图标 / 名称不被重新扫描覆盖
  - 黑名单；手动添加（exe/lnk/cmd/ps1/网址/文件夹/自定义命令）
- **启动行为**：
  - 传统程序：`CreateProcess`（带工作目录和参数），失败回退 `ShellExecute` / `cmd /c start`
  - 商店应用：`IApplicationActivationManager.ActivateApplication` 传 AUMID，**不走 exe 路径**
  - `.lnk` 优先用快捷方式本身启动以保留参数与兼容性设置
  - 每次成功启动记录时间与次数
- **Dock**（v2.1 改智能置顶）：
  - 无边框 / 透明或模糊背景 / 跳过任务栏 / 宽度自适应
  - **智能置顶**：平时浮在桌面层之上；**不永久抢占 WS_EX_TOPMOST**，全屏游戏 / 远程桌面时自动让位，避免异常置顶
  - 单击启动；磁贴顺序持久化；拖动窗口；打开启动台
- **启动台**：搜索（名称/别名/路径）、范围切换、分组浏览、**单一网格视图**、详情面板、右键菜单；唤起时居中/全屏铺开，Esc 或点击空白关闭
- **组织**：全部/便捷/最近/最多/自定义分组；固定到 Dock；别名；拖拽排序（原生实现）
- **使用记录**：最近使用（上限 40）、启动最多（按累计次数）；可隐藏入口但继续记录
- **增量监听**（v2.1 新增）：`ReadDirectoryChangesW` 监听开始菜单目录的增删改，商店应用靠 `PackageManager` 事件或定时轮询兜底；批量安装节流；文件监听不保证送达，定期轻量校验不可省
- **系统集成**：全局热键 `Alt+Shift+M` 呼出、托盘三项菜单、开机自启（登录后只显示 Dock）
- **主题**：亮色 / 暗色 / 跟随系统

### 2.2 已砍掉的功能

| 功能 | 原因 |
|---|---|
| 应用内检查更新 / 下载 / 静默安装 | MSIX 分发后不再需要，砍掉整套 GitHub API + 提权安装逻辑 |
| **网格 / 列表双视图切换** | 用户裁决砍掉，收敛为单一网格视图 |
| Dock 磁贴邻近放大、启动反馈动画 | macOS 式效果与 Win11 原生语言冲突；且技术调研指出这类效果需 DWM 私有接口 + GPU 渲染，成本高 |
| 窗口预览 / 最小化动画 / 云母背景特效 | 高成本效果，不在首期（技术调研列为最后再做） |
| 使用记录 `Ctrl+点击` 多选 / 批量删除 | 简化为单条删除 + 清空（带确认） |
| 详情面板的文件元数据 / 复制路径 | 只留启动 / 固定 / 入组 / 别名四个动作 |
| 自绘标题栏 + 最大化按钮 | 改用 `TitleBar` 控件 + Mica 延伸 |

### 2.3 保留但本期简化 / 不做

- **别名**：保留（用户裁决）
- **启动最多入口**：保留（用户裁决）
- **拖拽排序**：保留（用户裁决，原生实现）
- **导出/导入备份**：本期不做（数据先做到可迁移即可）
- **原子写 + 数据分层**：本期不强制（见 §4 说明）
- **运行状态标记**：不做（技术调研建议，但非核心路径）
- **拼音搜索**：不做

### 2.4 系统版本（已确认）

- **仅支持 Windows 11**，不做 Windows 10 及更早系统的兼容
- 收益：可直接使用 Win11 原生 Fluent、Mica/Acrylic、AUMID 等特性，无需旧系统回退分支；测试与适配成本更集中

---

## 3. 视觉与交互

- **材质**：启动台用 Mica，Dock 用 Acrylic / 透明；系统不支持时自动回退（WinUI 自带回退）
- **字体**：Segoe UI Variable（中文回退 Microsoft YaHei UI，等宽数字 Cascadia Mono）
- **配方**：按微软官方《构建新式 WinUI 3 桌面应用》的标准组合——Mica 背景 + 自定义标题栏 + NavigationView + InfoBar
- **明暗主题**：`RequestedTheme = Default` 跟随系统，显式选择时设 Light/Dark；`ActualTheme` 变化时联动托盘图标与 Dock；全部颜色走 `ThemeDictionaries` 令牌
- **交互**：键盘全程可达（`Ctrl+K` 聚焦搜索、`↑↓` 选择、`Enter` 启动、`Esc` 逐层关闭、`Alt+Shift+M` 呼出）
- **多屏 / DPI**：多显示器按各自 DPI 独立换算 Dock 位置，屏幕边缘避开任务栏保留区

---

## 4. 数据与图标

### 4.1 数据模型要点

- **AUMID 优先**：用户布局项存稳定标识（AUMID 优先，其次规范化路径），程序升级换安装目录时布局不失效
- 布局项字段：稳定标识、显示名、图标来源、条目类型、所属分组、排序位置、是否隐藏
- 索引缓存里存 AUMID、来源、图标缓存键、有效性标记

### 4.2 存储

- 沿用 JSON：`store.json`（Dock / 分组 / 别名 / 显示开关 / 顺序）、`catalog.json`（扫描索引 / 黑名单）、`usage.json`（使用记录）、`window-state.json`（窗口位置）、`icons/`（图标缓存）
- 路径：`%LOCALAPPDATA%\Mountain\`
- Schema 版本号 + 迁移链；损坏字段兜底默认值，不整份丢弃
- 不强制原子写 / 三层数据分离（本期简化）；如实现写文件建议临时文件 + 替换以防半截文件

### 4.3 迁移

- `LegacyMigrator`：首次启动读取旧目录（`%APPDATA%\com.mountain.launcher`），转换为新模型（含路径 → AUMID 的补填）；一次性、可回滚（保留旧文件备份）

### 4.4 图标提取

- 采用 `IShellItemImageFactory::GetImage`（按 DPI 取尺寸，高 DPI 不糊），配合 `SIIGBF_ICONONLY` / `SIIGBF_CROPTOSQUARE`；**不用** `SIIGBF_THUMBNAILONLY`
- 缓存键：路径 + 修改时间 + 图标索引；缓存目录可一键清理
- 快捷方式的小箭头是 Shell 覆盖层，自行决定是否绘制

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
    │   ├── CatalogService               # .lnk + AppsFolder + PackageManager 扫描、AUMID
    │   ├── LaunchService                # CreateProcess / ShellExecute / ActivateApplication
    │   ├── IconService                  # IShellItemImageFactory::GetImage + 缓存
    │   ├── UsageService / StoreService
    │   ├── HotkeyService / TrayService / ThemeService
    │   └── DirectoryWatcherService      # ReadDirectoryChangesW 增量监听
    ├── Interop/                         # Win32 / COM P/Invoke 封装
    ├── Data/                            # JSON 仓储 + LegacyMigrator
    └── Resources/                       # ThemeDictionaries / 图标 / 文案
```

---

## 6. 实施路线

| 阶段 | 内容 | 验收点 |
|---|---|---|
| P0 地基 | 脚手架、DI、MVVM、数据模型（含 AUMID）、JSON 仓储、LegacyMigrator；托盘 / 热键 / Dock 智能置顶技术验证 spike | 旧数据能导入；托盘、热键、智能置顶三项验证通过 |
| P1 扫描与启动 | IShellLink 解析 .lnk；AppsFolder + PackageManager 枚举；AUMID 统一；三条启动路径；图标 GetImage + 缓存；增量监听 | 传统 + 商店应用都能扫到并启动；`.lnk` 参数/工作目录正确 |
| P2 启动台 UI | NavigationView / 搜索 / 单一网格 / 详情 / 设置骨架、明暗主题令牌 | `Ctrl+K → 输入 → 启动` 全链路；明暗切换正确 |
| P3 Dock + 系统集成 | Dock interop（智能置顶）、托盘菜单、全局热键、自启、窗口位置、多屏 DPI | 全屏/远程时 Dock 让位；热键唤出；托盘三项可用 |
| P4 视觉打磨 + 发布 | Mica / Acrylic、Fluent 细节、主题图标、DPI 回归；MSIX 打包、SignPath 签名 | 两主题 × 三档 DPI 回归；干净机器安装可跑，自启正常，卸载无残留 |

> 相比 v2.0，扫描与启动从 P0/P1 中独立成 P1，因为它们现在包含 AUMID / 商店应用 / 三条启动路径，工作量显著增加。

---

## 7. 验收清单

- [ ] 首次启动自动扫描：传统 `.lnk` + AppsFolder + 商店应用均覆盖；AUMID 去重有效；黑名单有效
- [ ] `.lnk` 的目标 / 参数 / 工作目录 / 窗口显示方式原样保留并生效
- [ ] 商店应用通过 AUMID 启动成功（非 exe 路径）
- [ ] 卸载程序 / 失效目标 / 无入口框架包被正确过滤
- [ ] 安装/卸载软件能被增量监听感知并更新列表；定期校验兜底
- [ ] 点击 / 键盘 / 右键 / 详情均可启动应用
- [ ] 搜索命中名称/别名/路径，范围切换正确
- [ ] 分组新建/重命名/删除、固定/移出、拖拽排序均持久化；布局用 AUMID 标识，换安装目录不失效
- [ ] 最近/最多即时更新，40 条上限，隐藏入口不影响统计
- [ ] 托盘三项、`Alt+Shift+M`、窗口动作、`Esc` 关闭层级全部正确
- [ ] Dock 平时浮于桌面层之上，全屏游戏/远程桌面时自动让位，不异常置顶
- [ ] 重启后 Dock 顺序、分组、别名、窗口位置全部恢复
- [ ] 亮/暗/跟随系统三模式切换正确，无硬编码颜色，对比度达标
- [ ] 旧版用户数据成功迁移且可回滚（含路径 → AUMID 补填）
- [ ] 125% / 150% / 200% DPI 下界面无错位；多屏独立 DPI 换算正确
- [ ] 全局热键被占用时有明确提示
- [ ] 不以管理员身份运行仍能正常拖放与 Shell 交互
- [ ] MSIX 安装可跑、自启正常、卸载无残留

---

## 附：不变量

- 产品定位不变：Windows 桌面启动器，不是另一个开始菜单
- 用户资产不丢：分组 / 固定 / 别名 / 顺序 / 使用记录（迁移保留）
- 核心路径不变：搜索 → 启动，键盘全程可达
- 系统融入不变：Dock 智能置顶且全屏时让位，启动台是明确的任务窗口
