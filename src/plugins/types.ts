/**
 * 运行期插件的**前端契约**。
 *
 * 分两类（皮肤走纯 CSS，由 Rust 下发文本，不在此处执行 JS）：
 * - `SearchPlugin`：L1 前端模块，负责匹配、排序与结果渲染
 * - `SkinPlugin`：描述性数据，仅携带 CSS 文本
 *
 * 关键设计：`SearchResult.action` 让「搜索即命令」成立 —— 计算器、网页直达、
 * 系统命令都复用同一个扩展点，不必为每种能力新增契约。
 */

import type { ReactNode } from "react";

import type { PluginDto } from "../types";

/** 搜索结果携带的动作 */
export type SearchAction =
  | {
      type: "launch";
      path: string;
      shortcut?: string;
      workingDirectory?: string;
    }
  | { type: "openUrl"; url: string }
  /** 插件自定义动作，由插件自己在 activate 里处理 */
  | { type: "custom"; id: string; payload?: unknown };

export interface SearchResult {
  /** 插件内唯一；聚合时会加上插件前缀 */
  id: string;
  title: string;
  subtitle?: string;
  /** 图标绝对路径（走 asset 协议） */
  iconPath?: string;
  /** 结果类别，用于分区标题与样式，如 app / calc / web / command */
  kind: string;
  /** 越大越靠前；缺省按插件顺序 */
  score?: number;
  action?: SearchAction;
}

export interface SearchContext {
  /** 插件应在长任务中响应取消，避免阻塞后续输入 */
  signal: AbortSignal;
  /** 单次最多返回条数，默认 20 */
  limit: number;
}

export interface SearchPlugin {
  id: string;
  title: string;
  /** 触发所需最少字符数，默认 1 */
  minLength?: number;
  search(query: string, ctx: SearchContext): Promise<SearchResult[]>;
  /** 自定义结果行渲染；不提供则用默认行 */
  render?(result: SearchResult): ReactNode;
  /** 点击/回车时的行为；不提供则按 result.action 走默认处理 */
  activate?(result: SearchResult): void | Promise<void>;
}

/** 皮肤：只有数据，没有可执行代码 */
export interface SkinPlugin {
  id: string;
  name: string;
  /** 生效窗口 */
  scopes: Array<"library" | "dock">;
  /** 预览图（asset URL），没有则用纯色块占位 */
  previewUrl?: string;
  cssText: string;
}

/** 前端模块允许的导出形状 */
export interface FrontendModule {
  search?: SearchPlugin;
  skin?: SkinPlugin;
}

export type LoadStatus =
  /** 模块已成功 import 并通过形状校验 */
  | "loaded"
  /** 插件被停用，不加载 */
  | "disabled"
  /** 声明了 search/skin 但没提供 frontend 入口 */
  | "no-entry"
  /** import 失败 / 超时 / 导出形状不合法 —— 只影响该插件 */
  | "failed";

export interface LoadedPlugin {
  meta: PluginDto;
  status: LoadStatus;
  /** status 为 failed 时的原因 */
  error?: string;
  module?: FrontendModule;
}
