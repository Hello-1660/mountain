/**
 * 皮肤注入。
 *
 * 挂在 `App.tsx` 上而不是库窗口里 —— 因为皮肤可以声明作用于 `dock`，
 * 两个 WebView 都要生效。
 *
 * 注入方式只有一种：往 `<head>` 里插一个 `<style data-plugin-skin>`。
 * 不执行任何插件 JS（皮肤是 L0），因此没有权限问题。
 */

import { useEffect, useState } from "react";
import { isTauri } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWebviewWindow } from "@tauri-apps/api/webviewWindow";

import {
  listSkins,
  loadStore,
  readSkinCss,
  setWindowBackdrop,
} from "../lib/api";
import type { AppStore } from "../types";

const STYLE_ATTR = "data-plugin-skin";

function currentWindowLabel(): string {
  try {
    return getCurrentWebviewWindow().label || "web";
  } catch {
    return "web";
  }
}

/**
 * OS 级材质是**可选**的：DWM 亚克力没有强度参数，一开就偏重。
 * 皮肤必须显式写 `--window-frost-os: acrylic | mica` 才会启用；
 * 不写或写 none 时只用 CSS 那层可精细调节的轻磨砂。
 */
function osBackdropKind(css: string | null): "acrylic" | "mica" | "none" {
  if (!css) return "none";
  const m = /--window-frost-os\s*:\s*([^;]+);/i.exec(css);
  if (!m) return "none";
  const v = m[1].trim().toLowerCase();
  return v === "acrylic" || v === "mica" ? v : "none";
}

/** 只在库窗口调用：dock 按用户要求保持纯透明，不施加 OS 材质 */
async function applyBackdrop(css: string | null): Promise<void> {
  if (currentWindowLabel() !== "library") return;
  try {
    await setWindowBackdrop(osBackdropKind(css));
  } catch (e) {
    // 旧版 Windows 或材质不可用时降级，CSS 层磨砂仍然生效
    console.warn("[skin] OS 背景材质不可用：", String(e));
  }
}

function clearInjected(): void {
  document
    .querySelectorAll(`style[${STYLE_ATTR}]`)
    .forEach((n) => n.remove());
}

export function useActiveSkin(): void {
  const [skinId, setSkinId] = useState<string | null>(null);

  /* 1) 读当前皮肤设置，并跟随 store 变更 */
  useEffect(() => {
    if (!isTauri()) return;
    void loadStore()
      .then((s) => setSkinId(s.ui?.activeSkin ?? null))
      .catch(() => {});

    let unlisten: (() => void) | undefined;
    void listen<AppStore>("store-updated", (e) => {
      setSkinId(e.payload.ui?.activeSkin ?? null);
    }).then((fn) => {
      unlisten = fn;
    });
    return () => {
      unlisten?.();
    };
  }, []);

  /* 2) 按当前设置注入 / 移除样式 */
  useEffect(() => {
    let cancelled = false;

    if (!skinId) {
      clearInjected();
      void applyBackdrop(null);
      return;
    }

    void (async () => {
      try {
        // 作用窗口筛选：皮肤可能只声明了 dock 或只声明 library
        const skins = await listSkins();
        const meta = skins.find((s) => s.id === skinId);
        if (cancelled || !meta) return;
        if (meta.error) {
          console.warn(`[skin] ${meta.name} 不可用：${meta.error}`);
          return;
        }
        if (!meta.scopes.includes(currentWindowLabel())) {
          // 本窗口不在作用域内：保持内置外观
          clearInjected();
          void applyBackdrop(null);
          return;
        }

        const css = await readSkinCss(skinId);
        if (cancelled) return;
        clearInjected();
        // 把 CSS 里的磨砂意图翻译成 DWM 亚克力（仅库窗口）
        void applyBackdrop(css);
        if (!css.trim()) return;
        const el = document.createElement("style");
        el.setAttribute(STYLE_ATTR, skinId);
        el.textContent = css;
        document.head.appendChild(el);
      } catch (e) {
        console.warn("[skin] 加载皮肤失败：", String(e));
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [skinId]);

  /* 3) 组件卸载时清掉注入的样式，避免热更新残留 */
  useEffect(() => clearInjected, []);
}
