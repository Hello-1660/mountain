//! 启动耗时分段打点。
//!
//! 插件化改造会引入目录扫描、模块加载、子进程等新的启动环节，
//! 没有基线就无法判断「有没有变慢」。本模块提供统一的分段计时：
//!
//! - [`init`] 在进程最开始建立时间原点
//! - [`mark`] 打一个瞬时点（如 `app.ready`）
//! - [`span`] 记录一段耗时（如目录扫描、图标提取），`Span` 析构时写入
//! - 前端用 `mark_timing` 把 `performance.now()` 的阶段并入同一份报告
//!
//! 输出：进程 stderr（`[startup] ...`）+ IPC `startup_report` + 事件 `startup-timing`。

use serde::Serialize;
use std::sync::{Mutex, OnceLock};
use std::time::Instant;

use tauri::Emitter;

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Phase {
    pub label: String,
    /// 相对进程起点的毫秒数
    pub at_ms: f64,
    /// 该阶段自身耗时；瞬时点为 `None`
    #[serde(skip_serializing_if = "Option::is_none")]
    pub dur_ms: Option<f64>,
}

static T0: OnceLock<Instant> = OnceLock::new();
static PHASES: OnceLock<Mutex<Vec<Phase>>> = OnceLock::new();
/// 拿到 AppHandle 后即可向前端广播阶段变化
static HANDLE: OnceLock<tauri::AppHandle> = OnceLock::new();

/// 建立时间原点，必须在 `run()` 最开始调用
pub fn init() {
    let _ = T0.get_or_init(Instant::now);
}

/// 绑定 AppHandle（Ready 之后调用）
pub fn attach(app: tauri::AppHandle) {
    let _ = HANDLE.set(app);
}

fn broadcast() {
    if let Some(app) = HANDLE.get() {
        let _ = app.emit("startup-timing", snapshot());
    }
}

fn elapsed_ms() -> f64 {
    T0.get_or_init(Instant::now).elapsed().as_secs_f64() * 1000.0
}

/// 当前时刻（相对进程起点的毫秒数），供诊断类代码使用。
///
/// 和前端 `performance.now()` 不是同一个原点，跨端只能比先后顺序，不能比差值。
pub fn now_ms() -> f64 {
    elapsed_ms()
}

fn phases() -> &'static Mutex<Vec<Phase>> {
    PHASES.get_or_init(|| Mutex::new(Vec::new()))
}

fn push(p: Phase) {
    match phases().lock() {
        Ok(mut v) => v.push(p),
        Err(e) => {
            // 锁中毒不应影响主流程，退化成只打日志
            eprintln!("[startup] 记录阶段失败: {e}");
            return;
        }
    }
    broadcast();
}

/// 打一个瞬时点，返回相对进程起点的毫秒数
pub fn mark(label: &str) -> f64 {
    let at = elapsed_ms();
    push(Phase {
        label: label.to_string(),
        at_ms: at,
        dur_ms: None,
    });
    eprintln!("[startup] {label} @ {at:.1}ms");
    at
}

/// 记录一段耗时；返回的 guard 在离开作用域时写入
pub fn span(label: &str) -> Span {
    Span {
        label: label.to_string(),
        started: Instant::now(),
    }
}

pub struct Span {
    label: String,
    started: Instant,
}

impl Drop for Span {
    fn drop(&mut self) {
        let dur = self.started.elapsed().as_secs_f64() * 1000.0;
        push(Phase {
            label: self.label.clone(),
            at_ms: elapsed_ms(),
            dur_ms: Some(dur),
        });
        eprintln!("[startup] {} 用时 {:.1}ms", self.label, dur);
    }
}

/// 前端上报的阶段（`performance.now()` 测得的毫秒）
pub fn mark_external(label: &str, at_ms: f64, dur_ms: Option<f64>) {
    push(Phase {
        label: label.to_string(),
        at_ms,
        dur_ms,
    });
    match dur_ms {
        Some(d) => eprintln!("[startup] {label}（前端）用时 {d:.1}ms @ {at_ms:.1}ms"),
        None => eprintln!("[startup] {label}（前端）@ {at_ms:.1}ms"),
    }
}

pub fn snapshot() -> Vec<Phase> {
    phases()
        .lock()
        .map(|v| v.clone())
        .unwrap_or_else(|_| Vec::new())
}

/// 供前端 / 调试读取的完整阶段列表
#[tauri::command]
pub fn startup_report() -> Vec<Phase> {
    snapshot()
}

/// 打印完整阶段表（基线采集用：dev 控制台里一眼看全）
pub fn dump() {
    let all = snapshot();
    if all.is_empty() {
        return;
    }
    eprintln!("[startup] ── 启动耗时基线 ─────────────────────────");
    for p in &all {
        match p.dur_ms {
            Some(d) => eprintln!("[startup] {:>24}  {:>9.1}ms  (结束 {:>9.1}ms)", p.label, d, p.at_ms),
            None => eprintln!("[startup] {:>24}  {:>9}   (@ {:>9.1}ms)", p.label, "-", p.at_ms),
        }
    }
    eprintln!("[startup] ─────────────────────────────────────────");
}

/// 前端把自测的阶段并入同一份报告
#[tauri::command]
pub fn mark_timing(label: String, at_ms: f64, dur_ms: Option<f64>) {
    mark_external(&label, at_ms, dur_ms);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn records_marks_and_spans() {
        init();
        mark("unit.mark");
        {
            let _s = span("unit.span");
            std::thread::sleep(std::time::Duration::from_millis(15));
        }
        let all = snapshot();
        let m = all
            .iter()
            .find(|p| p.label == "unit.mark")
            .expect("瞬时点未记录");
        assert!(m.dur_ms.is_none(), "瞬时点不应带 dur_ms");
        let s = all
            .iter()
            .find(|p| p.label == "unit.span")
            .expect("区间未记录");
        let d = s.dur_ms.expect("区间应带 dur_ms");
        assert!(d >= 12.0, "区间耗时过小: {d}");
        assert!(s.at_ms >= m.at_ms, "区间应晚于瞬时点");
    }

    #[test]
    fn merges_external_phases() {
        init();
        mark_external("fe.unit", 42.0, Some(7.5));
        let all = snapshot();
        let p = all
            .iter()
            .find(|p| p.label == "fe.unit")
            .expect("前端阶段未并入");
        assert_eq!(p.at_ms, 42.0);
        assert_eq!(p.dur_ms, Some(7.5));
    }
}
