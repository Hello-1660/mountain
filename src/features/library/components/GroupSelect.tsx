/**
 * 「加入分组」自定义下拉。
 *
 * 替代原生 <select>：原生展开列表由 OS 渲染，CSS 无法统一成白磨砂浮层。
 * 这里刻意**复用 `.lib-scope-pop` / `.lib-scope-item`** 这两个已有的下拉类，
 * 于是宿主样式、两款玻璃皮肤的浮层反色规则都不用再写第二套，
 * 视觉上和「搜索范围」下拉是同一个组件语言。
 *
 * 交互：点击开合、点击外部/Esc 关闭（useDismissable）、
 * ↑↓ 打开并把焦点移到首项、选项可 Tab / Enter 触发。
 */

import { useCallback, useMemo, useRef, useState, type KeyboardEvent } from "react";

import { IconCheck, IconChevronDown } from "../../../components/icons";
import { useDismissable } from "../../../hooks/useDismissable";
import { DOCK_GROUP_ID, type AppGroup } from "../../../types";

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

export default function GroupSelect({
  groups,
  joinedIds,
  isInDock,
  onSelect,
}: Props) {
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLDivElement>(null);
  const popRef = useRef<HTMLDivElement>(null);
  const close = useCallback(() => setOpen(false), []);
  useDismissable(open, wrapRef, close);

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

  const focusFirst = () => {
    requestAnimationFrame(() => {
      popRef.current?.querySelector<HTMLButtonElement>("button")?.focus();
    });
  };

  const onTriggerKeyDown = (e: KeyboardEvent<HTMLButtonElement>) => {
    if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !open) {
      e.preventDefault();
      setOpen(true);
      focusFirst();
    }
  };

  return (
    <div className="lib-group-select-wrap" ref={wrapRef}>
      <button
        type="button"
        className="lib-group-select-trigger"
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-label="加入分组"
        title="加入分组"
        onClick={() => setOpen((v) => !v)}
        onKeyDown={onTriggerKeyDown}
      >
        <span>选择分组…</span>
        <IconChevronDown size={12} />
      </button>

      {open && (
        <div
          className="lib-scope-pop lib-group-select-pop"
          role="listbox"
          aria-label="选择分组"
          ref={popRef}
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
        </div>
      )}
    </div>
  );
}
