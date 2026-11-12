/**
 * 「加入分组」自定义下拉。
 *
 * 替代原生 <select>：原生展开列表由 OS 渲染，CSS 无法统一成浅玻璃浮层，
 * 和右侧详情面板的材质对不上（原生 option 永远是系统白/深色）。
 *
 * 两个关键实现决定：
 *
 * 1. **浮层 portal 到 body，用 fixed 定位**。
 *    详情面板是 `overflow-y: auto` 的滚动容器，绝对定位的浮层往下一超出
 *    就被裁掉、还撑出滚动条——用户得先滚面板才能看全选项。
 *    挂到 body 后脱离该容器，同时按触发器剩余空间决定向上还是向下展开，
 *    保证一次看全 6~8 个分组、不用滚。
 *
 * 2. **坐标要除以 UI_SCALE**。启动台整体 zoom 1.15，
 *    `getBoundingClientRect()` 给的是视觉坐标，而 fixed 的 top/left 会被
 *    zoom 再放大一次，直接套用会偏出去 15%。（与右键菜单同一套换算）
 *
 * 视觉上复用 `.lib-scope-pop` / `.lib-scope-item`，浮层反色规则自动生效。
 */

import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
} from "react";
import { createPortal } from "react-dom";

import { IconCheck, IconChevronDown } from "./icons";
import { useDismissable } from "../hooks/useDismissable";
import { DOCK_GROUP_ID, type AppGroup } from "../types";

/** 与 tokens.css 的 --ui-scale 同步 */
const UI_SCALE = 1.15;
const GAP = 6;
const EDGE = 12;
const MAX_POP_H = 420;

interface Props {
  groups: AppGroup[];
  /** 已加入的分组 id（便捷启动单独用 isInDock 判断） */
  joinedIds: string[];
  isInDock: boolean;
  onSelect: (groupId: string) => void;
}

interface Option {
  id: string;
  name: string;
  joined: boolean;
}

interface Placement {
  left: number;
  width: number;
  top?: number;
  bottom?: number;
  maxHeight: number;
}

export default function GroupSelect({
  groups,
  joinedIds,
  isInDock,
  onSelect,
}: Props) {
  const [open, setOpen] = useState(false);
  const [place, setPlace] = useState<Placement | null>(null);
  const wrapRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const popRef = useRef<HTMLDivElement>(null);
  const close = useCallback(() => setOpen(false), []);
  // 浮层已 portal 出去，算「内部」时要把两个容器都算上，否则点选项会被判成外部点击
  useDismissable(open, [wrapRef, popRef], close);

  const options = useMemo<Option[]>(
    () => [
      { id: DOCK_GROUP_ID, name: "便捷启动", joined: isInDock },
      ...groups.map((g) => ({
        id: g.id,
        name: g.name,
        joined: joinedIds.includes(g.id),
      })),
    ],
    [groups, joinedIds, isInDock],
  );

  /** 按触发器的可用空间决定展开方向与高度，保证首屏看全、不出现滚动 */
  const measure = useCallback((): Placement | null => {
    const el = triggerRef.current;
    if (!el) return null;
    const r = el.getBoundingClientRect();
    const vh = window.innerHeight / UI_SCALE;
    const spaceBelow = vh - r.bottom / UI_SCALE - GAP - EDGE;
    const spaceAbove = r.top / UI_SCALE - GAP - EDGE;
    // 下方放不下 200px 且上方更宽裕时向上翻
    const openUp = spaceBelow < 200 && spaceAbove > spaceBelow;
    const maxHeight = Math.max(
      120,
      Math.min(openUp ? spaceAbove : spaceBelow, MAX_POP_H),
    );

    return {
      left: r.left / UI_SCALE,
      width: r.width / UI_SCALE,
      maxHeight,
      ...(openUp
        ? { bottom: (window.innerHeight - r.top) / UI_SCALE + GAP }
        : { top: r.bottom / UI_SCALE + GAP }),
    };
  }, []);

  const toggle = () => {
    if (open) {
      setOpen(false);
      return;
    }
    const p = measure();
    if (!p) return;
    setPlace(p);
    setOpen(true);
  };

  // 每次打开都从列表顶部开始，不继承上一次的滚动位置
  useLayoutEffect(() => {
    if (open && popRef.current) popRef.current.scrollTop = 0;
  }, [open]);

  // 窗口尺寸变化或面板滚动时直接收起：浮层是 fixed 的，不跟着走就会错位
  useEffect(() => {
    if (!open) return;
    const onViewportChange = (e: Event) => {
      if (popRef.current?.contains(e.target as Node)) return;
      setOpen(false);
    };
    window.addEventListener("resize", onViewportChange);
    window.addEventListener("scroll", onViewportChange, true);
    return () => {
      window.removeEventListener("resize", onViewportChange);
      window.removeEventListener("scroll", onViewportChange, true);
    };
  }, [open]);

  const focusFirst = () => {
    requestAnimationFrame(() => {
      popRef.current?.querySelector<HTMLButtonElement>("button")?.focus();
    });
  };

  const onTriggerKeyDown = (e: KeyboardEvent<HTMLButtonElement>) => {
    if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !open) {
      e.preventDefault();
      toggle();
      focusFirst();
    }
  };

  return (
    <div className="lib-group-select-wrap" ref={wrapRef}>
      <button
        type="button"
        ref={triggerRef}
        className="lib-group-select-trigger"
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-label="加入分组"
        title="加入分组"
        onClick={toggle}
        onKeyDown={onTriggerKeyDown}
      >
        <span>选择分组…</span>
        <IconChevronDown size={12} />
      </button>

      {open &&
        place &&
        createPortal(
          <div
            ref={popRef}
            className="lib-scope-pop lib-group-select-pop"
            role="listbox"
            aria-label="选择分组"
            style={{
              left: place.left,
              width: place.width,
              top: place.top,
              bottom: place.bottom,
              maxHeight: place.maxHeight,
            }}
          >
            {options.map((o) => (
              <button
                key={o.id}
                type="button"
                role="option"
                aria-selected={o.joined}
                className="lib-scope-item lib-group-select-item"
                onClick={() => {
                  onSelect(o.id);
                  setOpen(false);
                }}
              >
                <span className="lib-group-select-name">{o.name}</span>
                {o.joined && (
                  <>
                    <span className="lib-group-select-tag">已加入</span>
                    <IconCheck size={12} strokeWidth={2.2} />
                  </>
                )}
              </button>
            ))}
          </div>,
          document.body,
        )}
    </div>
  );
}
