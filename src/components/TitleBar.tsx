/**
 * 自绘标题栏（library 窗口 `decorations: false`）。
 *
 * 两条结构约定是踩过坑之后定的：
 *
 * 1. **拖拽区是独立的兄弟层，按钮不是它的后代**。
 *    把 `data-tauri-drag-region` 挂在整条栏上时，Tauri 的 document 级
 *    mousedown 监听会把按钮一起吞掉（表现为"点了没反应"）。
 *    现在拖拽层单独铺底，文字用 pointer-events:none 让事件穿透，
 *    按钮在高一层且独立，互不干扰。
 *
 * 2. **拖动显式调 `startDragging()`**，不用 `data-tauri-drag-region`：
 *    两者底层是同一个 IPC，但显式调用只有一个触发点。
 *
 * 窗口按钮走项目自己的 `window_action` IPC（后端用 AppHandle 找窗口），
 * 与其余 20 多个命令同构。
 */

import { useEffect, useMemo, type MouseEvent } from "react";
import { invoke } from "@tauri-apps/api/core";
import { getCurrentWindow } from "@tauri-apps/api/window";

const ICON_STROKE = {
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 1.2,
  strokeLinecap: "round" as const,
  strokeLinejoin: "round" as const,
};

type Action = "minimize" | "toggle-maximize" | "close";

export default function TitleBar({ title = "启动台" }: { title?: string }) {
  const win = useMemo(() => getCurrentWindow(), []);

  // 挂载时兜底关掉系统装饰：配置是编译期嵌入的，
  // 旧二进制可能仍带原生栏，会和自绘条叠成两条。
  useEffect(() => {
    void win.setDecorations(false).catch((e: unknown) => {
      console.warn("[titlebar] 关闭系统装饰失败：", String(e));
    });
  }, [win]);

  const act = (action: Action) => {
    void invoke("window_action", { action }).catch((e: unknown) => {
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

      {/* 应用图标（原来是个纯装饰圆点）：标题栏左侧放窗口身份，比一个点更有信息 */}
      <img
        className="lib-titlebar-app"
        src="/mountain-icon.png"
        alt=""
        aria-hidden
      />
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
