/**
 * 内置插件：彩蛋。
 *
 * 迁移自原先写死在 `useLibraryKeyboard` 里的硬编码逻辑。迁移后宿主不再知道
 * "彩蛋"是什么 —— 它只是又一个搜索插件。
 *
 * 这里刻意**不扩展宿主契约**：结果不带 action，弹层由插件自己的 `activate`
 * 用 DOM 实现（L1 插件与宿主同源，本来就有这个能力）。如果为此新增一种
 * `host` 动作类型，等于让宿主反过来认识插件语义，方向是错的。
 */

import { registerBuiltinSearch } from "../registry";
import type { SearchPlugin, SearchResult } from "../types";

/** 输入这些名字（完全匹配）会出现一条彩蛋结果 */
export const EASTER_NAMES = [
  "夜雨声烦",
  "峰不语",
  "拂云秋影中",
  "札克",
  "梦道",
  "猫眼石",
  "脱氧",
  "诩",
  "雨伞",
] as const;

function imageSrc(name: string): string {
  return `${import.meta.env.BASE_URL}easter/${name}.jpg`;
}

/** 复用库窗口既有的弹层样式，避免插件自带一套视觉 */
function showOverlay(src: string): void {
  closeOverlay();

  const mask = document.createElement("div");
  mask.className = "lib-modal-mask";
  mask.setAttribute("data-easter-overlay", "");

  const img = document.createElement("img");
  img.className = "lib-easter-img";
  img.src = src;
  img.alt = "彩蛋";
  img.addEventListener("click", (e) => e.stopPropagation());

  const onKey = (e: KeyboardEvent) => {
    if (e.key === "Escape") closeOverlay();
  };
  const close = () => closeOverlay();

  mask.addEventListener("click", close);
  document.addEventListener("keydown", onKey);
  document.body.appendChild(mask);
}

function closeOverlay(): void {
  document
    .querySelectorAll("[data-easter-overlay]")
    .forEach((n) => n.remove());
}

export const easterEggPlugin: SearchPlugin = {
  id: "builtin.easter-egg",
  title: "彩蛋",
  minLength: 1,

  async search(query): Promise<SearchResult[]> {
    // 与原实现一致：完全匹配（不做包含匹配，否则打字过程会频繁误触）
    const hit = EASTER_NAMES.find((n) => n === query.trim());
    if (!hit) return [];
    return [
      {
        id: `easter:${hit}`,
        title: hit,
        subtitle: "彩蛋 · 点击查看",
        kind: "easter",
      },
    ];
  },

  async activate(result) {
    const name = result.title;
    if (!EASTER_NAMES.includes(name as (typeof EASTER_NAMES)[number])) return;
    showOverlay(imageSrc(name));
  },
};

export function register(): void {
  registerBuiltinSearch(easterEggPlugin);
}
