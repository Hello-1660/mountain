//! 首屏数据注入：让前端**第一次 render 就有完整数据**。
//!
//! 为什么需要它：即使皮肤样式已经在首帧之前注入，界面仍然会"跳一下"——
//! 因为数据是异步来的。以便捷栏为例，真实时序是：
//!
//! ```text
//! React 首次 render  → store 还是 null → 渲染空条
//! IPC load_store 回来 → setStore     → 磁贴"啪"地出现
//! ```
//!
//! 那两帧之间用户看到的是一个没有内容的壳。修法不是把 IPC 调快，而是**不让它存在**：
//! 宿主在 WebView 创建之前就把数据写进 `window.__MT_BOOT_DATA__`，
//! 前端用 `useState(初值)` 同步读到，第一次 render 直接是完整界面。
//!
//! 结构与 [`crate::skin_boot`] 同构（同一个时序问题，同一套解法）：
//! 构造期预读作为兜底，`initialization_script()` 在实际创建 WebView 时重新读盘。
//!
//! 数据按窗口裁剪：`dock` 用不到几千条应用目录，脚本里直接丢掉。
//! 体积超限时整体放弃注入——首屏数据只是「更快」，绝不能拖慢启动。

use std::sync::OnceLock;

use serde_json::{json, Value};
use tauri::{plugin::Plugin, Wry};

/// 注入脚本的体积上限。超过就放弃注入，前端自动退回 IPC 异步加载。
const MAX_BOOT_BYTES: usize = 512 * 1024;

pub struct BootData {
    app: OnceLock<tauri::AppHandle>,
    /// 构造期（AppHandle 尚不存在）预读的数据
    bootstrap: String,
}

/// 构造期直接读文件：此时没有 `AppHandle`，也还没有任何内存缓存，
/// 读到的就是上次落盘的快照，正好是首屏需要的。
fn read_json_file(name: &str) -> Option<Value> {
    let p = crate::paths::boot_app_data_dir()?.join(name);
    let text = std::fs::read_to_string(p).ok()?;
    serde_json::from_str(&text).ok()
}

fn read_store(app: Option<&tauri::AppHandle>) -> Option<Value> {
    match app {
        // 运行时：走正式加载路径，保证与 IPC `load_store` 完全一致
        Some(a) => crate::store::load(a)
            .ok()
            .and_then(|s| serde_json::to_value(s).ok()),
        None => read_json_file("store.json"),
    }
}

fn read_catalog(app: Option<&tauri::AppHandle>) -> Option<Value> {
    match app {
        Some(a) => crate::catalog::load(a)
            .ok()
            .and_then(|d| serde_json::to_value(d).ok()),
        None => read_json_file("catalog.json"),
    }
}

/// 组装首屏数据；超限返回 `Value::Null` 表示放弃注入。
///
/// 拆成纯函数（读盘在外层）是为了可测：直接调 `build` 会读真实 APPDATA，
/// 测试会跟着用户机器的数据变化，那就不叫测试了。
fn assemble(store: Option<Value>, catalog: Option<Value>) -> Value {
    let Some(store) = store else {
        // 没有 store 就没有首屏可言：前端会走 IPC，行为与改造前一致
        return Value::Null;
    };

    let mut out = json!({ "store": store });
    if let Some(catalog) = catalog {
        out["catalog"] = catalog;
    }

    let size = serde_json::to_string(&out).map(|s| s.len()).unwrap_or(0);
    if size > MAX_BOOT_BYTES {
        // 先丢掉应用目录：它是可选的大块头，store 才是界面骨架
        if let Some(o) = out.as_object_mut() {
            o.remove("catalog");
        }
        let shrunk = serde_json::to_string(&out).map(|s| s.len()).unwrap_or(0);
        if shrunk > MAX_BOOT_BYTES {
            eprintln!("[boot-data] 首屏数据 {shrunk}B 超过上限 {MAX_BOOT_BYTES}B，放弃注入");
            return Value::Null;
        }
        eprintln!("[boot-data] 首屏数据 {size}B 超限，已丢弃 catalog（{shrunk}B）");
    }

    out
}

fn build(app: Option<&tauri::AppHandle>) -> Value {
    assemble(read_store(app), read_catalog(app))
}

/// 生成注入脚本。
///
/// `catalog` 在 dock 窗口用不到，脚本里按 label 直接删掉，
/// 避免几千条应用记录在常驻内存里白占位置。
fn boot_script(data: &Value) -> String {
    let js = serde_json::to_string(data).unwrap_or_else(|_| "null".to_string());
    // 与 skin_boot 同理：serde_json 不转义 `<`，字符串里出现 `</script>` 会截断脚本
    let js = js.replace('<', "\\u003c");
    let bytes = js.len();
    format!(
        r#"window.__MT_BOOT_DATA__={js};
(function(){{
  var d=window.__MT_BOOT_DATA__;
  if(!d||typeof d!=="object"){{return;}}
  var now=function(){{return window.performance&&performance.now?performance.now():Date.now();}};
  var m=window.__TAURI_INTERNALS__&&window.__TAURI_INTERNALS__.metadata;
  var label=m&&m.currentWindow&&m.currentWindow.label;
  if(label&&label!=="library"){{delete d.catalog;}}
  var diag=window.__MT_BOOT_DIAG__||(window.__MT_BOOT_DIAG__={{}});
  diag["data.at"]=now();
  diag["data.bytes"]={bytes};
  diag["data.label"]=label||"?";
}})();"#
    )
}

pub fn plugin() -> BootData {
    let bootstrap = boot_script(&build(None));
    BootData {
        app: OnceLock::new(),
        bootstrap,
    }
}

impl Plugin<Wry> for BootData {
    fn name(&self) -> &'static str {
        "boot-data"
    }

    fn initialize(
        &mut self,
        app: &tauri::AppHandle,
        _config: Value,
    ) -> Result<(), Box<dyn std::error::Error>> {
        let _ = self.app.set(app.clone());
        Ok(())
    }

    fn initialization_script(&self) -> Option<String> {
        Some(match self.app.get() {
            Some(app) => boot_script(&build(Some(app))),
            None => self.bootstrap.clone(),
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn script_embeds_payload_and_escapes_tags() {
        let data = json!({ "store": { "dock": [], "note": "</script>" } });
        let script = boot_script(&data);
        assert!(script.starts_with("window.__MT_BOOT_DATA__="));
        assert!(!script.contains("</script>"), "不得出现裸闭合标签");
        assert!(script.contains("delete d.catalog"));

        let first = script.lines().next().unwrap();
        let payload = &first["window.__MT_BOOT_DATA__=".len()..first.len() - 1];
        let back: Value = serde_json::from_str(payload).unwrap();
        assert_eq!(back["store"]["note"], "</script>");
    }

    #[test]
    fn dropped_when_store_missing() {
        // 没有 store（首次运行）→ 不注入，前端走 IPC 兜底
        assert_eq!(assemble(None, None), Value::Null);
        // 只有 catalog 也不行：没有 store 就没有界面骨架
        assert_eq!(assemble(None, Some(json!({ "apps": [] }))), Value::Null);
    }

    #[test]
    fn oversized_catalog_is_dropped_before_store() {
        // 造一个远超上限的 catalog：应当被丢掉，但 store 必须留下
        let big = "x".repeat(MAX_BOOT_BYTES);
        let out = assemble(
            Some(json!({ "dock": [] })),
            Some(json!({ "apps": [big] })),
        );
        assert!(out.get("catalog").is_none(), "超限时应丢弃 catalog");
        assert!(out.get("store").is_some(), "store 必须保留");
    }
}
