import { useEffect, type RefObject } from "react";

type Ref = RefObject<HTMLElement | null>;

/**
 * 浮层/菜单的通用关闭行为：点击容器外部或按 Esc 关闭。
 *
 * `containerRef` 内的点击（含触发按钮本身）不算「外部」，避免「点一次关闭、
 * 紧随的 click 又打开」的抖动。可传数组——浮动层 portal 到 body 时，
 * 触发器和浮层是两个不相邻的容器，必须都算「内部」。
 */
export function useDismissable(
  open: boolean,
  containerRef: Ref | Ref[],
  onDismiss: () => void,
): void {
  useEffect(() => {
    if (!open) return;
    const refs = Array.isArray(containerRef) ? containerRef : [containerRef];
    const onDown = (e: MouseEvent) => {
      const target = e.target as Node;
      if (refs.some((r) => r.current?.contains(target))) return;
      onDismiss();
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onDismiss();
    };
    // 延后一帧再挂监听：避免「打开它的那次点击」立刻把自己关掉
    const timer = window.setTimeout(() => {
      window.addEventListener("mousedown", onDown, true);
    }, 0);
    window.addEventListener("keydown", onKey);
    return () => {
      window.clearTimeout(timer);
      window.removeEventListener("mousedown", onDown, true);
      window.removeEventListener("keydown", onKey);
    };
    // containerRef 数组每次渲染都是新引用，但里面的 ref 对象是稳定的，
    // 因此不进依赖列表，避免浮层一打开就被反复重挂监听。
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, onDismiss]);
}
