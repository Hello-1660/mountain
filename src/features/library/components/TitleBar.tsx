/**
 * 自绘标题栏（窗口 `decorations: false`）。
 *
 * 两个关键结构决定，都是踩过坑之后定的：
 *
 * 1. **拖拽区是独立的兄弟层，按钮不是它的后代**。
 *    第一版把 `data-tauri-drag-region` 挂在整条栏上，Tauri 的 document 级
 *    mousedown 监听会连按钮一起吞掉（用户实测"自绘的没作用"）。
 *    现在拖拽层单独占一层底，文字用 pointer-events:none 让事件穿透到它，
 *    按钮在更高一层且独立，两者互不干扰。
 *
 * 2. **拖动显式调 `startDragging()`，不用 `data-tauri-drag-region`**。
 *    两者底层都是同一个 IPC，但显式调用只有一个触发点，不会被注入脚本
 *    再触发一次，也不依赖脚本是否注入成功。
 *
 * 窗口按钮走项目自己的 `window_action` IPC（后端用 AppHandle 找窗口），
 * 与其余命令同构；不依赖前端 window API 在"运行时才移除装饰"的窗口上的表现。
 */

import { useEffect, useMemo, type MouseEvent } from "react";
import { getCurrentWindow } from "@tauri-apps/api/window";

import { windowAction } from "../../../lib/api";

const ICON_STROKE = {
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 1.2,
  strokeLinecap: "round" as const,
  strokeLinejoin: "round" as const,
};

export default function TitleBar({ title = "全部应用" }: { title?: string }) {
  const win = useMemo(() => getCurrentWindow(), []);

  // 挂载时兜底关闭系统装饰（配置是编译期嵌入的，旧二进制可能仍带原生栏）
  useEffect(() => {
    void win.setDecorations(false).catch((e: unknown) => {
      console.warn("[titlebar] 关闭系统装饰失败：", String(e));
    });
  }, [win]);

  const act = (action: "minimize" | "toggle-maximize" | "close") => {
    console.info("[titlebar] action:", action);
    void windowAction(action).catch((e: unknown) => {
      console.warn(`[titlebar] ${action} 失败：`, String(e));
    });
  };

  const onDragStart = (e: MouseEvent<HTMLDivElement>) => {
    // 只响应主键首次按下；双击的第二次（detail=2）不触发拖动
    if (e.button !== 0 || e.detail !== 1) return;
    e.preventDefault();
    void win.startDragging().catch((e: unknown) => {
      console.warn("[titlebar] 拖动失败：", String(e));
    });
  };

  return (
    <div className="lib-titlebar">
      <div
        className="lib-titlebar-drag"
        onMouseDown={onDragStart}
        onDoubleClick={() => act("toggle-maximize")}
        aria-hidden
      />

      <span className="lib-titlebar-dot" aria-hidden />
      <span className="lib-titlebar-title">{title}</span>
      <span className="lib-titlebar-spacer" aria-hidden />

      <div className="lib-titlebar-actions">
        <button
          type="button"
          className="lib-titlebar-btn"
          aria-label="最小化"
          title="最小化"
          onClick={() => act("minimize")}
        >
          <svg width="12" height="12" viewBox="0 0 10 10" aria-hidden>
            <path d="M2 5h6" {...ICON_STROKE} />
          </svg>
        </button>

        <button
          type="button"
          className="lib-titlebar-btn"
          aria-label="最大化"
          title="最大化 / 还原"
          onClick={() => act("toggle-maximize")}
        >
          <svg width="12" height="12" viewBox="0 0 10 10" aria-hidden>
            <rect x="2.5" y="2.5" width="5" height="5" rx="1" {...ICON_STROKE} />
          </svg>
        </button>

        <button
          type="button"
          className="lib-titlebar-btn is-close"
          aria-label="关闭"
          title="关闭"
          onClick={() => act("close")}
        >
          <svg width="12" height="12" viewBox="0 0 10 10" aria-hidden>
            <path d="M3 3l4 4M7 3l-4 4" {...ICON_STROKE} />
          </svg>
        </button>
      </div>
    </div>
  );
}
