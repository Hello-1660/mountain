/**
 * 前端启动耗时上报的统一入口。
 *
 * 关键点：`dock` 与 `library` 是两个独立 WebView，各自都会上报一套阶段。
 * 若不带窗口前缀，基线表里会出现同名阶段（`fe.first-frame` ×2、
 * `fe.dock.ready` ×2 …），后续 Wave 做对比时无法区分来源，容易误读。
 * 因此这里统一给 label 加上 `<窗口label>:` 前缀。
 */

import { getCurrentWebviewWindow } from "@tauri-apps/api/webviewWindow";

import { markTiming } from "./api";

/** 窗口 label；浏览器预览下取不到就退化为 `web` */
const WINDOW_LABEL: string = (() => {
  try {
    return getCurrentWebviewWindow().label || "web";
  } catch {
    return "web";
  }
})();

/**
 * 上报一个阶段。
 * @param label 阶段名（不含窗口前缀）
 * @param atMs  相对本 WebView 导航起点的毫秒
 * @param durMs 该阶段自身耗时
 */
export function markStartup(label: string, atMs: number, durMs?: number): void {
  void markTiming(`${WINDOW_LABEL}:${label}`, atMs, durMs).catch(() => {
    /* 非桌面环境忽略 */
  });
}
