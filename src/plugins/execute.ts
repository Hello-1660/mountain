/**
 * 搜索动作的执行器 —— 「搜索即命令」的运行时落点。
 *
 * 插件只负责**产出结果与动作**（`SearchResult.action`），不直接调用后端：
 * 这样动作可以被审计、可以在分区里统一渲染，也避免每个插件各自写一遍 launch。
 *
 * `custom` 类型不在这里处理 —— 那是插件自己的语义，应由插件实现
 * `SearchPlugin.activate` 自行消费。
 */

import { openUrl } from "@tauri-apps/plugin-opener";

import { launchApp } from "../lib/api";
import type { SearchAction } from "./types";

/** 返回是否被宿主消费（false 表示需要插件自己处理） */
export async function runSearchAction(action: SearchAction | undefined): Promise<boolean> {
  if (!action) return false;
  switch (action.type) {
    case "launch":
      await launchApp({
        path: action.path,
        ...(action.shortcut ? { shortcut: action.shortcut } : {}),
        ...(action.workingDirectory
          ? { workingDirectory: action.workingDirectory }
          : {}),
      });
      return true;
    case "openUrl":
      await openUrl(action.url);
      return true;
    case "custom":
      return false;
    default:
      return false;
  }
}

/** 动作的可读描述，用于结果行的副标题兜底 */
export function describeAction(action: SearchAction | undefined): string | null {
  if (!action) return null;
  switch (action.type) {
    case "launch":
      return "启动";
    case "openUrl":
      return "打开网址";
    case "custom":
      return null;
    default:
      return null;
  }
}
