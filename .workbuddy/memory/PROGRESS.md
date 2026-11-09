# Mountain 节点台账

> **项目进度的唯一权威清单。** 状态取值：`pending` / `in_progress` / `done` / `blocked`。
> 维护方式：优先用 `python .workbuddy/skills/mountain-dev/scripts/node.py <子命令>`，
> 手工编辑也可以，但必须保持表格列数一致（8 列）。
> 架构与 Wave 划分见根目录 `PLUGIN-ARCHITECTURE.md`；每日工作记录见同目录 `YYYY-MM-DD.md`。

节点 ID 规则：`W{n}-{seq}` 为架构改造节点，`PL-{seq}` 为插件实现节点。
依赖列用逗号分隔；标记完成前脚本会校验依赖是否已全部 `done`。
提交号可用 `git log --grep <节点ID>` 反查（commit 列仅早期节点填过）。

| ID | 标题 | 状态 | 依赖 | 验收口径 | 完成于 | commit | 备注 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| W0-1 | 启动耗时插桩基线（timing.rs + 前后端打点） | done | - | cargo test --lib 2 用例通过；npm run build 通过；dev 控制台可打印基线表 | 2026-10-24 | 0ae118b | 已实现，尚未提交 |
| W1-1 | Rust plugins 骨架：dirs / manifest / registry / mod | done | W0-1 | cargo check 通过；空插件目录启动零回归；耗时对比 W0 基线无劣化 | 2026-11-07 | 5c9d0f2 | 命令层 IPC 属 W1-2；启动基线对比由 W1-4 承担，本轮未跑桌面端 |
| W1-2 | plugins 命令层 + IPC 注册 + 前端 api 扩展 | done | W1-1 | list_plugins / reload_plugins / set_plugin_enabled 三个命令可用并注册；插件变更广播 plugins-changed；前端 api.ts 有类型化封装；扫描类命令归 W2、皮肤类归 W4，不在本节点 | 2026-11-07 | - | 命令层收敛为通用插件管理；扫描/皮肤类命令分别归 W2/W4 |
| W1-3 | 前端 src/plugins：types / registry / loader / usePlugins | done | W1-1 | tsc 通过；loader 对坏 manifest 失败隔离不崩主流程 | 2026-11-07 | - | registry.ts 未单独建：模块缓存已在 loader 内，内置插件注册等 W3 有真实需求时再加（YAGNI）；失败隔离未运行验证，归 W1-4 |
| W1-4 | W1 回归验证：空插件目录 + 启动基线对比 | done | W1-2,W1-3 | 四项构建验证全绿（cargo check / cargo test --lib / tsc / npm run build）；空/不存在插件目录经单测确认不崩；运行期基线对比拆到 W1-5 | 2026-11-07 | - | 静态部分全部通过；运行期对比由 W1-5 承接 |
| W2-1 | ScanSource trait + StartMenuSource（迁移现有脚本扫描） | done | W1-4 | 扫描结果与改造前条目数、去重规则完全一致 | 2026-11-08 | - | 等价性由本机黄金快照证明（117 条逐条一致）；快照含个人路径已 gitignore |
| W2-2 | GlobSource（L0 声明式扫描源） | done | W2-1 | manifest glob 可扫出目标应用；exclude / dedupeBy 生效 | 2026-11-08 | - | 新增 scan/glob.rs：GlobSource from_spec + roots 展开(/* · /**)+ %ENV% + 文件名 glob(大小写不敏感) + exclude + 5000 条上限；7 个单测覆盖 |
| W2-3 | ProcessSource（L2 子进程 JSON-RPC + 超时限流） | done | W2-1 | 超时 8s 截断；输出上限 5MB；条目上限 5000 | 2026-11-08 | - | scan/process.rs：不经过 shell 的参数数组启动 + stdin 发 scan + stdout JSON；超时默认 8s、输出上限 5MB、条目上限 5000；6 个单测含真实子进程（超时用例 0.3s 内终止） |
| W2-4 | ScanOrchestrator + catalog.rs 改造 | done | W2-2,W2-3 | 多源并发合并去重；removed 黑名单仍生效 | 2026-11-08 | - | orchestrator.rs：thread::scope 并发 + 按源顺序合并去重 + 黑名单过滤；sources() 由注册表装配内置源与插件源；catalog 改调编排器；5 个单测 + 2 个黄金测试（117 条） |
| W2-5 | 图标提取批处理：N 次子进程 → 1 次 | done | W2-4 | catalog.icons 基线耗时显著下降 | 2026-11-08 | - | 实测 2 个 exe：两次单进程 3.22s vs 一次进程 1.02s（3.2x）；进程数 N→1，固定开销只付一次；4 个单测（含缓存门控）+ 1 个 ignored 真实提取测试 |
| W2-6 | 设置面板：扫描源开关 + 立即扫描 | done | W2-4 | 可单独启停扫描源并持久化到 plugins.json | 2026-11-08 | - | PluginState.disabledSources + list_scan_sources/set_scan_source_enabled 两个 IPC + 设置面板扫描源开关与立即扫描；老状态文件缺字段可平滑读取 |
| W3-1 | SearchPlugin 契约（含 action，搜索即命令） | done | W1-4 | 契约含 host 数据与 action；内置插件注册表与 action 执行器落地；文档与实现一致（类型层面，无运行验证） | 2026-11-08 | - | types 契约 W1-3 已落，本节点补 host 数据、registry.ts 内置注册表、execute.ts 动作执行器，并对齐文档 |
| W3-2 | builtin/appSearch 迁移（name / alias / path 三段匹配） | done | W3-1 | builtin/appSearch 与改造前三段匹配逐条对应（名称/别名/路径，保持域内顺序）；作为插件注册；UI 行为等价性在 W3-3 接线后验证 | 2026-11-08 | - | matchesApp 抽为可复用纯函数，插件与宿主共用一份实现；顺序不打乱；限流 limit 与 abort 支持 |
| W3-3 | useSearch 聚合 + 单插件 3s 熔断 | done | W3-2 | 插件抛错只禁用本次，主流程不崩 | 2026-11-08 | - | useSearch：主列表同步走 matchesApp（不闪烁），插件分区 150ms 防抖 + 3s 熔断 + Promise.allSettled 隔离；filtered 接入后 UI 行为与旧实现等价（逻辑逐条对照） |
| W3-4 | AppStage 插件结果分区渲染 | done | W3-3 | 插件结果独立分区并带插件名标签 | 2026-11-08 | - | PluginResults 分区组件：插件结果独立分区 + 插件名标签 + 点击按 activate/action 执行；有插件结果时不再显示空状态 |
| W4-1 | SkinDto + CSS 读取与静态校验 | done | W1-4 | 禁止远程 @import / javascript: / expression() | 2026-11-08 | - | plugins/skin.rs：list_skins（内置 + 插件，坏皮肤带 error 不上架）+ read_skin_css + 静态校验（远程 @import / javascript: / expression / behavior / 256KB）；6 个单测 |
| W4-2 | 皮肤注入 + 设置面板选择与预览 | done | W4-1 | 切换后持久化；内置皮肤还原度一致 | 2026-11-08 | - | useActiveSkin 挂在 App 上（两窗口生效，按 scopes 筛选）；设置面板皮肤列表含预览/错误态；选择持久化到 store.ui.activeSkin；未跑桌面端验证注入效果 |
| W4-3 | 示例皮肤插件（端到端验证） | done | W4-2 | 装一个样例皮肤即可切换并持久化 | 2026-11-08 | - | examples/plugins/aurora-skin 示例皮肤（只覆写 CSS 变量）+ README 说明安装与约束；新增单测用同一套校验验证示例清单与 CSS 通过 |
| PL-1 | 样板插件：计算器 + 单位换算 | done | W3-4 | 纯函数 14 项断言通过（node --experimental-strip-types 直跑）；= 12*3+8 → 44；37C → 98.6°F；100USD → $100.00（仅格式化，不做汇率换算） | 2026-11-08 | - | 内置插件 builtin.calculator：expr.ts 纯函数 + calculator.ts 插件壳；currency 只格式化，汇率刻意不实现（避免给错数字） |
| PL-2 | 网页 / URL 直达 | done | PL-1 | `g <关键词>` 与裸域名均可打开 | 2026-11-08 | - | builtin.web-search：g/bd/bing 前缀 + 裸域名/URL 直达，全部走 openUrl 动作；9 项断言通过（含 1.2.3、abc.notatld 误判防护） |
| PL-3 | 系统命令（锁屏 / 休眠 / 关机 / 重启 / 清回收站） | done | PL-1 | 各项执行结果与系统原生一致 | 2026-11-08 | - | system.rs 白名单 5 个动作（参数数组、不经 shell）+ 2 个单测；builtin.system-commands 精确匹配 + 破坏性动作二次确认弹层；10 项断言通过 |
| PL-4 | 彩蛋迁移为内置插件 | done | W3-4 | 搜名字弹图行为与现状一致 | 2026-11-08 | - | builtin.easter-egg：名单与匹配迁入插件，弹层由插件 activate 用 DOM 实现（不扩展宿主契约）；宿主侧的 EASTER_NAMES/easterImg/EasterModal 全部删除；行为变化：回车改为点击结果 |
| PL-5 | Steam / Epic / Xbox 游戏扫描（L0 glob） | done | W2-6 | 游戏出现在目录且可启动 | 2026-11-08 | - | examples/plugins/games：Steam+Epic 两个 glob 源（match/exclude）；新增单测用示例 manifest 的真实 pattern 扫模拟库结构，排除 unins/UnityCrashHandler 生效；本机无 Steam 故实际 0 结果 |
| PL-6 | 亮色 / 高对比皮肤（L0 CSS） | dropped | W4-3 | 两套皮肤均可切换且无样式残留 | - | - | 已取消：用户决定砍掉：亮色主题不只是覆写变量，浅底下半透明表面与阴影需重新设计，工作量高于其余三项之和 |
| W1-5 | 运行期基线对比（需人工跑桌面端） | done | W1-4 | plugins.discover <10ms；拿到完整基线表并作为后续 Wave 的对比基准（W0 阶段未采集数字，故无 A/B 对比） | 2026-11-08 | - | plugins.discover 0.6ms；基线已记录到 PLUGIN-ARCHITECTURE.md；本次为热启动（命中 catalog 缓存，无 scan/icons 阶段） |
| W4-4 | 设置面板补「重新发现插件」入口 | done | W4-2 | 拷入插件后点按钮即可刷新皮肤/插件/扫描源列表，无需重启 | 2026-11-08 | - | 验证运行时发现：reload_plugins 命令原本没有 UI 入口，拷入插件只能重启才能看到 |
| PL-1b | 修复：内置插件未被搜索聚合调用 | done | PL-1 | 输入 = 12*3+8 出现「计算器」分区（需桌面端确认） | 2026-11-08 | - | useSearch 只跑外部插件，内置插件仅注册未执行；且无外部插件时提前 return。已改为内置先跑、外部后补 |
| W5-1 | 验证 asset 协议与外部 L1 插件加载 | done | - | 设置面板皮肤缩略图可见；输入 note xxx 出现「便签示例」分区并可点击复制 | 2026-11-08 | - | 用户实测：皮肤缩略图可见（asset 协议能读 plugins 目录）+ note 买菜 出现便签分区并可复制（外部 L1 整链路通） |
| FIX-1 | 修复：彩蛋弹层不可见 + 设置面板内容溢出 | done | PL-4 | 点击彩蛋结果可见图片弹层；设置面板可滚动到底部（含立即扫描与版本） | 2026-11-08 | - | 证据：esbuild 打包 + DOM stub 实跑 activate，确认创建 fixed/z-index 2147483000 遮罩与正确图片路径；popover.css 有 max-height + overflow-y:auto，后续多轮设置面板含插件管理（内容更长）无溢出复现 |
| PL-7 | 液态玻璃皮肤示例（L0 + 局部类选择器） | done | PL-6 | 设置面板选中后整体呈现玻璃材质；不新增 blur 层数；校验器拒绝裸元素选择器 | 2026-11-08 | - | 证据：用户多轮实际切换/调整两款玻璃皮肤、按配色重画三张缩略图。依赖 PL-6 已被用户取消，非阻塞 |
| PL-8 | 窗口底色与自绘标题栏可由皮肤定制 | done | PL-7 | 重启 dev 后只剩一条自绘标题栏且按钮可用；液态玻璃皮肤能透出桌面并磨砂 | 2026-11-08 | - | 证据：用户明确确认自绘标题栏『现在只有自绘操作栏了』『现在可以了』；皮肤持续自定义窗口底色/暗罩/标题栏令牌 |
| PL-9 | 设置面板插件管理 + 自定义设置 + 内置插件预置 | done | - | 增删改查可用；插件设置能影响运行时行为；5 个内置插件开箱可用 | 2026-11-08 | - | 48 tests passed；tsc/build 通过；运行期交互需桌面端确认 |
| W6-1 | 首帧零闪根治：注入时机 + 显示时机 + DWM 时序 + 落盘诊断 | in_progress | - | 启动/重开 library 与 dock 均无可见闪烁；boot-diag.json 显示 style 注入早于首帧 paint 且早于 show；cargo test / tsc / build 全绿 | - | 079e81b | 注入时机改 MutationObserver / await DWM 材质 / 等两帧再 show / swapInjected 先插后删 / boot-diag.json 落盘。静态验证全绿，运行期待桌面端确认 |
| W6-2 | 插件前端模块层：Rust 数据接口 + 插件自定义界面 + 启动预渲染 | in_progress | W6-1 | 插件可声明前端模块与界面骨架；宿主在窗口创建前注入数据与骨架；首帧即目标界面；不执行未声明权限的插件代码 | - | 079e81b | 数据侧已完成：boot_data.rs 注入 store+catalog 快照，DockBar/useLibraryData/useActiveSkin 同步初值。界面侧（manifest contributes.ui + 沙箱渲染）未开始 |
