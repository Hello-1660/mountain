/** 内置「便捷启动」分组 id，不出现在 `groups` 数组中，与 `dock` 同步 */
export const DOCK_GROUP_ID = "mountain-quick-launch";

/** 按最近启动时间排序的虚拟分组 */
export const RECENT_GROUP_ID = "mountain-recent";

/** 按启动次数排序的虚拟分组 */
export const FREQUENT_GROUP_ID = "mountain-frequent";

export interface DockItem {
  id: string;
  path: string;
  title: string;
  iconPath?: string;
}

export interface AppGroup {
  id: string;
  name: string;
  paths: string[];
}

/** 界面显示开关：关闭只隐藏 UI，历史记录继续保存 */
export interface LibUiSettings {
  showRecent?: boolean;
  showFrequent?: boolean;
  /** 当前生效的皮肤插件 id；缺省表示内置外观 */
  activeSkin?: string;
}

export interface AppStore {
  dock: DockItem[];
  groups: AppGroup[];
  /** 应用路径（小写）→ 用户自定义别名 */
  aliases?: Record<string, string>;
  /** 界面显示开关（最近使用 / 启动最多） */
  ui?: LibUiSettings;
}

/** 取别名，未设置则返回原名 */
export function aliasOf(
  store: Pick<AppStore, "aliases"> | null | undefined,
  path: string,
): string | undefined {
  const aliases = store?.aliases;
  if (!aliases) return undefined;
  const key = path.trim();
  // 写入时统一小写；同时容忍原始大小写 key（手改 store.json 的旧数据）
  return aliases[key.toLowerCase()] ?? aliases[key];
}

export function displayName(
  store: Pick<AppStore, "aliases"> | null | undefined,
  path: string,
  fallback: string,
): string {
  return aliasOf(store, path) || fallback;
}

/** 库界面用：去掉误写入的「便捷启动」伪分组，与 `dock` 一致 */
export function normalizeLibraryStore(s: AppStore): AppStore {
  return {
    ...s,
    groups: (s.groups ?? []).filter((g) => g.id !== DOCK_GROUP_ID),
  };
}

export interface ScannedApp {
  name: string;
  path: string;
  shortcut?: string;
  /** 快捷方式指向的目标 exe（去重标识） */
  target?: string;
  /** 开始菜单快捷方式「起始位置」，与 Rust/catalog JSON 字段一致 */
  workingDirectory?: string;
  iconPath?: string;
  /** 手动添加进目录，重新扫描时会保留 */
  manual?: boolean;
}

export interface AppCatalogDto {
  apps: ScannedApp[];
  scannedAt: number | null;
  /** 移除黑名单（路径小写）：重新扫描不再出现；手动添加同一路径即恢复 */
  removed?: string[];
}

export interface FileDetail {
  path: string;
  name: string;
  sizeBytes: number;
  exists: boolean;
}

export interface FrequentEntry {
  path: string;
  count: number;
}

export interface UsageSnapshot {
  recentPaths: string[];
  frequentPaths: FrequentEntry[];
}

/* ---------------- 插件 ---------------- */

export type PluginKindName = "skin" | "search" | "scan";

/** 设置面板展示用的插件条目 */
export interface PluginDto {
  id: string;
  name: string;
  version: string;
  description?: string;
  kinds: PluginKindName[];
  enabled: boolean;
  /** 声明的能力超出默认授权范围（L2 外部进程），启用前需用户确认 */
  needsAuthorization: boolean;
  permissions: string[];
  /** 插件所在目录（绝对路径） */
  dir: string;
  /** L1 前端模块入口的绝对路径；缺省表示该插件没有前端模块 */
  frontendEntry?: string;
  /** manifest 声明的可编辑设置项 */
  settingsSchema: PluginSettingSpec[];
  /** 当前生效的设置值（已合并默认值） */
  settings: Record<string, unknown>;
  /** 随应用发布的内置插件（可卸载、可恢复） */
  builtin: boolean;
}

/** 插件在 manifest 里声明的一项自定义设置 */
export interface PluginSettingSpec {
  key: string;
  label: string;
  description?: string;
  /** string | boolean | number | select */
  kind: string;
  default?: unknown;
  options?: Array<{ value: string; label: string }>;
}

/** 装坏了 / 校验不通过的插件目录 */
export interface BrokenPluginDto {
  name: string;
  dir: string;
  problems: string[];
}

export interface PluginListDto {
  /** 首次发现是否已完成；false 时稍后重试 */
  ready: boolean;
  plugins: PluginDto[];
  broken: BrokenPluginDto[];
  /** 被用户卸载的内置插件 id */
  removedBuiltins: string[];
}

/** 设置面板里的一个皮肤 */
export interface SkinDto {
  id: string;
  name: string;
  /** 生效窗口：library / dock */
  scopes: string[];
  /** 预览图绝对路径 */
  previewPath?: string;
  /** 静态校验失败原因；非空表示不可用 */
  error?: string;
}

/** 设置面板里的一个扫描源开关 */
export interface ScanSourceDto {
  id: string;
  title: string;
  /** 内置源只能停用，不能删除 */
  builtin: boolean;
  enabled: boolean;
}

/**
 * 启动耗时分段（与 Rust `timing.rs` 的 Phase 对应）。
 *
 * 注意：`atMs` 的原点不同 —— Rust 阶段以**进程起点**为原点，
 * 前端阶段以 **WebView 导航起点**为原点，两者不可直接相减；
 * 跨端对比只看 `durMs`。
 */
export interface StartupPhase {
  label: string;
  atMs: number;
  durMs?: number;
}

export interface UpdateCheckDto {
  currentVersion: string;
  latestVersion: string | null;
  hasUpdate: boolean;
  releaseUrl: string | null;
  releaseNotes: string | null;
  fetchError: string | null;
  /** 安装包直链（x64 setup.exe），供应用内下载更新 */
  downloadUrl: string | null;
}
