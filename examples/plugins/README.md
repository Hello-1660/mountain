# 示例插件

这些目录是**可直接拷进插件目录试用**的样例，用来演示插件包格式，
也可以当作自己写插件的模板。

## 安装

1. 打开插件目录：

   ```
   %APPDATA%\com.mountain.launcher\plugins\
   ```

   （实际路径取决于 Tauri 的 `app_data_dir`；留空的话，应用启动时会自动创建。）

2. 把某个示例目录整个拷进去，例如 `aurora-skin/`：

   ```
   plugins/
     aurora-skin/
       manifest.json
       skin.css
   ```

3. 在「全部应用」窗口 → 设置 → 皮肤里选中它。

## 现有示例

| 目录 | 类型 | 说明 |
|---|---|---|
| `aurora-skin/` | skin（L0） | 只覆写 CSS 变量换配色，不含脚本，作用于 library + dock；带 `preview.png` 缩略图 |
| `web-note/` | search（L1） | 最短的外部 JS 插件：输入 `note 买菜` 产出一条可复制的便签 |
| `liquid-glass/` | skin（L0） | 液态玻璃：透明清透、轻磨砂、镜面高光、大圆角 |
| `frosted-glass/` | skin（L0） | 毛玻璃：均匀雾面、更柔的磨砂、无镜面高光、面板略实 |
| `games/` | scan（L0） | 声明式 glob 扫描 Steam / Epic 游戏库，不含脚本 |
| `web-note/` | search（L1） | 最短的外部 JS 插件，同时演示 `settings` 自定义设置 |

## 启动首帧不会闪默认皮肤

皮肤 CSS 正常要走 `loadStore → listSkins → readSkinCss` 两三次 IPC，
中间那几帧会露出默认外观。为避免 FOUC：

- **主路径（固定配置 + 宿主注入）**：`{app_data}/active-skin.json` 只记录当前皮肤
  CSS 的**相对路径**：
  `{"path":"plugins/liquid-glass/skin.css","id":"...","scopes":["library","dock"]}`。
  切换皮肤时由 `store::save_store` 改写 `path`；自定义 Tauri 插件
  `skin_boot.rs` 的 `initialization_script()` 在「global object 创建后、HTML 解析前、
  任何页面脚本之前」执行且**每创建一个 WebView 都会重新调用**，
  它读这个配置拿到 CSS 并**直接创建 `<style>`**，不依赖前端任何异步链路。
  指定路径找不到 → 回退 `plugins/aurora-skin/skin.css`；再找不到 → 内置外观。
  `path` 为空表示用户明确选择内置外观，不回退
- **回退**：上次会话写下的 localStorage 缓存（浏览器预览 / 宿主未注入时）
- `index.html` 的 `<head>` 里有一段**内联同步脚本**，优先读
  `window.__MT_BOOT_SKIN__`，在文档解析阶段写进 `<style data-plugin-skin>`，
  发生在任何 module 执行和首次 paint 之前
- 脚本用 Tauri 注入的 `__TAURI_INTERNALS__.metadata.currentWindow.label`
  核对 `scopes`；拿不到 label 时只对声明了全部窗口的皮肤放行
- React 挂载后 hook 仍做完整校验并换成最新 CSS，同时刷新缓存；
  切回内置 / 插件卸载 / 校验失败都会清缓存
- 用 `textContent` 而非 `innerHTML` 写入；`<` 统一转成 `\u003c`，
  避免 CSS 里的 `</script>` 破坏脚本上下文

**窗口延迟显示（更彻底的一层）**：两个窗口在配置里都是 `visible: false`。
`useActiveSkin` 处理完首帧皮肤后发 `frontend_ready(label)`，后端才 `show()`：
- `dock`：就绪即显示，但**不聚焦**（常驻最底层的设计不变）
- `library`：只有用户已请求打开（pending）时才显示；已就绪后按快捷键直接 show
- 窗口被关闭后重建会清掉该 label 的就绪标记，重新等新 WebView 就绪
- 每个窗口都有 **1.5s 超时兜底**：前端异常没发信号也会强制显示，
  只是可能闪一下，保证窗口永远不会"打不开"
- 自绘标题栏的「关闭」**真正销毁窗口**（`close()`），不留下常驻 WebView 占资源。
  关键是关闭时同时清掉该窗口的 `ready` / `pending` 状态并置 `LIBRARY_CLOSED`：
  重开时 `show_library_window` 会等旧句柄从管理器移除后重建，
  再走 pending → 等新 WebView 发 `frontend_ready` → 皮肤注入完才 `show()`，
  所以销毁后重开同样不闪（代价是多一次 WebView 加载，重开不再是纯 0 延迟）

> OS 级 DWM 材质必须走 IPC，无法同步预置（当前内置皮肤都用 `none`，不受影响）。
> 缓存 + 延迟显示双保险后，全新安装的第一次启动也不会露出默认外观。

## 内置插件

以下 5 个插件**随应用发布**，启动时自动播撒到 `%APPDATA%\com.mountain.launcher\plugins\`：

`aurora-skin` · `liquid-glass` · `frosted-glass` · `games` · `web-note`

机制：Rust 用 `include_bytes!` 把文件编进二进制，启动时只在目录缺失或
内置版本变化时写入；之后与用户安装的插件走**完全相同**的发现/校验/读取链路。

- 内置 ≠ 不可删除：可以停用、卸载、改设置
- 卸载内置插件会记入 `plugins.json` 的 `removedBuiltins`，避免下次启动复活
- 设置面板「恢复内置」可一键装回
- 版本升级会覆盖内置目录，所以自定义请**另存一份并改 id**

> 后续「应用站点」上线后，可以把 seed 来源换成站点下载缓存，
> 插件契约与管理界面都不用改。

## 插件自定义设置

插件在 `manifest.json` 里声明 `settings`，设置面板会自动渲染表单并持久化到
`plugins.json` 的 `settings` 字段。支持 `string` / `boolean` / `number` / `select`：

```jsonc
"settings": [
  { "key": "prefix", "label": "触发前缀", "kind": "string", "default": "note",
    "description": "输入「前缀 + 空格 + 内容」才触发" },
  { "key": "showHint", "label": "显示来源提示", "kind": "boolean", "default": true },
  { "key": "mode", "label": "模式", "kind": "select", "default": "a",
    "options": [{ "value": "a", "label": "A" }, { "value": "b", "label": "B" }] }
]
```

宿主在调用 L1 插件的 `search(query, ctx)` 时，把该插件当前生效的设置放在
`ctx.settings` 里（已合并默认值），插件**不需要自己调 IPC**：

```js
export const search = {
  async search(query, ctx) {
    const prefix = ctx?.settings?.prefix ?? "note";
    // ...
  },
};
```

后端只接受 manifest 声明过的 key，并逐项做类型校验，未声明/类型不符一律拒绝。
另有 `get_plugin_settings` IPC 供需要主动读取设置的插件使用。

### 液态玻璃 ↔ 毛玻璃：设置面板一键切换

两者是**两个独立皮肤插件**，共用同一套令牌。设置面板的皮肤列表本身就是切换 UI，
点一下即换；纯 CSS 皮肤不需要（也不应该）自带状态开关。

| | 液态玻璃 `liquid-glass` | 毛玻璃 `frosted-glass` |
|---|---|---|
| 窗口背景 | 透明清透，壁纸可辨 | 雾面朦胧，壁纸被打散 |
| `--window-frost` | `blur(14px) saturate(128%) hue-rotate(-5deg)` | `blur(28px) saturate(85%) brightness(.96)` |
| 色罩 | 极淡冷蓝 `rgba(96,140,235,.055)` | 中性雾白 `rgba(228,236,250,.10)` |
| 镜面高光 | 强 `inset 0 1px 0` + 折射内描边 | **无**，只有柔和外阴影 |
| 面板透明度 | 极透 `.055` | 略实 `.10` |
| 圆角 | 更大更厚（26px） | 略收敛（22px） |
| 强调色 | 冰蓝 + 极光青 | 中性冷灰蓝 |
| 文字 | **白色系** | **白色系** |
| 窗口底层 | 轻微暗罩 `.24` + 轻磨砂 | 轻微暗罩 `.20` + 柔磨砂 |
| 弹窗 | 不透明白磨砂 + 深色字 | 不透明白磨砂 + 深色字 |

> 当前配色逻辑：**暗罩 + 白字**（窗口底层叠一层轻微暗色，桌面壁纸仍可透出），
> 面板回到高透明玻璃；**所有弹窗类**（搜索域下拉、右键菜单、toast、模态、
> 设置浮层）改用 `--bg-pop` 的**不透明白色渐变**，完全不透出下层内容，
> 并在浮层内部用 CSS 变量继承把文字/边框/强调色反成深色 —— 白底上必须反色，
> 否则白字看不见。搜索框另做暗玻璃凹槽 + 白字适配。
> dock 保持纯透明无浅底，文字仍是白色。

「加入分组」已从原生 `<select>` 换成自定义下拉（`GroupSelect.tsx`）。
弹出层**直接复用 `.lib-scope-pop` / `.lib-scope-item`**，因此与「搜索范围」
下拉共享同一套宿主样式和皮肤浮层反色规则，不存在两套弹窗外观。
交互：点击开合、点击外部 / Esc 关闭、↑↓ 打开并聚焦首项、选项可 Tab / Enter。

两者都遵守：零环境光斑、dock 纯透明无阴影、启动光圈收敛值一致。

## 写一个扫描插件（L0）

扫描插件只写 manifest，不需要任何代码：

```jsonc
{
  "schemaVersion": 1,
  "id": "com.yourname.my-games",
  "name": "我的游戏库",
  "version": "1.0.0",
  "kinds": ["scan"],
  "contributes": {
    "scan": { "sources": [
      { "id": "steam", "title": "Steam 游戏", "mode": "glob",
        "roots": ["%ProgramFiles(x86)%/Steam/steamapps/common/*"],
        "match": ["*.exe"],
        "exclude": ["*unins*", "*UnityCrashHandler*"] }
    ] }
  }
}
```

`roots` 支持 `%ENV%` 环境变量；末尾 `/*` 表示展开一级子目录、`/**` 表示展开所有后代。
`match` / `exclude` 匹配**文件名**，大小写不敏感。

**已知限制**：Steam 把游戏放在哪个盘由 `libraryfolders.vdf` 决定，
glob 读不了这个文件。如果你的库在别的盘（如 `D://SteamLibrary`），
把路径加进 `roots` 即可。

## 写一个 JS 插件（L1）

搜索类插件需要三个东西：`manifest.json`、`index.mjs`、以及在 manifest 里
声明 `entry.frontend`。

```jsonc
// manifest.json
{
  "schemaVersion": 1,
  "id": "com.yourname.my-search",
  "name": "我的搜索",
  "version": "1.0.0",
  "kinds": ["search"],
  "contributes": {
    "search": { "id": "my-search", "title": "我的搜索", "minLength": 2 }
  },
  "entry": { "frontend": "index.mjs" }
}
```

```js
// index.mjs —— 纯 ESM，不需要打包
export const search = {
  id: "com.yourname.my-search",
  title: "我的搜索",
  minLength: 2,
  async search(query) {
    return [{ id: "1", title: `你输入了 ${query}`, kind: "custom" }];
  },
  async activate(result) {
    // 可选：结果没有 action 时，点击由这里处理
  },
};
```

注意：模块必须导出 `search`（和/或 `skin`），否则会被判定为形状不合法而跳过；
加载失败或超过 3 秒只会影响这一个插件，不会拖垮主流程。

## 写一个皮肤插件

最小可用插件只需要两个文件：

```
my-skin/
  manifest.json
  skin.css
```

`manifest.json`：

```json
{
  "schemaVersion": 1,
  "id": "com.yourname.my-skin",
  "name": "我的皮肤",
  "version": "1.0.0",
  "kinds": ["skin"],
  "contributes": {
    "skin": { "css": "skin.css", "scopes": ["library", "dock"] }
  }
}
```

能改什么（由后端静态校验，不满足会直接拒绝并在设置面板标红）：

- 覆写 `src/styles/tokens.css` 里的 `--*` 变量（推荐，最稳）
- 写限定在 `.lib-*` / `.dock-*` 上的规则（做材质、圆角、阴影这类变量表达不了的效果）
- **不允许**改裸元素选择器（`html` / `body` / `*`）——一个皮肤不该能把整站排版掀了

能换的东西里，最容易做出差异的三组：

| 想改 | 改这些令牌 |
|---|---|
| 整窗底色 | `--bg-void`（设成带 alpha 的 rgba 即可透出桌面） |
| **磨砂玻璃**（轻，推荐） | `--window-frost: blur(14px)` + `--window-frost-os: none` |
| 更强：连桌面一起模糊 | 把 `--window-frost-os` 改成 `acrylic`（DWM 系统级、无强度可调，偏重；仅库窗口） |

### 颜色混合配方

CSS 混合**不跨窗口边界**：`mix-blend-mode` 只混合 DOM 内部图层，碰不到桌面像素；
唯一能读到窗口背后像素的是 `backdrop-filter`，所以调色要写在 `--window-frost`
的滤镜链里（可串 `saturate` / `hue-rotate` / `sepia` / `brightness` /
`contrast` / `grayscale`）。

| 想要的效果 | 写法 |
|---|---|
| 冷色调（液态玻璃默认） | `--window-frost: blur(14px) saturate(128%) hue-rotate(-5deg)` |
| 暖色调 | `blur(14px) sepia(.10) hue-rotate(-12deg)` |
| 低饱和高级灰 | `blur(14px) saturate(.65) brightness(1.03)` |
| 给壁纸染一层冷色 | `--window-frost-tint: rgba(96,140,235,.06)` |
| 色罩与窗口内图层混合 | `--window-frost-tint-blend: soft-light` / `overlay` / `color` |
| 光斑与底色混合 | 开 `--ambient-1/2/3` 后设 `--window-blend-mode: screen` |

> 如果滤镜链看起来没作用，说明 WebView2 没采样窗口外像素：
> 把 `--window-frost-os` 设为 `acrylic`，让 DWM 把模糊桌面绘进窗口后再叠滤镜。
| 背景光斑/扫光/颗粒/暗角 | `--ambient-1/2/3`、`--ambient-sheen`、`--ambient-grain`、`--ambient-vignette`、`--ambient-logo`（全设 `transparent` / `0` 即得零背景色） |
| 标题栏 | `--titlebar-h`、`--titlebar-bg`、`--titlebar-fg`、`--titlebar-close-hover` |
| 所有下拉/菜单/模态底色 | `--bg-pop`（一处配置，六处生效；浅色皮肤务必设浅色，否则黑字看不清） |

> 窗口是无边框的（`decorations: false`），标题栏由应用自绘，
> 所以它能像面板一样被皮肤改材质；也可以把 `--titlebar-bg` 设成 `transparent`
> 让它隐进背景。
- **禁止远程 `@import`**（`http://` / `https://` / `//`），不允许联网领取样式
- 禁止 `javascript:`、`expression()`、`behavior:`
- CSS 文件不超过 256KB
- 所有声明的路径必须是**相对路径**，且不能越出插件目录（不能出现 `..`）

皮肤的 `id` 全局唯一；`scopes` 决定只作用于 `library`、只作用于 `dock`
还是两者都作用于。

## 注意

- 皮肤插件**没有 JS 执行权限**，这是刻意的：换皮肤不应该需要授权。
- 需要脚本能力的插件（搜索 / 扫描）走 L1/L2，格式见根目录
  `PLUGIN-ARCHITECTURE.md`。
