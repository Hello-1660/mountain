//! 数据目录与各持久化文件的路径解析。
//!
//! 所有落盘位置都在 `app_data_dir()` 下，集中在一处便于升级/迁移时调整。

use std::fs;
use std::path::PathBuf;

use tauri::Manager;

/// 应用标识；无 `AppHandle` 时按平台惯例拼目录需要它
const APP_IDENTIFIER: &str = "com.mountain.launcher";

/// 应用数据目录（不存在则创建）
pub fn app_data_dir(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    let dir = app.path().app_data_dir().map_err(|e| e.to_string())?;
    fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    Ok(dir)
}

/// 与 [`app_data_dir`] 等价，但不需要 `AppHandle`。
///
/// 专供**构造期**使用：Tauri 的 `Plugin::new()` 早于 `Plugin::initialize()`，
/// 那时还没有 `AppHandle`，而首帧注入必须在这个时间点就把资源读出来。
/// 结果必须与 `app_data_dir()` 指向同一个目录，否则预读会读到空气。
pub fn boot_app_data_dir() -> Option<PathBuf> {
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

pub fn store_path(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(app_data_dir(app)?.join("store.json"))
}

pub fn catalog_path(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(app_data_dir(app)?.join("catalog.json"))
}

pub fn usage_path(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(app_data_dir(app)?.join("usage.json"))
}

pub fn icons_dir(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(app_data_dir(app)?.join("icons"))
}
