/**
 * 插件前端模块的**懒加载**器。
 *
 * 性能红线：启动时只读 manifest 元数据，模块在被真正需要时才 `import()`。
 * 隔离要求：任何单个插件的加载失败（路径不对、语法错误、导出形状不合法、
 * 超时）都只把该插件标记为 `failed`，绝不抛出到主流程。
 */

import { convertFileSrc } from "@tauri-apps/api/core";

import type { PluginDto } from "../types";
import type { FrontendModule, LoadedPlugin, SearchPlugin, SkinPlugin } from "./types";

/** 单模块 import 超时：本地文件正常在毫秒级，3s 足够 */
const IMPORT_TIMEOUT_MS = 3000;

/** 加载结果缓存：id → 状态（失败也缓存，避免每次输入都重试同一份坏插件） */
const cache = new Map<string, LoadedPlugin>();

function isRecord(v: unknown): v is Record<string, unknown> {
  return typeof v === "object" && v !== null;
}

function withTimeout<T>(p: Promise<T>, ms: number, message: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(message)), ms);
    p.then(
      (v) => {
        clearTimeout(timer);
        resolve(v);
      },
      (e: unknown) => {
        clearTimeout(timer);
        reject(e instanceof Error ? e : new Error(String(e)));
      },
    );
  });
}

function parseSearch(raw: unknown, fallbackId: string): SearchPlugin {
  if (!isRecord(raw)) throw new Error("导出 search 不是对象");
  if (typeof raw.search !== "function") throw new Error("search.search 不是函数");
  return {
    id: typeof raw.id === "string" && raw.id ? raw.id : fallbackId,
    title: typeof raw.title === "string" && raw.title ? raw.title : fallbackId,
    minLength: typeof raw.minLength === "number" ? raw.minLength : undefined,
    search: raw.search as SearchPlugin["search"],
    render: typeof raw.render === "function" ? (raw.render as SearchPlugin["render"]) : undefined,
    activate:
      typeof raw.activate === "function"
        ? (raw.activate as SearchPlugin["activate"])
        : undefined,
  };
}

function parseSkin(raw: unknown, fallbackId: string): SkinPlugin {
  if (!isRecord(raw)) throw new Error("导出 skin 不是对象");
  if (typeof raw.cssText !== "string") throw new Error("skin.cssText 不是字符串");
  const scopes = Array.isArray(raw.scopes)
    ? raw.scopes.filter((s): s is "library" | "dock" => s === "library" || s === "dock")
    : [];
  return {
    id: typeof raw.id === "string" && raw.id ? raw.id : fallbackId,
    name: typeof raw.name === "string" && raw.name ? raw.name : fallbackId,
    scopes: scopes.length > 0 ? scopes : ["library", "dock"],
    previewUrl: typeof raw.previewUrl === "string" ? raw.previewUrl : undefined,
    cssText: raw.cssText,
  };
}

/** 形状校验：只接受认识的导出，拒绝把垃圾对象塞给调用方 */
function normalizeModule(raw: unknown, pluginId: string): FrontendModule {
  if (!isRecord(raw)) throw new Error("模块未导出对象");
  const out: FrontendModule = {};
  if (raw.search !== undefined) out.search = parseSearch(raw.search, pluginId);
  if (raw.skin !== undefined) out.skin = parseSkin(raw.skin, pluginId);
  if (!out.search && !out.skin) {
    throw new Error("模块既没有导出 search 也没有导出 skin");
  }
  return out;
}

/** 把插件目录下的入口文件转成 WebView 可 import 的 URL */
function entryUrl(absolutePath: string): string {
  const normalized = absolutePath.trim().replace(/\\/g, "/");
  return convertFileSrc(normalized);
}

/**
 * 确保某个插件的模块已加载（结果缓存）。
 *
 * 永不 reject —— 所有失败都转成 `status: "failed"` 返回。
 */
export async function ensurePluginModule(meta: PluginDto): Promise<LoadedPlugin> {
  const cached = cache.get(meta.id);
  if (cached) return cached;

  const put = (r: LoadedPlugin): LoadedPlugin => {
    cache.set(meta.id, r);
    return r;
  };

  if (!meta.enabled) return put({ meta, status: "disabled" });

  if (!meta.frontendEntry) {
    // 很可能装了插件但 dev 端没重启过后端（frontendEntry 由 list_plugins 下发）
    console.warn(`[plugin] ${meta.id} 没有前端入口，检查 manifest 的 entry.frontend`);
    return put({
      meta,
      status: "no-entry",
      error: "插件未声明 entry.frontend",
    });
  }

  try {
    // 变量路径必须 @vite-ignore：不能让打包器在构建期尝试解析它
    const mod = await withTimeout(
      import(/* @vite-ignore */ entryUrl(meta.frontendEntry)),
      IMPORT_TIMEOUT_MS,
      `插件模块加载超时（>${IMPORT_TIMEOUT_MS}ms）`,
    );
    return put({ meta, status: "loaded", module: normalizeModule(mod, meta.id) });
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e);
    // 静默失败会让"插件装了但没反应"极难排查，这里必须留痕
    console.warn(
      `[plugin] ${meta.id} 加载失败：${message}（入口 ${meta.frontendEntry}）`,
    );
    return put({ meta, status: "failed", error: message });
  }
}

/** 插件列表变化（启停/增删）后清空缓存，下次访问重新加载 */
export function clearPluginCache(): void {
  cache.clear();
}

/** 已加载的 search 插件（供 W3 的搜索聚合消费） */
export async function loadSearchPlugins(
  metas: PluginDto[],
): Promise<Array<{ meta: PluginDto; plugin: SearchPlugin }>> {
  const out: Array<{ meta: PluginDto; plugin: SearchPlugin }> = [];
  for (const meta of metas) {
    if (!meta.kinds.includes("search")) continue;
    const loaded = await ensurePluginModule(meta);
    if (loaded.status === "loaded" && loaded.module?.search) {
      out.push({ meta, plugin: loaded.module.search });
    }
  }
  return out;
}

/** 已加载的 skin 插件（供 W4 消费） */
export async function loadSkinPlugins(
  metas: PluginDto[],
): Promise<Array<{ meta: PluginDto; plugin: SkinPlugin }>> {
  const out: Array<{ meta: PluginDto; plugin: SkinPlugin }> = [];
  for (const meta of metas) {
    if (!meta.kinds.includes("skin")) continue;
    const loaded = await ensurePluginModule(meta);
    if (loaded.status === "loaded" && loaded.module?.skin) {
      out.push({ meta, plugin: loaded.module.skin });
    }
  }
  return out;
}
