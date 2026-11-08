//! 运行期插件系统（W1 骨架）。
//!
//! 三层结构：
//! - [`dirs`]：插件目录与状态文件路径
//! - [`manifest`]：清单结构与三层校验（结构 / 语义 / 安全）
//! - [`registry`]：扫描目录、解析清单、维护可用与损坏条目
//!
//! 本模块只负责**发现**：不激活插件、不执行任何插件代码，也不暴露 IPC
//! （命令层在 W1-2 接入）。启动时由 [`init_async`] 在独立线程里跑，遵循
//! 「plugins discover 绝不进 setup() 同步路径」的性能红线。

pub mod builtins;
pub mod commands;
pub mod dirs;
pub mod manifest;
pub mod registry;
pub mod scan;
pub mod skin;

use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, OnceLock};

use serde::{Deserialize, Serialize};

use crate::timing;
use crate::util::{read_json_file, write_json_file};

// 命令层（W1-2）会用到 PluginKind / PluginManifest / BrokenEntry，
// 届时直接以 `plugins::manifest::PluginKind` 等形式引用，避免此处堆积未用的 re-export。
pub use registry::{PluginEntry, PluginRegistry};

/// 是否已完成首次发现（命令层用它区分"还没扫完"与"确实没有插件"）
static READY: AtomicBool = AtomicBool::new(false);

/// 插件启用状态与授权记录，落盘为 `plugins.json`
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginState {
    /// 显式启停：id → enabled。缺省时按默认规则判定
    #[serde(default)]
    pub enabled: HashMap<String, bool>,
    /// 已授权的权限（L2 首次启用时写入；授权校验在 W2 执行插件时生效）
    #[allow(dead_code)]
    #[serde(default)]
    pub authorized: HashMap<String, Vec<String>>,
    /// 被单独停用的**扫描源** id（`builtin-start-menu` 或 `pluginId::sourceId`）。
    /// 与插件级 `enabled` 分开：一个插件可以整体启用，但只关掉其中一个源。
    #[serde(default)]
    pub disabled_sources: Vec<String>,
    /// 插件自定义设置：pluginId → { key: value }
    #[serde(default)]
    pub settings: HashMap<String, serde_json::Value>,
    /// 被用户卸载的**内置插件** id：阻止下次启动自动复活
    #[serde(default)]
    pub removed_builtins: Vec<String>,
}

impl PluginState {
    /// 显式设置优先；否则**声明了外部进程能力的插件默认停用**
    /// （性能红线：L2 进程类不在启动时自动运行）
    pub fn is_enabled(&self, entry: &PluginEntry) -> bool {
        match self.enabled.get(entry.id()) {
            Some(v) => *v,
            None => !entry.needs_process(),
        }
    }
}

pub fn load_state(app: &tauri::AppHandle) -> PluginState {
    match dirs::state_path(app) {
        Ok(p) if p.exists() => read_json_file(&p).unwrap_or_default(),
        _ => PluginState::default(),
    }
}

pub fn save_state(app: &tauri::AppHandle, state: &PluginState) -> Result<(), String> {
    let p = dirs::state_path(app)?;
    write_json_file(&p, state)
}

fn cell() -> &'static Mutex<PluginRegistry> {
    static CELL: OnceLock<Mutex<PluginRegistry>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(PluginRegistry::default()))
}

/// 扫描一次插件目录并刷新全局注册表，返回本次结果。
///
/// 纯读取：只读目录、读若干 `manifest.json`、做少量 `exists()` 判断。
pub fn reload(app: &tauri::AppHandle) -> PluginRegistry {
    let _span = timing::span("plugins.discover");

    let mut reg = match dirs::plugins_dir(app) {
        Ok(dir) => PluginRegistry::discover(&dir),
        Err(e) => {
            eprintln!("[plugins] 插件目录不可用：{e}");
            PluginRegistry::default()
        }
    };

    let state = load_state(app);
    reg.apply_enabled(|e| state.is_enabled(e));

    let total = reg.len();
    let broken = reg.broken().len();
    let enabled = reg.plugins().iter().filter(|e| e.enabled).count();
    if total > 0 || broken > 0 {
        eprintln!("[plugins] 发现 {total} 个插件（{enabled} 个启用），{broken} 个不可用");
    }

    match cell().lock() {
        Ok(mut g) => *g = reg.clone(),
        Err(poisoned) => *poisoned.into_inner() = reg.clone(),
    }
    READY.store(true, Ordering::SeqCst);
    reg
}

/// 启动时调用：在**独立线程**做发现，绝不阻塞主循环
pub fn init_async(app: tauri::AppHandle) {
    let _ = tauri::async_runtime::spawn_blocking(move || {
        // 先把内置插件播撒到插件目录，再统一发现
        if let Err(e) = builtins::seed(&app) {
            eprintln!("[plugins] 预置内置插件失败：{e}");
        }
        reload(&app);
    });
}

/// 只读访问全局注册表（首次发现未完成时为空表，不会 panic）
pub fn with_registry<R>(f: impl FnOnce(&PluginRegistry) -> R) -> R {
    match cell().lock() {
        Ok(g) => f(&g),
        Err(poisoned) => f(&poisoned.into_inner()),
    }
}

pub fn is_ready() -> bool {
    READY.load(Ordering::SeqCst)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plugin_state_round_trips_disabled_sources() {
        let json = r#"{
          "enabled": { "com.example.a": false },
          "disabledSources": ["builtin-start-menu", "com.example.b::steam"]
        }"#;
        let st: PluginState = serde_json::from_str(json).expect("应能解析");
        assert_eq!(st.enabled.get("com.example.a"), Some(&false));
        assert_eq!(st.disabled_sources.len(), 2);
        assert!(st.disabled_sources.iter().any(|s| s == "builtin-start-menu"));

        // 写回后再读一遍，字段名必须是 camelCase（前端与旧文件都要认）
        let out = serde_json::to_string(&st).expect("应能序列化");
        assert!(out.contains("\"disabledSources\""));
        let again: PluginState = serde_json::from_str(&out).unwrap();
        assert_eq!(again.disabled_sources, st.disabled_sources);
    }

    #[test]
    fn old_state_file_without_new_field_still_loads() {
        // 老版本写下的 plugins.json 没有 disabledSources，必须能平滑读取
        let json = r#"{ "enabled": {}, "authorized": {} }"#;
        let st: PluginState = serde_json::from_str(json).expect("旧文件应可读");
        assert!(st.disabled_sources.is_empty());
    }
}
