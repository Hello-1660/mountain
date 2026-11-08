/**
 * 自绘标题栏。
 *
 * 窗口在 `tauri.conf.json` 里设成 `decorations: false`（无系统边框），
 * 因此标题栏、拖动、窗口按钮都由这里接管：
 * - 拖动：`data-tauri-drag-region`（Tauri 原生支持的拖拽区域）
 * - 双击：切换最大化
 * - 关闭：调用 `close()`。窗口被销毁后，`show_library_window` 会按配置重建，
 *   所以热键唤醒依然可用（这条在 windows.rs 里是有意为之的兜底）
 *
 * 样式全部走 `--titlebar-*` 令牌，皮肤可以把它做成透明玻璃条，
 * 也可以做成一条与面板同材质的实心条。
 */

import { useEffect, useMemo } from "react";
import { getCurrentWindow } from "@tauri-apps/api/window";

const ICON_STROKE = {
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 1.2,
  strokeLinecap: "round" as const,
  strokeLinejoin: "round" as const,
};

export default function TitleBar({ title = "全部应用" }: { title?: string }) {
  const win = useMemo(() => getCurrentWindow(), []);

  // 与后端 show_library_window 里的 set_decorations(false) 互为保险：
  // 即便窗口是从其它路径显示的，也确保系统标题栏不会与自绘栏叠在一起。
  useEffect(() => {
    void win.setDecorations(false).catch((e: unknown) => {
      console.warn("[titlebar] 关闭系统装饰失败：", String(e));
    });
  }, [win]);

  return (
    <div
      className="lib-titlebar"
      data-tauri-drag-region
      onDoubleClick={() => void win.toggleMaximize()}
    >
      <span className="lib-titlebar-dot" aria-hidden />
      <span className="lib-titlebar-title" data-tauri-drag-region>
        {title}
      </span>
      <span className="lib-titlebar-spacer" data-tauri-drag-region />

      <div
        className="lib-titlebar-actions"
        // Tauri 的 drag-region 在 document 上监听 mousedown；
        // 冒泡上去会让按钮点击被当作"开始拖窗口"吞掉
        onMouseDown={(e) => e.stopPropagation()}
        onDoubleClick={(e) => e.stopPropagation()}
      >
        <button
          type="button"
          className="lib-titlebar-btn"
          aria-label="最小化"
          title="最小化"
          onClick={() => void win.minimize()}
        >
          <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden>
            <path d="M2 5h6" {...ICON_STROKE} />
          </svg>
        </button>

        <button
          type="button"
          className="lib-titlebar-btn"
          aria-label="最大化"
          title="最大化 / 还原"
          onClick={() => void win.toggleMaximize()}
        >
          <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden>
            <rect x="2.5" y="2.5" width="5" height="5" rx="1" {...ICON_STROKE} />
          </svg>
        </button>

        <button
          type="button"
          className="lib-titlebar-btn is-close"
          aria-label="关闭"
          title="关闭"
          onClick={() => void win.close()}
        >
          <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden>
            <path d="M3 3l4 4M7 3l-4 4" {...ICON_STROKE} />
          </svg>
        </button>
      </div>
    </div>
  );
}
