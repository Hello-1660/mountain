/**
 * 皮肤注入。
 *
 * 挂在 `App.tsx` 上而不是库窗口里 —— 因为皮肤可以声明作用于 `dock`，
 * 两个 WebView 都要生效。
 *
 * 注入方式只有一种：往 `<head>` 里插一个 `<style data-plugin-skin>`。
 * 不执行任何插件 JS（皮肤是 L0），因此没有权限问题。
 */

import { useCallback, useEffect, useRef, useState } from "react";
import { isTauri } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWebviewWindow } from "@tauri-apps/api/webviewWindow";

import {
  listSkins,
  frontendReady,
  loadStore,
  readSkinCss,
  setWindowBackdrop,
} from "../lib/api";
import type { AppStore } from "../types";

const STYLE_ATTR = "data-plugin-skin";
/** 与 index.html 内联脚本共用的首帧缓存 key */
const SKIN_CACHE_KEY = "mt.skin.cache.v1";

type SkinCache = { id: string; css: string; scopes: string[] };

function writeSkinCache(value: SkinCache | null): void {
  try {
    if (value) {
      localStorage.setItem(SKIN_CACHE_KEY, JSON.stringify(value));
    } else {
      localStorage.removeItem(SKIN_CACHE_KEY);
    }
  } catch {
    // localStorage 不可用（隐私模式等）时退化为纯异步加载，仅是可能闪一下
  }
}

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

/** 首帧皮肤处理完毕后通知后端显示窗口；整个 WebView 生命周期只发一次 */
function useFrontendReady() {
  const sent = useRef(false);
  return useCallback(() => {
    if (sent.current) return;
    sent.current = true;
    void frontendReady(currentWindowLabel()).catch((e: unknown) => {
      console.warn("[skin] 就绪信号发送失败：", String(e));
    });
  }, []);
}

function clearInjected(): void {
  document
    .querySelectorAll(`style[${STYLE_ATTR}]`)
    .forEach((n) => n.remove());
}

export function useActiveSkin(): void {
  /**
   * undefined = 还没从 store 读到设置（此时必须保留 index.html 预注入的样式）；
   * null      = 已确认使用内置外观；string = 选中的插件皮肤。
   * 三者不能混，否则启动时第一次 effect 会把预注入样式清掉，闪烁照旧。
   */
  const [skinId, setSkinId] = useState<string | null | undefined>(undefined);
  const notifyReady = useFrontendReady();

  /* 1) 读当前皮肤设置，并跟随 store 变更 */
  useEffect(() => {
    if (!isTauri()) return;
    void loadStore()
      .then((s) => setSkinId(s.ui?.activeSkin ?? null))
      .catch(() => setSkinId(null)); // 读不到设置就回退内置，别让预注入的旧皮肤一直挂着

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

    // 还没读到设置：什么都别动，让首帧预注入的 CSS 继续生效
    if (skinId === undefined) return;

    if (skinId === null) {
      clearInjected();
      writeSkinCache(null); // 切回内置：必须清掉，否则下次启动反而会闪旧皮肤
      void applyBackdrop(null);
      notifyReady();
      return;
    }

    void (async () => {
      try {
        // 作用窗口筛选：皮肤可能只声明了 dock 或只声明 library
        const skins = await listSkins();
        const meta = skins.find((s) => s.id === skinId);
        if (cancelled) return;
        if (!meta || meta.error) {
          // 插件被卸载 / 皮肤校验不通过：清掉预注入的旧样式和缓存
          clearInjected();
          writeSkinCache(null);
          if (meta?.error) console.warn(`[skin] ${meta.name} 不可用：${meta.error}`);
          notifyReady();
          return;
        }
        if (!meta.scopes.includes(currentWindowLabel())) {
          // 本窗口不在作用域内：保持内置外观。不动缓存，
          // 因为另一个窗口可能仍需要它（两个 WebView 共享 localStorage）。
          clearInjected();
          void applyBackdrop(null);
          notifyReady();
          return;
        }

        const css = await readSkinCss(skinId);
        if (cancelled) return;
        if (!css.trim()) {
          clearInjected();
          writeSkinCache(null);
          notifyReady();
          return;
        }
        // 先写缓存再换样式：即便本次进程立刻退出，下次启动也有首帧样式。
        writeSkinCache({ id: skinId, css, scopes: meta.scopes });
        // clear + append 之间不能有 await，否则中间会 paint 出默认外观
        clearInjected();
        void applyBackdrop(css);
        const el = document.createElement("style");
        el.setAttribute(STYLE_ATTR, skinId);
        el.textContent = css;
        document.head.appendChild(el);
        // 样式已在 DOM 中，此刻显示窗口的首帧就带皮肤
        notifyReady();
      } catch (e) {
        clearInjected();
        writeSkinCache(null);
        console.warn("[skin] 加载皮肤失败：", String(e));
        notifyReady(); // 失败也要让窗口出现，不能卡死
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [skinId]);

  /* 注意：这里刻意不做「卸载时 clearInjected」。
   * React StrictMode 在 dev 下会模拟一次卸载，那个 cleanup 会把
   * index.html 预注入的 <style> 清掉，反而制造出一帧默认外观。
   * 每次注入前本来就会 clearInjected，无需卸载时再清。 */
}
