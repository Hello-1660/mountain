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
| `aurora-skin/` | skin（L0） | 只覆写 CSS 变量换配色，不含脚本，作用于 library + dock |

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

约束（由后端静态校验，不满足会直接拒绝并在设置面板标红）：

- 只能覆写 `src/styles/tokens.css` 里的 `--*` 变量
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
