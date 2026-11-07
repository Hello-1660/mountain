//! 插件相关路径解析。
//!
//! 运行期插件放在 `{app_data_dir}/plugins/` 下，用户拷进来即生效，不需要管理员权限。
//! 启用状态与授权记录存在同级的 `plugins.json`。

use std::fs;
use std::path::PathBuf;

use crate::paths;

/// 插件根目录（不存在则创建，方便用户直接"拷进去"）
pub fn plugins_dir(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    let dir = paths::app_data_dir(app)?.join("plugins");
    fs::create_dir_all(&dir).map_err(|e| format!("创建插件目录失败: {e}"))?;
    Ok(dir)
}

/// 启用状态 + 授权记录
pub fn state_path(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    Ok(paths::app_data_dir(app)?.join("plugins.json"))
}
