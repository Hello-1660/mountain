<div align="center">

<img src="website/assets/icon-128.png" width="112" height="112" alt="Mountain 图标" />

# Mountain

**为 Windows 11 打造的桌面启动台**

应用启动台与通透的 Dock，安静地放进 Windows 11。

[官网](https://mountain.dxinfeng.top/) · [GitHub Releases](https://github.com/Hello-1660/mountain/releases) · [隐私说明](https://mountain.dxinfeng.top/privacy.html)

</div>

![Mountain 启动台深色界面](website/assets/launcher-dark.webp)

## 功能

- **应用一网打尽**：扫描桌面、开始菜单与已安装的商店应用，自动去重并提取图标；也可以手动添加程序、快捷方式、脚本与链接。
- **分组、别名与搜索**：自定义分组、重命名应用、快速搜索，布局用稳定标识保存，重扫目录后依然在位。
- **快捷启动**：全局热键 <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>M</kbd> 随时唤起启动台；托盘和 Dock 也能打开它。
- **右键菜单**：设置别名、加入分组、固定到 Dock、从文件夹中打开等常用操作都在右键里。
- **桌面 Dock**：图标大小与间距可调，支持通透玻璃 / 纯色 / 纯透明三种背景材质，可显示时钟，可拖动停靠。
- **用完即走**：可设置“启动应用后关闭启动台”，启动成功后自动收起启动台窗口；从 Dock 启动应用不受影响。
- **界面主题**：浅色、深色或跟随系统，启动台、Dock 与设置页同步切换。
- **自动更新**：启动后最多每 24 小时检查一次新版本；下载后校验 SHA-256，再静默覆盖并重启，可跳过不想要的版本。
- **本机优先**：分组、外观与图标缓存都留在本机，不需要账号，也不依赖云端。

## 下载

| 项目 | 值 |
|---|---|
| 最新版本 | `2.2.0`（2026-12-26） |
| 安装包 | `Mountain-Setup-2.2.0-x64.exe`（64.2 MB） |
| SHA-256 | `6E92E270EEE560F201C920C990C714EFD910D3BD72B12A7D4EA03C7F80C134E6` |
| 系统要求 | Windows 11 x64（Build 22000 及以上） |
| 安装位置 | `%LOCALAPPDATA%\Programs\Mountain`，无需管理员权限 |

- 官网下载：<https://mountain.dxinfeng.top/downloads/Mountain-Setup-2.2.0-x64.exe>
- GitHub Releases：<https://github.com/Hello-1660/mountain/releases/tag/v2.2.0>

> 安装包目前未做代码签名，首次运行可能出现 SmartScreen 提示；请确认来源并核对上方的 SHA-256 后再运行。

### 2.2.0 更新内容

- 启动台应用右键菜单新增「从文件夹中打开」，可快速在资源管理器中定位应用
- 设置 → 启动方式新增「启动应用后关闭启动台」，启动成功后可按需自动关闭启动台
- 「关于与更新」页的 Mountain 图标改为圆角矩形，视觉更统一

## 使用

1. 运行安装程序，安装到当前用户目录。
2. 启动后桌面底部出现 Dock；按 <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>M</kbd> 打开启动台。
3. 在启动台左侧切换分组或搜索应用，单击 / 双击启动；右键可以进行更多操作。
4. 在「设置」里调整主题、启动方式、Dock 外观、应用管理与版本更新。

用户数据默认保存在 `%LOCALAPPDATA%\Mountain`；卸载应用不会自动删除该目录。

## 从源码构建

需要 Windows 11 x64、[.NET 10 SDK](https://dotnet.microsoft.com/download) 与 Inno Setup 6。

```powershell
# 调试构建
dotnet build src/Mountain/Mountain.csproj -c Debug -p:Platform=x64

# 自包含未打包发布（EXE 安装器的输入）
dotnet publish src/Mountain/Mountain.csproj -c Release -r win-x64 --self-contained true `
  -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true `
  -p:EnableMsixTooling=true -p:PublishTrimmed=false -p:PublishReadyToRun=false `
  -o dist/publish-unpackaged/win-x64-clean

# 生成单文件安装器（需要 ISCC.exe 在 PATH 中）
ISCC.exe installer/Mountain.iss
```

生成结果位于 `dist\Mountain-Setup-2.2.0-x64.exe`。构建、打包与发布的更多细节见 [`website/README.md`](website/README.md) 与 [`AI_INDEX.md`](AI_INDEX.md)。

## 目录结构

```text
mountain/
├── src/Mountain/         WinUI 3 桌面应用（启动台、Dock、设置、扫描与更新服务）
├── installer/            Inno Setup 单文件安装器脚本
├── website/              官网静态站（含下载清单、截图与历史归档）
├── dist/                 本地构建产物（不入库）
├── AI_INDEX.md           AI 阅读版项目索引与实现记录
└── REQUIREMENTS.md       产品需求基线
```

## 技术栈

- WinUI 3（Windows App SDK）/ .NET 10 / C#
- CommunityToolkit.Mvvm
- Inno Setup 6
- 纯静态官网，无框架、无第三方脚本

## 作者

**River Side** · © 2026 River Side
