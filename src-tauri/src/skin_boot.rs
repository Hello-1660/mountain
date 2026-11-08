//! 皮肤首帧宿主注入。
//!
//! 之前的 localStorage 缓存由 WebView 自己持久化，窗口销毁重建后可能丢失，
//! 于是又露出默认外观。这里改由**宿主**在创建每个 WebView 时提供皮肤资源：
//!
//! 自定义 Tauri 插件的 `initialization_script()` 会在「global object 创建后、
//! HTML 解析前、任何页面脚本之前」执行，且每创建一个 WebView 都会调用一次。
//! 我们在那一刻读 `store.json` 拿到 activeSkin，再从插件目录读出对应
//! `skin.css`，把 `{id, css, scopes}` 挂到 `window.__MT_BOOT_SKIN__`。
//! `index.html` 的内联脚本随后同步把它写进 `<style>` —— 首帧必然带皮肤。
//!
//! 因为每次创建窗口都重新读文件，**重建窗口拿到的也是最新皮肤**，
//! 不依赖任何 WebView 侧持久化。前端 `useActiveSkin` 仍负责运行期切换与校验。

use std::path::{Path, PathBuf};
use std::sync::OnceLock;

use serde_json::{json, Value};
use tauri::{plugin::Plugin, Wry};

/// 与 tauri.conf.json 的 identifier 一致
const APP_IDENTIFIER: &str = "com.mountain.launcher";

pub struct SkinBoot {
    app: OnceLock<tauri::AppHandle>,
    /// 构造时（AppHandle 还不存在）预读的脚本，作为时序兜底
    bootstrap: String,
}

/// 不依赖 AppHandle 的数据目录：Windows 上 Tauri 的 app_data_dir 就是它
fn bootstrap_data_dir() -> Option<PathBuf> {
    #[cfg(windows)]
    {
        Some(PathBuf::from(std::env::var("APPDATA").ok()?).join(APP_IDENTIFIER))
    }
    #[cfg(not(windows))]
    {
        Some(
            PathBuf::from(std::env::var("HOME").ok()?)
                .join(".config")
                .join(APP_IDENTIFIER),
        )
    }
}

fn empty_boot() -> Value {
    json!({ "id": "", "css": "", "scopes": [] })
}

pub fn plugin() -> SkinBoot {
    // 构造发生在 Builder 阶段，早于任何 initialize / 窗口创建。
    // 先按平台路径预读一次，即便 initialize 时序不如预期也有 CSS 可用。
    let boot = bootstrap_data_dir()
        .and_then(|d| read_active_skin_from(&d))
        .unwrap_or_else(empty_boot);
    SkinBoot {
        app: OnceLock::new(),
        bootstrap: boot_script(&boot),
    }
}

/// 读 store.json → activeSkin → 插件目录里的 skin.css
fn read_active_skin(app: &tauri::AppHandle) -> Option<Value> {
    let root = crate::paths::app_data_dir(app).ok()?;
    read_active_skin_from(&root)
}

/// 纯读盘版本，便于单测；root 为 app_data_dir
fn read_active_skin_from(root: &Path) -> Option<Value> {
    let raw = std::fs::read_to_string(root.join("store.json")).ok()?;
    let store: Value = serde_json::from_str(&raw).ok()?;
    let id = store
        .get("ui")?
        .get("activeSkin")?
        .as_str()?
        .trim()
        .to_string();
    if id.is_empty() {
        return None;
    }

    let plugins_dir = root.join("plugins");
    for entry in std::fs::read_dir(plugins_dir).ok()?.flatten() {
        let dir = entry.path();
        let Ok(raw) = std::fs::read_to_string(dir.join("manifest.json")) else {
            continue;
        };
        let Ok(manifest) = serde_json::from_str::<Value>(&raw) else {
            continue;
        };
        if manifest.get("id").and_then(Value::as_str) != Some(id.as_str()) {
            continue;
        }
        let Some(skin) = manifest.get("contributes").and_then(|c| c.get("skin")) else {
            return None;
        };
        let Some(css_rel) = skin.get("css").and_then(Value::as_str) else {
            return None;
        };
        // 只允许插件目录内的纯文件名，防路径穿越
        if css_rel.is_empty()
            || css_rel.contains('/')
            || css_rel.contains('\\')
            || css_rel.contains("..")
        {
            return None;
        }
        let css = std::fs::read_to_string(dir.join(css_rel)).ok()?;
        let scopes: Vec<String> = skin
            .get("scopes")
            .and_then(Value::as_array)
            .map(|a| {
                a.iter()
                    .filter_map(|v| v.as_str().map(String::from))
                    .collect()
            })
            .unwrap_or_else(|| vec!["library".into(), "dock".into()]);
        return Some(json!({ "id": id, "css": css, "scopes": scopes }));
    }
    None
}

impl Plugin<Wry> for SkinBoot {
    fn name(&self) -> &'static str {
        "skin-boot"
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
        let script = match self.app.get() {
            Some(app) => {
                let boot = read_active_skin(app).unwrap_or_else(empty_boot);
                eprintln!(
                    "[skin-boot] 窗口创建：id={:?} css_len={}",
                    boot["id"].as_str().unwrap_or(""),
                    boot["css"].as_str().unwrap_or("").len()
                );
                boot_script(&boot)
            }
            None => {
                eprintln!("[skin-boot] 窗口创建：使用构造期预读（AppHandle 尚未就绪）");
                self.bootstrap.clone()
            }
        };
        Some(script)
    }
}

/// 把皮肤资源包成一段 init script。
/// serde_json 不转义 `<`，而 CSS 里可能出现 `</script>` 之类片段，
/// 这里把 `<` 统一换成合法 JSON 转义 `\u003c`（解析回来仍是 `<`）。
fn boot_script(boot: &Value) -> String {
    let js = serde_json::to_string(boot).unwrap_or_else(|_| "null".to_string());
    // init script 被包在 IIFE 里，必须显式挂到 window
    format!("window.__MT_BOOT_SKIN__={};", js.replace('<', "\\u003c"))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    fn tmp(name: &str) -> std::path::PathBuf {
        let d = std::env::temp_dir().join(format!("mt-skin-boot-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&d);
        fs::create_dir_all(d.join("plugins/my-skin")).unwrap();
        d
    }

    fn write(d: &Path, rel: &str, body: &str) {
        let p = d.join(rel);
        fs::create_dir_all(p.parent().unwrap()).unwrap();
        fs::write(p, body).unwrap();
    }

    #[test]
    fn reads_active_skin_css_from_plugin_dir() {
        let d = tmp("ok");
        write(&d, "store.json", r#"{"ui":{"activeSkin":"com.test.skin"}}"#);
        write(
            &d,
            "plugins/my-skin/manifest.json",
            r#"{"id":"com.test.skin","contributes":{"skin":{"css":"skin.css","scopes":["library","dock"]}}}"#,
        );
        write(&d, "plugins/my-skin/skin.css", ":root{--accent:#123;}");

        let v = read_active_skin_from(&d).expect("应读到皮肤");
        assert_eq!(v["id"], "com.test.skin");
        assert_eq!(v["css"], ":root{--accent:#123;}");
        assert_eq!(v["scopes"][0], "library");
        assert_eq!(v["scopes"][1], "dock");
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn no_active_skin_means_no_boot_css() {
        let d = tmp("empty");
        write(&d, "store.json", r#"{"ui":{}}"#);
        assert!(read_active_skin_from(&d).is_none());
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn rejects_path_traversal_and_unknown_id() {
        let d = tmp("safe");
        write(&d, "store.json", r#"{"ui":{"activeSkin":"com.test.skin"}}"#);
        write(
            &d,
            "plugins/my-skin/manifest.json",
            r#"{"id":"com.test.skin","contributes":{"skin":{"css":"../../secret.css"}}}"#,
        );
        write(&d, "plugins/my-skin/skin.css", "x");
        assert!(read_active_skin_from(&d).is_none(), "路径穿越必须被拒");

        write(&d, "store.json", r#"{"ui":{"activeSkin":"com.other"}}"#);
        assert!(read_active_skin_from(&d).is_none(), "id 不匹配必须为空");
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn boot_script_is_self_contained_and_roundtrips() {
        let css = "</script><b>\"x\" --accent: #fff;";
        let boot = json!({ "id": "a", "css": css, "scopes": ["library"] });
        let script = boot_script(&boot);
        assert!(!script.contains("</script>"), "不得出现裸闭合标签");
        assert!(script.starts_with("window.__MT_BOOT_SKIN__="));
        assert!(script.ends_with(';'));
        // 去掉前缀与分号后应能无损解析回原值
        let prefix = "window.__MT_BOOT_SKIN__=".len();
        let payload = &script[prefix..script.len() - 1];
        let back: Value = serde_json::from_str(payload).unwrap();
        assert_eq!(back["css"], css);
        assert_eq!(back["scopes"][0], "library");
    }
}
