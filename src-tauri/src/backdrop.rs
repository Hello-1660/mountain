//! OS 级窗口背景材质（Windows DWM）。
//!
//! 为什么需要它：透明 WebView2 窗口里，CSS 的 `backdrop-filter` 未必能采样到
//! **窗口外**的桌面像素（各 WebView2 版本表现不一致）。DWM 的
//! `DWMWA_SYSTEMBACKDROP_TYPE` 交给系统合成器在窗口后面画 Desktop Acrylic，
//! 能可靠地模糊桌面，也不让 WebView 每帧重算高斯模糊。
//!
//! CSS 那一层仍然保留，但只负责窗口**内部**面板之间的层次模糊，
//! 并作为旧系统上的降级兜底 —— 两者职责不同，不要互相替代。
//!
//! 兼容性：该属性需要 Windows 11 22H2（build 22621）+。
//! 旧系统、关闭「透明效果」、高对比度或远程会话下调用会失败，
//! 这里只记录日志、不向上传播错误，CSS 层继续兜底。
//!
//! 实验分支按需求**写死 acrylic**，不提供皮肤切换 / IPC 配置。

#![allow(dead_code)]

#[cfg(target_os = "windows")]
pub fn apply_acrylic(hwnd: windows::Win32::Foundation::HWND) {
    use std::ffi::c_void;
    use windows::Win32::Graphics::Dwm::{
        DwmSetWindowAttribute, DWMSBT_TRANSIENTWINDOW, DWMWA_SYSTEMBACKDROP_TYPE,
    };

    // TRANSIENTWINDOW = Desktop Acrylic（实时模糊窗口后面的内容）。
    // 不要用 MAINWINDOW(Mica)：Mica 是不透明的壁纸染色，不是模糊。
    let value: i32 = DWMSBT_TRANSIENTWINDOW.0;

    let result = unsafe {
        DwmSetWindowAttribute(
            hwnd,
            DWMWA_SYSTEMBACKDROP_TYPE,
            &value as *const i32 as *const c_void,
            std::mem::size_of::<i32>() as u32,
        )
    };

    match result {
        Ok(()) => eprintln!("[backdrop] DWM Desktop Acrylic 已启用"),
        Err(e) => eprintln!(
            "[backdrop] DWM 材质不可用（需 Win11 22H2+ 且系统透明效果开启）：{e}"
        ),
    }
}

#[cfg(not(target_os = "windows"))]
pub fn apply_acrylic(_hwnd: ()) {}
