/**
 * 前端插件注册表。
 *
 * 两个来源：
 * - **内置插件**（builtin）：随主程序打包，在本模块注册，永远可用
 * - **外部插件**：由 `loader.ts` 按 manifest 懒加载，失败隔离
 *
 * 内置与外部对调用方完全同构 —— 这是「内置能力全部下沉为插件」的落点。
 */

import type { SearchPlugin, SkinPlugin } from "./types";

const builtinSearches = new Map<string, SearchPlugin>();
const builtinSkins = new Map<string, SkinPlugin>();

/** 注册内置搜索插件（重复注册同 id 会覆盖，便于热更新调试） */
export function registerBuiltinSearch(plugin: SearchPlugin): void {
  builtinSearches.set(plugin.id, plugin);
}

/** 注册内置皮肤 */
export function registerBuiltinSkin(plugin: SkinPlugin): void {
  builtinSkins.set(plugin.id, plugin);
}

export function builtinSearchPlugins(): SearchPlugin[] {
  return [...builtinSearches.values()];
}

export function builtinSkinPlugins(): SkinPlugin[] {
  return [...builtinSkins.values()];
}

export function getBuiltinSearch(id: string): SearchPlugin | undefined {
  return builtinSearches.get(id);
}

/** 仅供测试：清空内置注册表 */
export function __clearBuiltins(): void {
  builtinSearches.clear();
  builtinSkins.clear();
}
