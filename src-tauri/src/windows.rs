//! 窗口相关的命令：便捷栏尺寸自适应、库窗口显示。

use tauri::Manager;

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

    w.show().map_err(|e| e.to_string())?;
    let _ = w.unminimize();
    w.set_focus().map_err(|e| e.to_string())?;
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
        // 关闭后窗口被销毁，show_library_window 会按配置重建，热键唤醒不受影响
        "close" => w.close().map_err(|e| format!("关闭失败: {e}")),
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
