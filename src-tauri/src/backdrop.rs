//! OS 级窗口背景材质（Windows DWM）。
//!
//! 为什么需要它：透明 WebView2 窗口里，CSS 的 `backdrop-filter` 未必能采样到
//! **窗口外**的桌面像素（各 WebView2 版本表现不一致）。DWM 的
//! `DWMWA_SYSTEMBACKDROP_TYPE` 是系统合成器提供的亚克力/云母材质，
//! 能可靠地模糊桌面 —— 这才是"磨砂玻璃"的确定实现。
//!
//! CSS 那一层仍然保留：它负责窗口**内部**的层次模糊，两者职责不同。
//!
//! 兼容性：该属性需要 Windows 11 22H2+。旧系统上调用会失败，
//! 这里只记录日志、不向上传播错误，皮肤功能不受影响。

#![allow(dead_code)]

#[cfg(target_os = "windows")]
pub fn apply(hwnd: windows::Win32::Foundation::HWND, kind: &str) {
    use std::ffi::c_void;
    use windows::Win32::Graphics::Dwm::{
        DwmSetWindowAttribute, DWMSBT_MAINWINDOW, DWMSBT_NONE, DWMSBT_TRANSIENTWINDOW,
        DWMWA_SYSTEMBACKDROP_TYPE,
    };

    // 亚克力 = 明显的磨砂；云母 = 更轻、偏色调；none = 恢复
    let value: i32 = match kind {
        "acrylic" => DWMSBT_TRANSIENTWINDOW.0,
        "mica" => DWMSBT_MAINWINDOW.0,
        "none" | "" => DWMSBT_NONE.0,
        other => {
            eprintln!("[backdrop] 未知材质：{other}");
            return;
        }
    };

    let result = unsafe {
        DwmSetWindowAttribute(
            hwnd,
            DWMWA_SYSTEMBACKDROP_TYPE,
            &value as *const i32 as *const c_void,
            std::mem::size_of::<i32>() as u32,
        )
    };
    if let Err(e) = result {
        // 旧版 Windows / 组合模式不支持时静默降级，不影响皮肤本身
        eprintln!("[backdrop] DWM 材质 {kind} 不可用：{e}");
    }
}

#[cfg(not(target_os = "windows"))]
pub fn apply(_hwnd: (), _kind: &str) {}
