//! 插件系统的 IPC 命令层。
//!
//! 通用插件管理：列出 / 重新发现 / 启停 / 安装 / 卸载 / 自定义设置。
//! 扫描源、皮肤读取各自在对应模块，不往这里堆。

use std::fs;
use std::path::{Path, PathBuf};

use serde_json::Value;
use tauri::Emitter;
use tauri_plugin_dialog::DialogExt;

use crate::models::{BrokenPluginDto, PluginDto, PluginListDto, ScanSourceDto, SkinDto};

use super::builtins;
use super::dirs;
use super::manifest::{PluginManifest, PluginSettingSpec};
use super::registry::PluginRegistry;
use super::scan::orchestrator;
use super::skin;
use super::{load_state, reload, save_state, with_registry, PluginState};

/// 设置项的兜底默认值（manifest 未写 default 时按类型给一个）
fn fallback_default(spec: &PluginSettingSpec) -> Value {
    if !spec.default.is_null() {
        return spec.default.clone();
    }
    match spec.kind.as_str() {
        "boolean" => Value::Bool(false),
        "number" => Value::Number(serde_json::Number::from(0)),
        "select" => spec
            .options
            .first()
            .map(|o| Value::String(o.value.clone()))
            .unwrap_or(Value::Null),
        _ => Value::String(String::new()),
    }
}

/// 合并"声明的默认值 + 用户已保存的值"，得到前端可直接渲染的当前值
fn effective_settings(
    id: &str,
    specs: &[PluginSettingSpec],
    state: &PluginState,
) -> Value {
    let mut out = serde_json::Map::new();
    for spec in specs {
        let user = state
            .settings
            .get(id)
            .and_then(|v| v.get(&spec.key))
            .cloned();
        out.insert(spec.key.clone(), user.unwrap_or_else(|| fallback_default(spec)));
    }
    Value::Object(out)
}

/// 注册表快照 → DTO
fn to_dto(reg: &PluginRegistry, ready: bool, state: &PluginState) -> PluginListDto {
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
                settings_schema: serde_json::to_value(&e.manifest.settings)
                    .unwrap_or_else(|_| Value::Array(vec![])),
                settings: effective_settings(&e.manifest.id, &e.manifest.settings, state),
                builtin: builtins::is_builtin_id(&e.manifest.id),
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
        removed_builtins: state.removed_builtins.clone(),
    }
}

/// 列出插件（不触发扫描，读的是内存注册表）
#[tauri::command]
pub fn list_plugins(app: tauri::AppHandle) -> PluginListDto {
    let ready = super::is_ready();
    let state = load_state(&app);
    with_registry(|reg| to_dto(reg, ready, &state))
}

/// 重新发现插件目录（用户刚拷入/删除了插件时调用）
#[tauri::command]
pub fn reload_plugins(app: tauri::AppHandle) -> PluginListDto {
    let reg = reload(&app);
    let state = load_state(&app);
    let dto = to_dto(&reg, true, &state);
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
    let state = load_state(&app);
    let dto = to_dto(&reg, true, &state);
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

/* ---------------- 安装 / 卸载 / 自定义设置 ---------------- */

/// reload + 广播 + 返回最新列表，所有"写操作"统一走这里
fn publish(app: &tauri::AppHandle) -> PluginListDto {
    let reg = reload(app);
    let state = load_state(app);
    let dto = to_dto(&reg, true, &state);
    let _ = app.emit("plugins-changed", dto.clone());
    dto
}

/// 递归拷贝插件目录。跳过符号链接，限制文件数与总大小，避免误选大目录。
fn copy_plugin_dir(src: &Path, dst: &Path) -> Result<(), String> {
    fn walk(src: &Path, dst: &Path, count: &mut usize, total: &mut u64) -> Result<(), String> {
        fs::create_dir_all(dst).map_err(|e| format!("创建目录失败：{e}"))?;
        let entries = fs::read_dir(src).map_err(|e| format!("读取目录失败：{e}"))?;
        for item in entries {
            let item = item.map_err(|e| format!("遍历目录失败：{e}"))?;
            let ty = item.file_type().map_err(|e| format!("读取文件类型失败：{e}"))?;
            if ty.is_symlink() {
                continue; // 不跟随符号链接，防越出插件目录
            }
            let from = item.path();
            let to = dst.join(item.file_name());
            if ty.is_dir() {
                walk(&from, &to, count, total)?;
            } else {
                let len = item.metadata().map_err(|e| e.to_string())?.len();
                *total += len;
                *count += 1;
                if *count > 64 || *total > 8 * 1024 * 1024 {
                    return Err("插件目录过大（上限 64 个文件 / 8MB）".into());
                }
                fs::copy(&from, &to).map_err(|e| format!("拷贝 {} 失败：{e}", from.display()))?;
            }
        }
        Ok(())
    }
    let (mut c, mut t) = (0usize, 0u64);
    walk(src, dst, &mut c, &mut t)
}

/// 从文件夹选择并安装一个插件（取消选择返回 Ok(None)）
#[tauri::command]
pub async fn install_plugin_from_folder(
    app: tauri::AppHandle,
) -> Result<Option<PluginListDto>, String> {
    let picked = app.dialog().file().blocking_pick_folder();
    let Some(folder) = picked else { return Ok(None) };
    let src = PathBuf::from(folder.to_string());

    let raw = fs::read_to_string(src.join("manifest.json"))
        .map_err(|_| "所选目录里没有可读取的 manifest.json".to_string())?;
    let manifest = PluginManifest::parse(&raw)?;
    let problems = manifest.validate(&src);
    if !problems.is_empty() {
        return Err(format!("插件校验未通过：{}", problems.join("；")));
    }

    let root = dirs::plugins_dir(&app)?;
    let folder_name = src
        .file_name()
        .ok_or_else(|| "无法取得所选目录名".to_string())?;
    let dst = root.join(folder_name);
    if dst.exists() {
        return Err(format!(
            "已存在同名插件目录「{}」，请先卸载再安装",
            folder_name.to_string_lossy()
        ));
    }
    copy_plugin_dir(&src, &dst)?;
    Ok(Some(publish(&app)))
}

/// 卸载插件：删除其目录，并清理启用/设置记录。
/// 内置插件卸载后写入 removedBuiltins，避免下次启动自动复活。
#[tauri::command]
pub fn uninstall_plugin(app: tauri::AppHandle, id: String) -> Result<PluginListDto, String> {
    let id = id.trim().to_string();
    let found = with_registry(|reg| reg.get(&id).map(|e| e.dir.clone()));
    let Some(dir) = found else {
        return Err(format!("找不到插件：{id}"));
    };

    let root = dirs::plugins_dir(&app)?;
    let canon_root = fs::canonicalize(&root).map_err(|e| e.to_string())?;
    let canon_dir = fs::canonicalize(&dir).map_err(|e| e.to_string())?;
    // 严格限定在插件目录内，杜绝误删其它位置
    if canon_dir == canon_root || !canon_dir.starts_with(&canon_root) {
        return Err("插件目录越界，拒绝删除".into());
    }
    let builtin_id = builtins::id_for_dir(&canon_dir);
    fs::remove_dir_all(&canon_dir).map_err(|e| format!("删除插件目录失败：{e}"))?;

    let mut state = load_state(&app);
    state.enabled.remove(&id);
    state.settings.remove(&id);
    if let Some(bid) = builtin_id {
        if !state.removed_builtins.iter().any(|x| x == bid) {
            state.removed_builtins.push(bid.to_string());
        }
    }
    save_state(&app, &state)?;
    Ok(publish(&app))
}

/// 保存某个插件的自定义设置。
/// 只接受 manifest 里声明过的 key，且逐项做类型校验（coerce）。
#[tauri::command]
pub fn set_plugin_settings(
    app: tauri::AppHandle,
    id: String,
    values: Value,
) -> Result<PluginListDto, String> {
    let id = id.trim().to_string();
    let obj = values
        .as_object()
        .ok_or_else(|| "设置必须是 JSON 对象".to_string())?;
    let specs = with_registry(|reg| reg.get(&id).map(|e| e.manifest.settings.clone()))
        .ok_or_else(|| format!("找不到插件：{id}"))?;

    let mut clean = serde_json::Map::new();
    for (k, v) in obj {
        let spec = specs
            .iter()
            .find(|s| &s.key == k)
            .ok_or_else(|| format!("未声明的设置项：{k}"))?;
        clean.insert(k.clone(), spec.coerce(v)?);
    }

    let mut state = load_state(&app);
    state.settings.insert(id, Value::Object(clean));
    save_state(&app, &state)?;
    Ok(publish(&app))
}

/// 供 L1 插件运行时读取自己的设置（含未配置项的默认值）
#[tauri::command]
pub fn get_plugin_settings(app: tauri::AppHandle, id: String) -> Result<Value, String> {
    let id = id.trim();
    let specs = with_registry(|reg| reg.get(id).map(|e| e.manifest.settings.clone()))
        .ok_or_else(|| format!("找不到插件：{id}"))?;
    let state = load_state(&app);
    Ok(effective_settings(id, &specs, &state))
}

/// 恢复全部被卸载的内置插件
#[tauri::command]
pub fn restore_builtin_plugins(app: tauri::AppHandle) -> Result<PluginListDto, String> {
    let mut state = load_state(&app);
    state.removed_builtins.clear();
    save_state(&app, &state)?;
    builtins::seed(&app)?;
    Ok(publish(&app))
}
