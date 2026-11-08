//! 插件系统的 IPC 命令层。
//!
//! 只暴露**通用插件管理**三个动作：列出、重新发现、启停。
//! 扫描类命令（触发应用扫描）属于 W2，皮肤类（读取 CSS）属于 W4，
//! 各自在自己的 Wave 里加，避免本层随能力扩张而臃肿。

use tauri::Emitter;

use crate::models::{BrokenPluginDto, PluginDto, PluginListDto, ScanSourceDto, SkinDto};

use super::registry::PluginRegistry;
use super::scan::orchestrator;
use super::skin;
use super::{load_state, reload, save_state, with_registry};

/// 注册表快照 → DTO
fn to_dto(reg: &PluginRegistry, ready: bool) -> PluginListDto {
    PluginListDto {
        ready,
        plugins: reg
            .plugins()
            .iter()
            .map(|e| PluginDto {
                id: e.manifest.id.clone(),
                name: e.manifest.name.clone(),
                version: e.manifest.version.clone(),
                description: e.manifest.description.clone(),
                kinds: e.manifest.kinds.iter().map(|k| k.as_str().to_string()).collect(),
                enabled: e.enabled,
                needs_authorization: e.needs_process(),
                permissions: e.manifest.permissions.clone(),
                dir: e.dir.to_string_lossy().to_string(),
                frontend_entry: e
                    .manifest
                    .entry
                    .as_ref()
                    .and_then(|x| x.frontend.as_ref())
                    .map(|rel| e.dir.join(rel).to_string_lossy().to_string()),
            })
            .collect(),
        broken: reg
            .broken()
            .iter()
            .map(|b| BrokenPluginDto {
                name: b.name.clone(),
                dir: b.dir.to_string_lossy().to_string(),
                problems: b.problems.clone(),
            })
            .collect(),
    }
}

/// 列出插件（不触发扫描，读的是内存注册表）
#[tauri::command]
pub fn list_plugins() -> PluginListDto {
    let ready = super::is_ready();
    with_registry(|reg| to_dto(reg, ready))
}

/// 重新发现插件目录（用户刚拷入/删除了插件时调用）
#[tauri::command]
pub fn reload_plugins(app: tauri::AppHandle) -> PluginListDto {
    let reg = reload(&app);
    let dto = to_dto(&reg, true);
    let _ = app.emit("plugins-changed", dto.clone());
    dto
}

/// 启用 / 停用插件：写 plugins.json 后重新发现，使状态立刻生效
#[tauri::command]
pub fn set_plugin_enabled(
    app: tauri::AppHandle,
    id: String,
    enabled: bool,
) -> Result<PluginListDto, String> {
    let id = id.trim().to_string();
    if id.is_empty() {
        return Err("插件 id 为空".into());
    }
    // 只允许操作已成功发现的插件，避免往 plugins.json 里写入垃圾 id
    let known = with_registry(|reg| reg.get(&id).is_some());
    if !known {
        return Err(format!("找不到插件：{id}"));
    }

    let mut state = load_state(&app);
    state.enabled.insert(id.clone(), enabled);
    save_state(&app, &state)?;

    let reg = reload(&app);
    let dto = to_dto(&reg, true);
    let _ = app.emit("plugins-changed", dto.clone());
    Ok(dto)
}

/* ---------------- 扫描源 ---------------- */

fn scan_sources_dto(app: &tauri::AppHandle) -> Vec<ScanSourceDto> {
    let state = load_state(app);
    orchestrator::all_sources()
        .iter()
        .map(|s| ScanSourceDto {
            id: s.id().to_string(),
            title: s.title().to_string(),
            builtin: s.id() == "builtin-start-menu",
            enabled: !state.disabled_sources.iter().any(|d| d == s.id()),
        })
        .collect()
}

/// 列出全部扫描源及其启停状态（含内置开始菜单源）
#[tauri::command]
pub fn list_scan_sources(app: tauri::AppHandle) -> Vec<ScanSourceDto> {
    scan_sources_dto(&app)
}

/// 单独启停某个扫描源，落盘到 `plugins.json` 的 `disabledSources`
#[tauri::command]
pub fn set_scan_source_enabled(
    app: tauri::AppHandle,
    id: String,
    enabled: bool,
) -> Result<Vec<ScanSourceDto>, String> {
    let id = id.trim().to_string();
    if id.is_empty() {
        return Err("扫描源 id 为空".into());
    }
    // 只允许操作真实存在的源，避免往状态文件里写垃圾 id
    let known = orchestrator::all_sources().iter().any(|s| s.id() == id);
    if !known {
        return Err(format!("找不到扫描源：{id}"));
    }

    let mut state = load_state(&app);
    state.disabled_sources.retain(|d| d != &id);
    if !enabled {
        state.disabled_sources.push(id);
    }
    save_state(&app, &state)?;
    Ok(scan_sources_dto(&app))
}

/* ---------------- 皮肤 ---------------- */

/// 列出全部可用皮肤（内置 + 插件），坏皮肤带 error 字段
#[tauri::command]
pub fn list_skins() -> Vec<SkinDto> {
    skin::list_skins()
}

/// 读取皮肤 CSS 文本；内置皮肤返回空串（前端据此清空插件样式）
#[tauri::command]
pub fn read_skin_css(id: String) -> Result<String, String> {
    skin::read_skin_css(id.trim())
}
