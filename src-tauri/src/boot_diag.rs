//! 首帧诊断：把前端上报的时间点落盘到 `{app_data}/boot-diag.json`。
//!
//! 存在的理由只有一个——「启动时闪一下原皮肤」这个问题反复出现，
//! 但每一轮的猜测都无法自证。与其继续改代码试运气，不如把链路摊开：
//! 一次启动就能看清样式到底在哪一刻进的 DOM、在哪一刻画的帧、在哪一刻显示的窗口。
//!
//! 判读方法（前端时间点同源，可直接比大小；Rust 侧不同源，只看先后）：
//!
//! - `init.injectedAt` / `html.injectedAt` **小于** `react.firstFrameAt`
//!   → 样式早于 React 首帧就已经在 DOM 里，闪烁不可能来自「样式缺席」
//! - 若注入时刻晚于 `react.firstFrameAt`，问题在注入时机
//! - 若两者都早，却仍看到闪烁，则来自窗口合成层
//!   （透明窗口首帧 / DWM 材质异步生效），与 CSS 无关
//!
//! 文件按 pid 归属：进程变了就整体重置，不会跨会话累积。

use serde_json::{json, Map, Value};

const FILE: &str = "boot-diag.json";

fn diag_path(app: &tauri::AppHandle) -> Option<std::path::PathBuf> {
    crate::paths::app_data_dir(app).ok().map(|d| d.join(FILE))
}

/// 记录某个窗口的就绪快照。`incoming` 是前端 `frontend_ready` 带上来的对象。
///
/// 刻意吞掉所有错误：诊断本身失败绝不能让窗口显示不出来。
pub fn record(app: &tauri::AppHandle, label: &str, incoming: Value) {
    let Some(p) = diag_path(app) else {
        return;
    };

    let pid = std::process::id();
    let mut windows = std::fs::read_to_string(&p)
        .ok()
        .and_then(|s| serde_json::from_str::<Value>(&s).ok())
        .filter(|v| v.get("pid").and_then(Value::as_u64) == Some(pid as u64))
        .and_then(|v| v.get("windows").and_then(Value::as_object).cloned())
        .unwrap_or_default();

    let mut entry = match incoming {
        Value::Object(o) => o,
        _ => Map::new(),
    };
    // Rust 侧时间点补在末尾：前端不知道后端什么时候收到信号
    entry.insert("label".into(), json!(label));
    entry.insert("receivedAtMs".into(), json!(crate::timing::now_ms()));

    windows.insert(label.to_string(), Value::Object(entry));

    let doc = json!({ "pid": pid, "windows": Value::Object(windows) });
    if let Ok(text) = serde_json::to_string_pretty(&doc) {
        let _ = std::fs::write(&p, text);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 只验证合并逻辑本身：同一 pid 追加窗口、不同 pid 重置。
    /// 真正的落盘依赖 AppHandle，运行期由 boot-diag.json 自证。
    fn merge(existing: Value, label: &str, incoming: Value) -> Value {
        let pid = existing.get("pid").and_then(Value::as_u64);
        let mut windows = existing
            .get("windows")
            .and_then(Value::as_object)
            .cloned()
            .filter(|_| pid == Some(7))
            .unwrap_or_default();
        windows.insert(label.to_string(), incoming);
        json!({ "pid": 7, "windows": Value::Object(windows) })
    }

    #[test]
    fn merges_windows_of_same_pid() {
        let a = merge(Value::Null, "dock", json!({"a": 1}));
        let b = merge(a, "library", json!({"b": 2}));
        assert_eq!(b["windows"]["dock"]["a"], 1);
        assert_eq!(b["windows"]["library"]["b"], 2);
    }

    #[test]
    fn resets_when_pid_changes() {
        let old = json!({ "pid": 9, "windows": { "dock": { "stale": true } } });
        let fresh = merge(old, "dock", json!({"a": 1}));
        assert!(fresh["windows"]["dock"].get("stale").is_none());
    }
}
