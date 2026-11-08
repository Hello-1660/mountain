//! 应用目录（`catalog.json`）：开始菜单扫描、手动添加/移除、黑名单。

use std::collections::{HashMap, HashSet};
use std::path::Path;

use crate::icons;
use crate::models::{AppCatalogDto, ScannedApp};
use crate::paths;
use crate::plugins::scan::orchestrator::{app_key, run as run_sources, sources};
use crate::store;
use crate::usage;
use crate::util::{now_unix_ms, read_json_file, sort_by_name, write_json_file};

pub fn load(app: &tauri::AppHandle) -> Result<AppCatalogDto, String> {
    let _span = crate::timing::span("catalog.load");
    let p = paths::catalog_path(app)?;
    if !p.exists() {
        return Ok(AppCatalogDto::empty());
    }
    let mut dto: AppCatalogDto = read_json_file(&p)?;
    // 幂等去重（旧缓存自愈）：同 path 只留一条，快捷方式（带 target）优先
    let mut index: HashMap<String, usize> = HashMap::new();
    let mut apps: Vec<ScannedApp> = Vec::new();
    for a in dto.apps.drain(..) {
        let key = a.path.to_lowercase();
        match index.get(&key) {
            None => {
                index.insert(key, apps.len());
                apps.push(a);
            }
            Some(&i) => {
                if apps[i].target.is_none() && a.target.is_some() {
                    apps[i] = a;
                }
            }
        }
    }
    dto.apps = apps;
    Ok(dto)
}

pub fn save(app: &tauri::AppHandle, dto: &AppCatalogDto) -> Result<(), String> {
    let p = paths::catalog_path(app)?;
    write_json_file(&p, dto)
}

#[tauri::command]
pub fn load_app_catalog(app: tauri::AppHandle) -> Result<AppCatalogDto, String> {
    load(&app)
}

/// 将手动选择的 exe 并入本地目录（供「全部」列表与持久化 catalog 使用）。
fn push_manual_app(
    dto: &mut AppCatalogDto,
    app: &tauri::AppHandle,
    path: &str,
) -> Result<bool, String> {
    let path = path.trim().to_string();
    if path.is_empty() {
        return Err("路径为空".into());
    }
    let pb = Path::new(&path);
    // 允许任意类型的可执行体：脚本、快捷方式(.lnk)、符号/硬链接等。
    // 用 exists() 而非 is_file()：部分链接类型下 is_file() 会误判为 false。
    if !pb.exists() {
        return Err("路径不存在".into());
    }
    if dto.apps.iter().any(|a| a.path.eq_ignore_ascii_case(&path)) {
        return Ok(false);
    }
    // 手动添加即明确意图：若此前移除过，从黑名单恢复，否则重新扫描会把它挡掉
    let key = path.trim().to_lowercase();
    dto.removed.retain(|r| r != &key);
    let name = pb
        .file_stem()
        .and_then(|s| s.to_str())
        .unwrap_or("应用")
        .to_string();
    let working_dir = pb
        .parent()
        .filter(|p| !p.as_os_str().is_empty())
        .and_then(|p| p.to_str())
        .map(String::from);
    let icon_path = icons::ensure_icon_for_exe(app, &path).unwrap_or(None);
    dto.apps.push(ScannedApp {
        name,
        path,
        shortcut: None,
        target: None,
        working_dir,
        icon_path,
        manual: true,
    });
    Ok(true)
}

#[tauri::command]
pub fn add_manual_executable(app: tauri::AppHandle, path: String) -> Result<AppCatalogDto, String> {
    let mut dto = load(&app)?;
    push_manual_app(&mut dto, &app, &path)?;
    sort_by_name(&mut dto.apps);
    save(&app, &dto)?;
    Ok(dto)
}

/// 批量手动添加：一次对话框多选 → 一次性并入目录并保存
#[tauri::command]
pub fn add_manual_executables(
    app: tauri::AppHandle,
    paths: Vec<String>,
) -> Result<AppCatalogDto, String> {
    let mut dto = load(&app)?;
    for p in &paths {
        // 单条失败（路径不存在等）跳过，不影响其余
        let _ = push_manual_app(&mut dto, &app, p);
    }
    sort_by_name(&mut dto.apps);
    save(&app, &dto)?;
    Ok(dto)
}

/// 从启动台移除应用：目录删除 + 移除黑名单（重新扫描不再拉回）+
/// 同步清理便捷栏 / 分组 / 别名引用，并广播 store 变化给 dock 与库窗口。
/// 后悔药：「手动添加」同一路径即恢复。
#[tauri::command]
pub fn remove_app(app: tauri::AppHandle, path: String) -> Result<AppCatalogDto, String> {
    let key = path.trim().to_lowercase();
    if key.is_empty() {
        return Err("路径为空".into());
    }
    let mut dto = load(&app)?;
    dto.apps.retain(|a| !a.path.eq_ignore_ascii_case(&path));
    if !dto.removed.iter().any(|r| r == &key) {
        dto.removed.push(key.clone());
    }
    save(&app, &dto)?;

    // store 清理：dock 钉选、各分组引用、别名
    let mut state = store::load(&app)?;
    state.dock.retain(|d| !d.path.eq_ignore_ascii_case(&path));
    for g in &mut state.groups {
        g.paths.retain(|p| !p.eq_ignore_ascii_case(&path));
    }
    state.aliases.remove(&key);
    // 走 save_store 而非 store::save：需要广播 store 变化给 dock 与库窗口
    store::save_store(app.clone(), state)?;

    // 启动历史清理：「最近使用 / 启动最多」不再出现已移除应用
    let mut history = usage::load_file(&app)?;
    history.entries.retain(|k, _| !k.eq_ignore_ascii_case(&key));
    usage::save_file(&app, &history)?;
    Ok(dto)
}

fn refresh_catalog_blocking(app: tauri::AppHandle) -> Result<AppCatalogDto, String> {
    let prev = load(&app).unwrap_or_else(|_| AppCatalogDto::empty());
    // 移除黑名单：用户手动移除过的应用，重新扫描不再拉回
    let removed: HashSet<String> = prev.removed.iter().cloned().collect();
    let mut apps = {
        let _span = crate::timing::span("catalog.scan");
        // 并发跑全部启用的扫描源；黑名单与跨源去重都在编排器里完成
        let all = sources(&app);
        let report = run_sources(&all, &removed, "manual");
        report.apps
    };
    let mut paths: HashSet<String> = apps.iter().map(app_key).collect();
    let mut path_set: HashSet<String> = apps.iter().map(|a| a.path.to_lowercase()).collect();
    for a in &prev.apps {
        let k = app_key(a);
        let p = a.path.to_lowercase();
        // 同目标 exe 或同路径都视为重复：快捷方式条目胜出，manual 不追加
        if a.manual && !paths.contains(&k) && !path_set.contains(&p) && !removed.contains(&k) {
            paths.insert(k);
            path_set.insert(p);
            let mut m = a.clone();
            // 图标稍后统一批量提取（见下方 catalog.icons 段）
            m.icon_path = None;
            apps.push(m);
        }
    }
    {
        // W2-5：由「每个应用各起一个提取进程」改为「一次进程处理全部待提条目」。
        // 首次安装时这一步是启动最大头，因此单独计时以便与基线对比。
        let _span = crate::timing::span("catalog.icons");
        let paths: Vec<String> = apps.iter().map(|a| a.path.clone()).collect();
        match icons::ensure_icons_batch(&app, &paths) {
            Ok(map) => {
                for a in &mut apps {
                    a.icon_path = map.get(&a.path.to_lowercase()).cloned().flatten();
                }
            }
            Err(e) => eprintln!("[icons] 批量提取图标失败：{e}"),
        }
    }
    sort_by_name(&mut apps);
    let dto = AppCatalogDto {
        scanned_at: Some(now_unix_ms()),
        apps,
        removed: prev.removed,
    };
    save(&app, &dto)?;
    Ok(dto)
}

#[tauri::command]
pub async fn refresh_app_catalog(app: tauri::AppHandle) -> Result<AppCatalogDto, String> {
    let handle = app.clone();
    tauri::async_runtime::spawn_blocking(move || refresh_catalog_blocking(handle))
        .await
        .map_err(|e| format!("刷新任务失败: {e}"))?
}
