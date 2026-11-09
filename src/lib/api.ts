/**
 * 后端命令的唯一调用入口。
 *
 * 组件与 hooks 不再散落 `invoke("xxx")` 字符串：命令名与出入参类型集中在此，
 * 后端改命令名时只需改这一处。
 */

import { invoke } from "@tauri-apps/api/core";
import type {
  AppCatalogDto,
  AppGroup,
  AppStore,
  DockItem,
  FileDetail,
  PluginListDto,
  ScanSourceDto,
  SkinDto,
  StartupPhase,
  UpdateCheckDto,
  UsageSnapshot,
} from "../types";

export function loadStore(): Promise<AppStore> {
  return invoke<AppStore>("load_store");
}

export function saveStore(store: AppStore): Promise<void> {
  return invoke("save_store", { store });
}

export function newDockItem(path: string, title: string | null): Promise<DockItem> {
  return invoke<DockItem>("new_dock_item", { path, title });
}

export function newGroup(name: string): Promise<AppGroup> {
  return invoke<AppGroup>("new_group", { name });
}

export function fileDetail(path: string): Promise<FileDetail> {
  return invoke<FileDetail>("file_detail", { path });
}

export function launchApp(app: {
  path: string;
  shortcut?: string;
  workingDirectory?: string;
}): Promise<void> {
  return invoke("launch_app", {
    path: app.path,
    ...(app.shortcut ? { shortcut: app.shortcut } : {}),
    ...(app.workingDirectory ? { workingDirectory: app.workingDirectory } : {}),
  });
}

export function loadAppCatalog(): Promise<AppCatalogDto> {
  return invoke<AppCatalogDto>("load_app_catalog");
}

export function refreshAppCatalog(): Promise<AppCatalogDto> {
  return invoke<AppCatalogDto>("refresh_app_catalog");
}

export function addManualExecutable(path: string): Promise<AppCatalogDto> {
  return invoke<AppCatalogDto>("add_manual_executable", { path });
}

export function addManualExecutables(paths: string[]): Promise<AppCatalogDto> {
  return invoke<AppCatalogDto>("add_manual_executables", { paths });
}

export function removeApp(path: string): Promise<AppCatalogDto> {
  return invoke<AppCatalogDto>("remove_app", { path });
}

export function readIconDataUrl(path: string): Promise<string | null> {
  return invoke<string | null>("read_icon_data_url", { path });
}

export function pickExecutable(): Promise<string | null> {
  return invoke<string | null>("pick_executable");
}

export function pickExecutables(): Promise<string[]> {
  return invoke<string[]>("pick_executables");
}

export function loadUsageSnapshot(): Promise<UsageSnapshot> {
  return invoke<UsageSnapshot>("load_usage_snapshot");
}

export function removeUsageRecord(path: string): Promise<UsageSnapshot> {
  return invoke<UsageSnapshot>("remove_usage_record", { path });
}

export function removeUsageRecords(paths: string[]): Promise<UsageSnapshot> {
  return invoke<UsageSnapshot>("remove_usage_records", { paths });
}

export function clearUsageRecords(): Promise<UsageSnapshot> {
  return invoke<UsageSnapshot>("clear_usage_records");
}

export function checkGithubRelease(): Promise<UpdateCheckDto> {
  return invoke<UpdateCheckDto>("check_github_release");
}

export function downloadUpdate(url: string): Promise<string> {
  return invoke<string>("download_update", { url });
}

export function applyUpdateAndRestart(setupPath: string): Promise<void> {
  return invoke("apply_update_and_restart", { setupPath });
}

export function showLibraryWindow(): Promise<void> {
  return invoke("show_library_window");
}

export function fitDockSize(contentWidth: number): Promise<void> {
  return invoke("fit_dock_size", { contentWidth });
}

/* ---------------- 插件 ---------------- */

/** 列出插件（读内存注册表，不触发扫描） */
export function listPlugins(): Promise<PluginListDto> {
  return invoke<PluginListDto>("list_plugins");
}

/** 重新发现插件目录（用户刚拷入 / 删除插件时调用） */
export function reloadPlugins(): Promise<PluginListDto> {
  return invoke<PluginListDto>("reload_plugins");
}

/** 启用 / 停用插件，返回刷新后的列表 */
export function setPluginEnabled(
  id: string,
  enabled: boolean,
): Promise<PluginListDto> {
  return invoke<PluginListDto>("set_plugin_enabled", { id, enabled });
}

/* ---------------- 插件管理 ---------------- */

/** 从文件夹选择并安装插件；用户取消返回 null */
export function installPluginFromFolder(): Promise<PluginListDto | null> {
  return invoke<PluginListDto | null>("install_plugin_from_folder");
}

/** 卸载插件（删除其目录） */
export function uninstallPlugin(id: string): Promise<PluginListDto> {
  return invoke<PluginListDto>("uninstall_plugin", { id });
}

/** 保存插件的自定义设置 */
export function setPluginSettings(
  id: string,
  values: Record<string, unknown>,
): Promise<PluginListDto> {
  return invoke<PluginListDto>("set_plugin_settings", { id, values });
}

/** 读取插件设置（供 L1 插件运行时使用） */
export function getPluginSettings(
  id: string,
): Promise<Record<string, unknown>> {
  return invoke<Record<string, unknown>>("get_plugin_settings", { id });
}

/** 恢复全部被卸载的内置插件 */
export function restoreBuiltinPlugins(): Promise<PluginListDto> {
  return invoke<PluginListDto>("restore_builtin_plugins");
}

/** 列出全部扫描源及启停状态 */
export function listScanSources(): Promise<ScanSourceDto[]> {
  return invoke<ScanSourceDto[]>("list_scan_sources");
}

/** 单独启停某个扫描源，返回刷新后的列表 */
export function setScanSourceEnabled(
  id: string,
  enabled: boolean,
): Promise<ScanSourceDto[]> {
  return invoke<ScanSourceDto[]>("set_scan_source_enabled", { id, enabled });
}

/* ---------------- 系统动作 ---------------- */

/** 锁屏 / 睡眠 / 关机 / 重启 / 清空回收站（后端有白名单，未知 kind 会被拒） */
export function systemAction(kind: string): Promise<void> {
  return invoke("system_action", { kind });
}

/** 前端首帧皮肤已注入，通知后端可以显示窗口了；`diag` 是首帧时间点（纯诊断） */
export function frontendReady(label: string, diag?: unknown): Promise<void> {
  return invoke("frontend_ready", { label, diag: diag ?? null });
}

/* ---------------- 自绘标题栏 ---------------- */

/** 设置库窗口的 OS 级背景材质：acrylic（亚克力磨砂）/ mica / none */
export function setWindowBackdrop(kind: "acrylic" | "mica" | "none"): Promise<void> {
  return invoke("set_window_backdrop", { kind });
}

/** 最小化 / 切换最大化 / 关闭（后端白名单，未知动作会被拒） */
export function windowAction(action: string): Promise<void> {
  return invoke("window_action", { action });
}

/* ---------------- 皮肤 ---------------- */

/** 列出全部可用皮肤（内置 + 插件） */
export function listSkins(): Promise<SkinDto[]> {
  return invoke<SkinDto[]>("list_skins");
}

/** 读取皮肤 CSS；内置皮肤返回空串（表示清空插件样式） */
export function readSkinCss(id: string): Promise<string> {
  return invoke<string>("read_skin_css", { id });
}

/** 前端把自测阶段并进启动耗时报告（原点为 WebView 导航起点） */
export function markTiming(
  label: string,
  atMs: number,
  durMs?: number,
): Promise<void> {
  return invoke("mark_timing", {
    label,
    atMs,
    ...(durMs === undefined ? {} : { durMs }),
  });
}

/** 读取完整启动耗时报告 */
export function startupReport(): Promise<StartupPhase[]> {
  return invoke<StartupPhase[]>("startup_report");
}
