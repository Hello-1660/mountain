//! 窗口相关的命令：便捷栏尺寸自适应、库窗口显示。
//!
//! 显示时机：窗口默认隐藏，前端把皮肤样式真正注入 DOM 后才发
//! `frontend_ready`，此时才 show —— 避免启动时闪一下默认外观。
//! 若前端异常没发信号，`spawn_show_fallback` 会在 1.5s 后强制显示，
//! 保证窗口永远不会"打不开"。

use std::collections::HashSet;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, OnceLock};
use std::time::Duration;

use tauri::Manager;

/// library 窗口刚被用户关闭（需要等旧句柄从管理器消失后再重建）
static LIBRARY_CLOSED: AtomicBool = AtomicBool::new(false);

/// 已经完成首帧皮肤注入的窗口 label
fn ready_set() -> &'static Mutex<HashSet<String>> {
    static CELL: OnceLock<Mutex<HashSet<String>>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(HashSet::new()))
}

/// 用户已经请求显示、但还在等前端就绪的窗口 label
fn pending_set() -> &'static Mutex<HashSet<String>> {
    static CELL: OnceLock<Mutex<HashSet<String>>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(HashSet::new()))
}

fn mark_ready(label: &str) {
    match ready_set().lock() {
        Ok(mut g) => { g.insert(label.to_string()); }
        Err(p) => { p.into_inner().insert(label.to_string()); }
    }
}

fn clear_ready(label: &str) {
    match ready_set().lock() {
        Ok(mut g) => { g.remove(label); }
        Err(p) => { p.into_inner().remove(label); }
    }
}

fn is_ready(label: &str) -> bool {
    match ready_set().lock() {
        Ok(g) => g.contains(label),
        Err(p) => p.into_inner().contains(label),
    }
}

fn set_pending(label: &str) {
    match pending_set().lock() {
        Ok(mut g) => { g.insert(label.to_string()); }
        Err(p) => { p.into_inner().insert(label.to_string()); }
    }
}

/// 取走待显示意图（返回 true 表示确实有待处理的请求）
fn take_pending(label: &str) -> bool {
    match pending_set().lock() {
        Ok(mut g) => g.remove(label),
        Err(p) => p.into_inner().remove(label),
    }
}

/// 兜底：万一前端 JS 报错没发就绪信号，延时强制显示窗口。
/// 只是可能闪一下，总比窗口永远不出现好。
fn spawn_show_fallback(app: tauri::AppHandle, label: &'static str, delay_ms: u64) {
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(delay_ms));
        if let Some(w) = app.get_webview_window(label) {
            if !is_ready(label) || take_pending(label) {
                // 走到这里说明前端没在时限内发出就绪信号：皮肤可能还没注入，
                // 这一帧大概率会闪。日志留下痕迹，便于区分「正常显示」与「兜底显示」。
                eprintln!(
                    "[skin-boot] 兜底显示 label={label}（未按时就绪，可能闪一帧；查 boot-diag.json）"
                );
                let _ = w.show();
            }
        }
    });
}

/// 前端首帧皮肤注入完成后调用：标记就绪，并在需要时显示窗口。
///
/// dock 在启动时就该显示；library 只在用户已经请求打开（pending）时才显示，
/// 否则会违反"按快捷键才弹出"的行为。
///
/// `diag` 是前端收集的首帧时间点，落盘到 `boot-diag.json`（见 [`crate::boot_diag`]）。
/// 它是纯诊断数据，缺失或格式不对都不影响显示。
#[tauri::command]
pub fn frontend_ready(
    app: tauri::AppHandle,
    label: String,
    diag: Option<serde_json::Value>,
) -> Result<(), String> {
    let label = label.trim();
    if label.is_empty() {
        return Err("窗口 label 为空".into());
    }
    if let Some(d) = diag {
        crate::boot_diag::record(&app, label, d);
    }
    let should_show = label == "dock" || take_pending(label);
    mark_ready(label);

    let w = app
        .get_webview_window(label)
        .ok_or_else(|| format!("找不到窗口：{label}"))?;
    if should_show {
        eprintln!("[skin-boot] 显示窗口 label={label}");
        w.show().map_err(|e| e.to_string())?;
        // dock 是常驻最底层、不抢焦点的窗口（platform::disable_dock_activation），
        // 只有 library 才需要主动聚焦
        if label == "library" {
            w.set_focus().map_err(|e| e.to_string())?;
        }
    }
    Ok(())
}

/// 启动时给 dock 挂兜底显示（dock 窗口在配置里是 visible:false）
pub fn arm_dock_fallback(app: tauri::AppHandle) {
    spawn_show_fallback(app, "dock", 1500);
}

/// dock 窗口固定高度（px）。几何精算值：
/// 磁贴 74 + hover 放大 1.28×（94.72）+ 上移 5 + items 底留 8 = 111.72
/// （紧凑布局：磁贴间距 13px，放大边缘与相邻图标留 ~2.6px）
/// → items 113；strip padding 10 → 123；shell 底留 8 → 131，取 132 留 1px 抗锯齿余量。
const DOCK_WINDOW_HEIGHT: f64 = 136.0;

/// dock 内容与窗口边缘的水平余量合计（px）：
/// 两侧把手 28×2 + strip padding 5×2 + shell padding 10×2 = 86
const DOCK_CHROME_PADDING_X: f64 = 86.0;

/// 便捷栏宽度自适应：按前端测量的**内容真实宽度**（items.scrollWidth，
/// 不受窗口压缩影响，避免"窗口压内容→测不到真实宽→永远撑不大"的死锁）
/// 设置窗口尺寸；高度恒为 DOCK_WINDOW_HEIGHT。
/// 位置保持：宽度未变则完全不动窗口；宽度变化时以原窗口中心对称伸缩，
/// 不强制回屏幕中心——用户拖动过的位置不会因增删应用被重置。
#[tauri::command]
pub async fn fit_dock_size(app: tauri::AppHandle, content_width: f64) -> Result<(), String> {
    let w = app
        .get_webview_window("dock")
        .ok_or_else(|| "dock 窗口不存在".to_string())?;
    let monitor = w.current_monitor().map_err(|e| e.to_string())?;
    let (mw, _mh) = monitor
        .map(|m| {
            let s = m.size();
            (s.width as f64, s.height as f64)
        })
        .unwrap_or((1920.0, 1080.0));
    let width = (content_width + DOCK_CHROME_PADDING_X)
        .round()
        .max(320.0)
        .min(mw - 80.0);

    // 统一到物理像素：outer_size/outer_position 与 set_size/set_position 都在物理空间
    let scale = w.scale_factor().unwrap_or(1.0).max(0.5);
    let new_w_phys = (width * scale).round() as i32;
    let new_h_phys = (DOCK_WINDOW_HEIGHT * scale).round() as i32;
    let screen_w_phys = (mw * scale).round() as i32;

    let old_w_phys = w.outer_size().ok().map(|s| s.width as i32);
    let old_pos = w.outer_position().ok();

    w.set_size(tauri::PhysicalSize::new(new_w_phys, new_h_phys))
        .map_err(|e| e.to_string())?;

    if let (Some(ow), Some(op)) = (old_w_phys, old_pos) {
        let dw = new_w_phys - ow;
        if dw != 0 {
            // 以原窗口中心为基准对称伸缩：栏体视觉位置不跳
            let nx = (op.x as i32 - dw / 2)
                .max(0)
                .min((screen_w_phys - new_w_phys).max(0));
            let _ = w.set_position(tauri::PhysicalPosition::new(nx, op.y as i32));
        }
    }
    Ok(())
}

/// 异步打开库窗口：避免在 Windows/WebView2 上通过同步 command 操作窗口时卡住或无效；
/// 若启动时未注册到管理器，则按配置即时创建。
/// 托盘菜单与全局快捷键直接调用本函数，无需再走 IPC。
#[tauri::command]
pub async fn show_library_window(app: tauri::AppHandle) -> Result<(), String> {
    // 刚关闭过：等旧窗口句柄从管理器里真正移除。
    // 否则极短时间内重开会拿到正在销毁的僵尸句柄，于是不走重建分支，
    // 新 WebView 永远不会被创建，只能等 1.5s 兜底 show 一个死窗口。
    // 正常路径（首次启动、已就绪）不会进这个循环，零额外延迟。
    if LIBRARY_CLOSED.swap(false, Ordering::SeqCst) {
        for _ in 0..15 {
            if app.get_webview_window("library").is_none() {
                break;
            }
            std::thread::sleep(Duration::from_millis(20));
        }
    }

    let w = if let Some(w) = app.get_webview_window("library") {
        w
    } else {
        let conf = app
            .config()
            .app
            .windows
            .iter()
            .find(|c| c.label.as_str() == "library")
            .ok_or_else(|| "配置中缺少 label 为 library 的窗口".to_string())?;
        // 新建窗口 = 新的 WebView，旧的 ready 标记失效，必须重新等就绪
        clear_ready("library");
        tauri::WebviewWindowBuilder::from_config(&app, conf)
            .map_err(|e| e.to_string())?
            .build()
            .map_err(|e| e.to_string())?
    };

    // 运行时兜底：窗口配置是编译期嵌入二进制的，旧二进制可能仍带系统装饰，
    // 会与自绘标题栏叠成两条。这里每次显示都强制关一次，与 tauri.conf.json
    // 里的 decorations:false 互为保险（重复调用是幂等的）。
    w.set_decorations(false)
        .map_err(|e| format!("关闭系统装饰失败: {e}"))?;

    if is_ready("library") {
        w.show().map_err(|e| e.to_string())?;
        let _ = w.unminimize();
        w.set_focus().map_err(|e| e.to_string())?;
    } else {
        // 还没注入皮肤：先记下意图，等 frontend_ready 再显示
        set_pending("library");
        spawn_show_fallback(app.clone(), "library", 1500);
    }
    Ok(())
}

/// 自绘标题栏的窗口控制。
///
/// 不走前端 `@tauri-apps/api/window`：那条路径在"运行时才关掉系统装饰"的窗口上
/// 表现不稳定，而这里用的是和 `show_library_window` 同一个 AppHandle 查窗口，
/// 与其余 33 个 IPC 命令同构，出问题也更容易定位。
#[tauri::command]
pub fn window_action(app: tauri::AppHandle, action: String) -> Result<(), String> {
    let w = app
        .get_webview_window("library")
        .ok_or_else(|| "找不到 library 窗口".to_string())?;

    match action.trim() {
        "minimize" => w.minimize().map_err(|e| format!("最小化失败: {e}")),
        "toggle-maximize" => {
            if w.is_maximized().map_err(|e| format!("读取最大化状态失败: {e}"))? {
                w.unmaximize().map_err(|e| format!("还原失败: {e}"))
            } else {
                w.maximize().map_err(|e| format!("最大化失败: {e}"))
            }
        }
        // 关闭 = 真正销毁窗口，释放 WebView 进程。
        //
        // 关键：必须同时清掉该窗口的「已就绪」标记和待显示意图。
        // 否则重建时 is_ready("library") 仍为 true，show_library_window
        // 会直接 show 一个正在重新加载的空白页面 —— 那就是
        // 「销毁后重开会闪一下默认外观」的原因。
        // 清掉之后，重建路径会走 pending → 等新 WebView 发 frontend_ready
        // → 皮肤已注入 DOM 才 show，因此销毁后重开同样不闪。
        "close" => {
            clear_ready("library");
            take_pending("library");
            LIBRARY_CLOSED.store(true, Ordering::SeqCst);
            w.close().map_err(|e| format!("关闭失败: {e}"))
        }
        other => Err(format!("未知的窗口动作：{other}")),
    }
}

/// 设置库窗口的 OS 级背景材质（acrylic / mica / none）。
///
/// 皮肤是纯 CSS、不能自己调 IPC，所以由前端 `useActiveSkin` 读取皮肤里的
/// `--window-frost` 声明，把"想要磨砂"这个意图翻译成这里的窗口能力。
/// HWND 通过原始指针值传递，避开 tauri 与本项目可能使用不同 `windows` crate
/// 小版本导致的类型不一致。
fn normalize_backdrop_kind(raw: &str) -> Option<String> {
    let k = raw.trim().to_lowercase();
    matches!(k.as_str(), "acrylic" | "mica" | "none" | "").then_some(k)
}

#[tauri::command]
pub fn set_window_backdrop(app: tauri::AppHandle, kind: String) -> Result<(), String> {
    let kind = normalize_backdrop_kind(&kind)
        .ok_or_else(|| format!("未知的窗口背景材质：{kind}"))?;

    #[cfg(target_os = "windows")]
    {
        use std::ffi::c_void;
        use tauri::Manager;

        let w = app
            .get_webview_window("library")
            .ok_or_else(|| "找不到 library 窗口".to_string())?;
        let raw = w.hwnd().map_err(|e| format!("获取 HWND 失败: {e}"))?.0 as isize;
        let hwnd = windows::Win32::Foundation::HWND(raw as *mut c_void);
        crate::backdrop::apply(hwnd, &kind);
    }

    #[cfg(not(target_os = "windows"))]
    {
        let _ = (&app, &kind);
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn backdrop_kind_whitelist() {
        assert_eq!(normalize_backdrop_kind("ACRYLIC").as_deref(), Some("acrylic"));
        assert_eq!(normalize_backdrop_kind(" mica ").as_deref(), Some("mica"));
        assert_eq!(normalize_backdrop_kind("none").as_deref(), Some("none"));
        assert_eq!(normalize_backdrop_kind("").as_deref(), Some(""));
        assert_eq!(normalize_backdrop_kind("blur(20px)"), None);
        assert_eq!(normalize_backdrop_kind("acrylic; DROP TABLE"), None);
    }
}
