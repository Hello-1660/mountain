//! 皮肤首帧：固定配置 + 宿主注入。
//!
//! 用户约定的方案：宿主**不遍历插件清单猜皮肤**，而是读一个固定配置文件
//! `{app_data}/active-skin.json`，里面只记录当前皮肤 CSS 的**相对路径**：
//!
//! ```json
//! { "path": "plugins/liquid-glass/skin.css", "id": "...", "scopes": ["library","dock"] }
//! ```
//!
//! - 切换皮肤时（`store::save_store`）改写这个 `path`
//! - 找不到该路径 → 回退 `DEFAULT_SKIN_PATH`；再找不到 → 内置外观（空 CSS）
//! - 每次创建 WebView 时，宿主读这个配置并把 CSS 通过
//!   `Plugin::initialization_script()` **直接写进 `<style>`**，
//!   发生在 HTML 解析与首次 paint 之前，不依赖前端任何异步链路
//!
//! 窗口销毁重建后，宿主依然从磁盘拿到确定的皮肤资源。

use std::path::{Path, PathBuf};
use std::sync::OnceLock;

use serde_json::{json, Value};
use tauri::{plugin::Plugin, Wry};

/// 固定配置文件名
const CONFIG_FILE: &str = "active-skin.json";
/// 指定路径找不到时的兜底皮肤
const DEFAULT_SKIN_PATH: &str = "plugins/aurora-skin/skin.css";

pub struct SkinBoot {
    app: OnceLock<tauri::AppHandle>,
    /// 构造阶段（AppHandle 尚不存在）预读的脚本，作为时序兜底
    bootstrap: String,
}

fn empty_boot() -> Value {
    json!({ "id": "", "css": "", "scopes": [] })
}

/// 相对路径必须落在 app_data_dir 内
fn safe_resolve(root: &Path, rel: &str) -> Option<PathBuf> {
    if rel.is_empty() || rel.contains("..") || rel.starts_with('/') {
        return None;
    }
    let p = root.join(rel);
    let canon_root = std::fs::canonicalize(root).ok()?;
    let canon = std::fs::canonicalize(&p).ok()?;
    if !canon.starts_with(&canon_root) {
        return None;
    }
    Some(canon)
}

/// 读固定配置 → 相对路径 → CSS；失败回退默认路径
fn read_active_skin_from(root: &Path) -> Value {
    let cfg: Value = std::fs::read_to_string(root.join(CONFIG_FILE))
        .ok()
        .and_then(|s| serde_json::from_str(&s).ok())
        .unwrap_or_else(|| json!({ "path": DEFAULT_SKIN_PATH }));

    let wanted = cfg.get("path").and_then(Value::as_str).unwrap_or("");
    // path 为空 = 用户明确选择「内置外观」，不回退默认皮肤
    if wanted.is_empty() {
        return empty_boot();
    }
    let mut used = wanted.to_string();
    let mut css = safe_resolve(root, wanted).and_then(|p| std::fs::read_to_string(p).ok());

    if css.is_none() {
        used = DEFAULT_SKIN_PATH.to_string();
        css = safe_resolve(root, DEFAULT_SKIN_PATH)
            .and_then(|p| std::fs::read_to_string(p).ok());
    }
    let Some(css) = css else {
        eprintln!("[skin-boot] 皮肤文件未找到，使用内置外观（wanted={wanted:?}）");
        return empty_boot();
    };

    let id = cfg.get("id").and_then(Value::as_str).unwrap_or("");
    let scopes = cfg.get("scopes").cloned().unwrap_or_else(|| json!([]));
    eprintln!("[skin-boot] 配置指向 {used}，css_len={}", css.len());
    json!({ "id": id, "css": css, "scopes": scopes, "path": used })
}

fn read_active_skin(app: &tauri::AppHandle) -> Value {
    match crate::paths::app_data_dir(app) {
        Ok(root) => read_active_skin_from(&root),
        Err(_) => empty_boot(),
    }
}

/// 切换皮肤时改写固定配置里的相对路径。
/// 由 `store::save_store` 调用，前端不需要感知这个文件的存在。
pub fn sync_config(app: &tauri::AppHandle, active_skin: Option<&str>) {
    let Ok(root) = crate::paths::app_data_dir(app) else {
        return;
    };
    sync_config_at(&root, active_skin);
}

fn sync_config_at(root: &Path, active_skin: Option<&str>) {
    let Some(id) = active_skin.filter(|s| !s.trim().is_empty()) else {
        write_config(root, &json!({ "path": "", "id": "", "scopes": [] }));
        return;
    };

    let plugins = root.join("plugins");
    if let Ok(entries) = std::fs::read_dir(plugins) {
        for entry in entries.flatten() {
            let dir = entry.path();
            let Ok(raw) = std::fs::read_to_string(dir.join("manifest.json")) else {
                continue;
            };
            let Ok(m) = serde_json::from_str::<Value>(&raw) else {
                continue;
            };
            if m.get("id").and_then(Value::as_str) != Some(id) {
                continue;
            }
            let css_rel = m
                .get("contributes")
                .and_then(|c| c.get("skin"))
                .and_then(|s| s.get("css"))
                .and_then(Value::as_str)
                .unwrap_or("skin.css");
            if css_rel.contains("..") || css_rel.contains('/') || css_rel.contains('\\') {
                break;
            }
            let scopes = m
                .get("contributes")
                .and_then(|c| c.get("skin"))
                .and_then(|s| s.get("scopes"))
                .cloned()
                .unwrap_or_else(|| json!(["library", "dock"]));
            let dir_name = dir
                .file_name()
                .map(|n| n.to_string_lossy().to_string())
                .unwrap_or_default();
            write_config(
                root,
                &json!({
                    "path": format!("plugins/{dir_name}/{css_rel}"),
                    "id": id,
                    "scopes": scopes,
                }),
            );
            return;
        }
    }
    // 插件找不到：留一个必然失效的路径，宿主会按约定回退默认皮肤
    write_config(
        root,
        &json!({ "path": format!("plugins/{id}/skin.css"), "id": id, "scopes": ["library","dock"] }),
    );
}

fn write_config(root: &Path, value: &Value) {
    let Ok(text) = serde_json::to_string_pretty(value) else {
        return;
    };
    if let Err(e) = std::fs::write(root.join(CONFIG_FILE), text) {
        eprintln!("[skin-boot] 写 {CONFIG_FILE} 失败：{e}");
    } else {
        eprintln!("[skin-boot] 配置已更新 path={:?}", value["path"]);
    }
}

/// 生成一段 init script：**直接创建 `<style>`**，不再依赖 index.html 的内联脚本。
///
/// 时序是这件事的全部难点。init script 在 document 刚创建、任何页面脚本之前执行，
/// 但此刻 `<html>` 往往还不存在（`document.documentElement === null`）。
/// 旧实现此时退化到 `DOMContentLoaded`——**那是错的**：
/// ES module 是 defer 语义，React 在 `DOMContentLoaded` 之前就完成了首次渲染，
/// 于是样式总是在第一帧之后才进 DOM，窗口显示出来就是「闪一下原皮肤」。
///
/// 现在改用 `MutationObserver` 监听 `document`：一旦 `<html>` 被解析器插入就立刻
/// append（微任务，仍在首次 paint 之前）。这条路径比 `DOMContentLoaded` 早整整一个阶段。
///
/// 同时把关键时间点记到 `window.__MT_BOOT_DIAG__`，随 `frontend_ready` 上报落盘，
/// 让「样式到底在哪一刻进的 DOM」可以自证（见 `boot_diag` 模块）。
fn boot_script(boot: &Value) -> String {
    let js = serde_json::to_string(boot).unwrap_or_else(|_| "null".to_string());
    // serde_json 不转义 `<`，CSS 里的 `</script>` 需要变成合法 JSON 转义
    let js = js.replace('<', "\\u003c");
    format!(
        r#"window.__MT_BOOT_SKIN__={js};
(function(){{
  var d=window.__MT_BOOT_SKIN__;
  var now=function(){{return window.performance&&performance.now?performance.now():Date.now();}};
  var diag=window.__MT_BOOT_DIAG__||(window.__MT_BOOT_DIAG__={{}});
  diag["init.at"]=now();
  diag["init.docEl"]=!!document.documentElement;
  diag["init.head"]=!!document.head;
  if(!d||typeof d.css!=="string"||!d.css){{diag["init.skip"]="no-css";return;}}
  var m=window.__TAURI_INTERNALS__&&window.__TAURI_INTERNALS__.metadata;
  var label=m&&m.currentWindow&&m.currentWindow.label;
  diag["init.label"]=label||"?";
  if(label&&Array.isArray(d.scopes)&&d.scopes.length&&d.scopes.indexOf(label)<0){{
    diag["init.skip"]="scope";return;
  }}
  var s=document.querySelector("style[data-plugin-skin]");
  if(!s){{
    s=document.createElement("style");
    s.setAttribute("data-plugin-skin","boot");
  }}
  // 内容以宿主读到的为准（可能是内联脚本抢先按缓存注入的旧版本）
  if(s.textContent!==d.css){{s.textContent=d.css;}}
  function attach(){{
    var h=document.head||document.documentElement;
    if(!h){{return false;}}
    if(!s.parentNode){{
      h.appendChild(s);
      diag["init.injectedAt"]=now();
    }}
    return true;
  }}
  // 皮肤必须永远排在 head 的最后一个。
  // index.css 的 :root 默认值、Vite 在 dev 下动态注入的样式表、生产构建的 <link>，
  // 全都会往 head 追加；而 CSS 变量层叠只看插入顺序，同特异性下后者胜。
  // 我们注入得比它们早（这正是为了首帧），如果不把自己保持到末尾，
  // 默认主题就会把整套皮肤盖掉——表现就是"闪一下原皮肤"。
  function keepLast(){{
    var h=document.head;
    if(h&&s.parentNode&&h.lastElementChild!==s){{h.appendChild(s);}}
  }}
  function watchHead(){{
    var h=document.head;
    if(!h){{return false;}}
    try{{
      var mo2=new MutationObserver(keepLast);
      mo2.observe(h,{{childList:true}});
      // 启动期结束后不再需要盯着：之后只有 HMR 才会动 head
      window.setTimeout(function(){{mo2.disconnect();}},12000);
    }}catch(e){{}}
    return true;
  }}
  if(attach()){{
    if(!watchHead()){{
      try{{
        var mo3=new MutationObserver(function(){{
          if(watchHead()){{mo3.disconnect();}}
        }});
        mo3.observe(document,{{childList:true,subtree:true}});
      }}catch(e){{}}
    }}
    return;
  }}
  // <html> 还没解析出来：监听 document，元素一出现就挂样式（早于首次 paint）
  try{{
    var mo=new MutationObserver(function(){{ if(attach()){{mo.disconnect(); if(!watchHead()){{watchHead();}}}} }});
    mo.observe(document,{{childList:true,subtree:true}});
    diag["init.pending"]="observer";
  }}catch(e){{
    // 极端情况下没有 MutationObserver：退回 DOMContentLoaded，聊胜于无
    document.addEventListener("DOMContentLoaded",function(){{ if(attach()){{watchHead();}} }});
    diag["init.pending"]="dcl";
  }}
}})();"#
    )
}

pub fn plugin() -> SkinBoot {
    // 构造发生在 Builder 阶段（早于 initialize / 窗口创建）：
    // 确保固定配置存在（老版本没有它），并预读一次脚本兜底。
    let bootstrap = match crate::paths::boot_app_data_dir() {
        Some(root) => {
            if !root.join(CONFIG_FILE).exists() {
                let current = std::fs::read_to_string(root.join("store.json"))
                    .ok()
                    .and_then(|s| serde_json::from_str::<Value>(&s).ok())
                    .and_then(|v| {
                        v.get("ui")?
                            .get("activeSkin")?
                            .as_str()
                            .map(String::from)
                    });
                sync_config_at(&root, current.as_deref());
            }
            boot_script(&read_active_skin_from(&root))
        }
        None => boot_script(&empty_boot()),
    };
    SkinBoot {
        app: OnceLock::new(),
        bootstrap,
    }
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
            Some(app) => boot_script(&read_active_skin(app)),
            None => {
                eprintln!("[skin-boot] 使用构造期预读（AppHandle 尚未就绪）");
                self.bootstrap.clone()
            }
        };
        Some(script)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    fn tmp(name: &str) -> PathBuf {
        let d = std::env::temp_dir().join(format!("mt-skin-cfg-{name}-{}", std::process::id()));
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
    fn sync_then_read_uses_configured_relative_path() {
        let d = tmp("ok");
        write(
            &d,
            "plugins/my-skin/manifest.json",
            r#"{"id":"com.test.skin","contributes":{"skin":{"css":"skin.css","scopes":["library","dock"]}}}"#,
        );
        write(&d, "plugins/my-skin/skin.css", ":root{--accent:#123;}");

        sync_config_at(&d, Some("com.test.skin"));
        let cfg: Value =
            serde_json::from_str(&fs::read_to_string(d.join(CONFIG_FILE)).unwrap()).unwrap();
        assert_eq!(cfg["path"], "plugins/my-skin/skin.css");

        let boot = read_active_skin_from(&d);
        assert_eq!(boot["css"], ":root{--accent:#123;}");
        assert_eq!(boot["id"], "com.test.skin");
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn missing_path_falls_back_to_default_skin() {
        let d = tmp("fallback");
        write(
            &d,
            CONFIG_FILE,
            r#"{"path":"plugins/gone/skin.css","id":"x","scopes":["library"]}"#,
        );
        write(&d, DEFAULT_SKIN_PATH, ":root{--default:1;}");
        let boot = read_active_skin_from(&d);
        assert_eq!(boot["css"], ":root{--default:1;}");
        assert_eq!(boot["path"], DEFAULT_SKIN_PATH);
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn no_skin_at_all_gives_empty_css() {
        let d = tmp("empty");
        let boot = read_active_skin_from(&d);
        assert_eq!(boot["css"], "");
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn builtin_selection_clears_path() {
        let d = tmp("builtin");
        write(&d, DEFAULT_SKIN_PATH, "x");
        sync_config_at(&d, None);
        let cfg: Value =
            serde_json::from_str(&fs::read_to_string(d.join(CONFIG_FILE)).unwrap()).unwrap();
        assert_eq!(cfg["path"], "");
        assert_eq!(read_active_skin_from(&d)["css"], "");
        fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn boot_script_injects_style_directly_and_roundtrips() {
        let css = "</script><b>\"x\" --accent:#fff;";
        let boot = json!({ "id": "a", "css": css, "scopes": ["library"] });
        let script = boot_script(&boot);
        assert!(script.contains("document.createElement(\"style\")"));
        assert!(script.contains("data-plugin-skin"));
        assert!(script.contains("keepLast"), "必须守住 head 末尾");
        assert!(!script.contains("</script>"), "不得出现裸闭合标签");

        let first = script.lines().next().unwrap();
        let payload = &first["window.__MT_BOOT_SKIN__=".len()..first.len() - 1];
        let back: Value = serde_json::from_str(payload).unwrap();
        assert_eq!(back["css"], css);
    }
}
