# Mountain 推进方向

完整版见根目录 `PLUGIN-ARCHITECTURE.md`（唯一权威）。本文是速查摘要。

## 主线：插件式架构

把「内置能力硬编码」改成「插件式」，支持三类运行期插件：**皮肤 / 搜索 / 扫描**。

区分两类插件（不要混淆）：
- **Tauri 构建期插件**：Rust crate，编译进二进制 —— 现有 opener/dialog/autostart 属于这类
- **应用运行期插件**（本次目标）：目录 + `manifest.json`，拷贝到 plugins 目录即用

**明确不做** Rust 原生 dylib 插件：Windows ABI 不稳定、与 rustc 版本强耦合、
加载未签名 DLL 与 `CODE-SIGNING-POLICY.md` 冲突。

## 能力分层

| 层 | 能做 | 加载方式 | 归属 |
|---|---|---|---|
| L0 声明式 | 皮肤变量覆盖、glob 扫描源 | Rust 读文件，零代码执行 | 皮肤 / 扫描 |
| L1 前端模块 | 自定义匹配、排序、渲染、动作 | 动态 `import()` | 搜索 / 皮肤 UI |
| L2 外部进程 | 注册表、COM、专用索引 | spawn + stdin/stdout JSON-RPC | 扫描 / 搜索 |

L2 需声明 `permissions` + 首次启用授权。**皮肤永远走 L0，不给 JS 执行权限**（否则
"换个皮肤也要授权"，权限模型会崩）。

## Wave 划分

| Wave | 主题 | 是否迁内置能力 |
|---|---|---|
| W0 | 启动耗时插桩基线 | 否（已 done） |
| W1 | 插件骨架：Rust `plugins/` + 前端 `src/plugins/` | **否** |
| W2 | 扫描插件化：ScanSource 三实现 + Orchestrator | 是（开始菜单扫描） |
| W3 | 搜索插件化：SearchPlugin 契约 + builtin 迁移 | 是（应用搜索） |
| W4 | 皮肤插件化：SkinDto + 注入 + 选择预览 | 是（Soft Aurora） |

每个 Wave 单独一个 commit，便于回滚。

## 性能红线（4 条，必须守住）

1. plugins discover 放异步线程，**绝不进 `setup()` 同步路径**
2. 扫描源**并发** + 单源 `timeoutMs` 超时即跳过；
   **L2 进程类扫描源默认不在启动时自动跑**，只在用户点「立即扫描」时触发
3. 前端插件模块**懒加载**（首次输入 / 首次渲染），启动只加载 manifest 元数据
4. 图标提取不进启动关键路径；W2-5 把「N 次子进程」改成**批量单次**

## 插件路线图

| 优先级 | 插件 | 层 |
|---|---|---|
| P0 | 网页 / URL 直达 | L1 |
| P0 | 计算器 + 单位换算 | L1 |
| P0 | 系统命令（锁屏/关机/重启/…） | L1 |
| P0 | 彩蛋迁移为内置插件 | L1 |
| P1 | Steam / Epic / Xbox 游戏扫描 | L0 glob |
| P1 | 亮色 / 高对比皮肤 | L0 CSS |
| P2 | UWP / Microsoft Store 应用扫描 | L2 |
| P2 | Everything 全盘文件搜索 | L2 |
| P2 | 浏览器 PWA 扫描 | L2 |
| P3 | 剪贴板历史 / 进程管理 / 工作流脚本 | 缓做 |

**明确不做**：在线插件市场、皮肤插件给 JS 执行权限、需要 UAC 或杀进程的高危插件。

### 关键设计：搜索即命令

`SearchPlugin` 的 `SearchResult` 要能携带 `action`，这样计算器 / 网页 / 系统命令
全都落在**同一个扩展点**上（Raycast / Alfred 模型）。这是 W3 的核心设计决定。

### 落地顺序

W1 完成后**先写「计算器」这一个插件**：纯 L1、逻辑简单，能最快暴露契约问题
（结果合并、分区渲染、超时熔断、错误处理）。它跑通了，P0 其余几个就是复制粘贴。
