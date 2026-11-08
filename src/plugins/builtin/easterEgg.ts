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

/**
 * 弹层**自带全部关键样式**（inline），不依赖库窗口的 CSS。
 *
 * 第一版复用 `.lib-modal-mask` / `.lib-easter-img` 但没显示出来：
 * 插件把节点挂到 `document.body`，而根元素有 `zoom` 且各层 stacking context
 * 复杂，纯靠 class 的 `position: fixed` + `z-index` 不可靠。
 * 插件不该假设宿主 CSS 一定生效，所以这里把定位、层级、居中、遮罩全写死。
 */
function showOverlay(src: string): void {
  closeOverlay();
  console.info("[easter] 打开弹层：", src);

  const mask = document.createElement("div");
  mask.setAttribute("data-easter-overlay", "");
  Object.assign(mask.style, {
    position: "fixed",
    inset: "0",
    zIndex: "2147483000",
    display: "grid",
    placeItems: "center",
    padding: "24px",
    background: "rgba(4, 6, 12, 0.62)",
    backdropFilter: "blur(2px)",
    cursor: "zoom-out",
  });

  const img = document.createElement("img");
  img.src = src;
  img.alt = "彩蛋";
  Object.assign(img.style, {
    maxWidth: "min(860px, 88vw)",
    maxHeight: "82vh",
    borderRadius: "20px",
    border: "1px solid rgba(255,255,255,0.12)",
    boxShadow: "0 24px 60px rgba(0,0,0,0.55)",
    cursor: "default",
  });
  img.addEventListener("click", (e) => e.stopPropagation());
  // 图片加载失败时不要留一个空遮罩，给出可读提示
  img.addEventListener("error", () => {
    const tip = document.createElement("div");
    Object.assign(tip.style, {
      color: "#c9cee0",
      font: "14px/1.6 system-ui, sans-serif",
      textAlign: "center",
      maxWidth: "70vw",
      wordBreak: "break-all",
    });
    tip.textContent = `图片加载失败：${src}`;
    img.replaceWith(tip);
  });

  const onKey = (e: KeyboardEvent) => {
    if (e.key === "Escape") closeOverlay();
  };
  mask.addEventListener("click", () => closeOverlay());
  document.addEventListener("keydown", onKey);
  mask.appendChild(img);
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
