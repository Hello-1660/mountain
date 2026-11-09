/**
 * 皮肤注入。
 *
 * 挂在 `App.tsx` 上而不是库窗口里 —— 因为皮肤可以声明作用于 `dock`，
 * 两个 WebView 都要生效。
 *
 * 注入方式只有一种：往 `<head>` 里插一个 `<style data-plugin-skin>`。
 * 不执行任何插件 JS（皮肤是 L0），因此没有权限问题。
 *
 * 这里**不是**首帧样式的唯一来源：宿主在 WebView 创建时已经通过
 * `initialization_script` 注入过一份（见 `src-tauri/src/skin_boot.rs`）。
 * 本 hook 负责的是「按 store 里的真实设置校验并收敛到正确结果」，
 * 以及把就绪信号发给后端、由后端决定何时显示窗口。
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
import { bootDiag, markDiag } from "../lib/bootDiag";
import { bootSkinId } from "../lib/bootData";
import { whenDockSized } from "../lib/readyGate";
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

/**
 * 材质必须在窗口显示之前生效。
 *
 * 之前这里是 `void applyBackdrop(...)`（不等待），于是 show 出去的第一帧
 * 是「CSS 玻璃但没有 DWM 材质」，几十毫秒后材质到位，画面突然变一次——
 * 这正是「启动时闪一下」里最难解释的那一类：样式明明已经注入过了。
 *
 * 但它是一条 IPC + Win32 调用，失败或卡住都不能让窗口永远不出现，所以加超时。
 */
async function applyBackdropBeforeShow(css: string | null): Promise<void> {
  await Promise.race([
    applyBackdrop(css),
    new Promise<void>((resolve) => window.setTimeout(resolve, 400)),
  ]);
}

/** 首帧皮肤处理完毕后通知后端显示窗口；整个 WebView 生命周期只发一次 */
function useFrontendReady() {
  const sent = useRef(false);
  return useCallback(() => {
    if (sent.current) return;
    sent.current = true;

    const label = currentWindowLabel();
    markDiag("ready.at", performance.now());

    let fired = false;
    const fire = async () => {
      if (fired) return;
      fired = true;
      // dock 的窗口宽度要等磁贴量完才知道。若此刻就 show，会先窄后宽跳一下——
      // 那是"闪"里最容易被当成皮肤问题的一种，其实与样式无关。
      if (label === "dock") await whenDockSized();
      markDiag("ready.sentAt", performance.now());
      void frontendReady(label, bootDiag()).catch((e: unknown) => {
        console.warn("[skin] 就绪信号发送失败：", String(e));
      });
    };

    // 等两帧再显示：第一帧是 React 提交后的样式计算，第二帧才是真正画上屏的那帧。
    // 隐藏中的窗口 rAF 可能被节流甚至不触发（WebView2 会暂停不可见页面的渲染循环），
    // 所以必须用定时器兜底，绝不能把 show 无限推迟。
    requestAnimationFrame(() => requestAnimationFrame(fire));
    window.setTimeout(fire, 120);
  }, []);
}

function clearInjected(): void {
  document
    .querySelectorAll(`style[${STYLE_ATTR}]`)
    .forEach((n) => n.remove());
}

/**
 * 换上新样式，再移除旧的。
 *
 * 顺序不能反：先清后插会留下一个「没有任何皮肤样式」的瞬间，
 * 即使只是同一帧内的两次 DOM 操作，也可能被合成器捕捉到并画出来。
 */
function swapInjected(id: string, css: string): void {
  const old = Array.from(document.querySelectorAll(`style[${STYLE_ATTR}]`));
  const el = document.createElement("style");
  el.setAttribute(STYLE_ATTR, id);
  el.textContent = css;
  document.head.appendChild(el);
  for (const n of old) n.remove();
  markDiag("inject.at", performance.now());
  markDiag("inject.bytes", css.length);
  markDiag("inject.id", id);
}

export function useActiveSkin(): void {
  /**
   * undefined = 还不知道（浏览器预览，或宿主没注入皮肤信息）；
   * null      = 内置外观；string = 选中的插件皮肤。
   *
   * 初值直接取宿主注入的 `__MT_BOOT_SKIN__.id`：这是一个**同步**结论，
   * 于是下面第 2 个 effect 在挂载时就能立刻开工，不必等一次 IPC 往返。
   * 之前初值恒为 undefined，等于强迫整条注入链多等一个 round-trip。
   *
   * 之后仍会被 store 的权威值覆盖（两个 WebView 共享同一份设置）。
   */
  const [skinId, setSkinId] = useState<string | null | undefined>(() => bootSkinId());
  const notifyReady = useFrontendReady();

  /* 1) 读当前皮肤设置，并跟随 store 变更 */
  useEffect(() => {
    if (!isTauri()) return;
    void loadStore()
      .then((s) => setSkinId(s.ui?.activeSkin ?? null))
      .catch(() => {
        // 读不到设置：保留已注入的样式，别把首帧皮肤撤掉（那才是闪）
        setSkinId((cur) => (cur === undefined ? null : cur));
      });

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
      void applyBackdropBeforeShow(null).then(notifyReady);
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
          await applyBackdropBeforeShow(null);
          notifyReady();
          return;
        }
        if (!meta.scopes.includes(currentWindowLabel())) {
          // 本窗口不在作用域内：保持内置外观。不动缓存，
          // 因为另一个窗口可能仍需要它（两个 WebView 共享 localStorage）。
          clearInjected();
          await applyBackdropBeforeShow(null);
          notifyReady();
          return;
        }

        const css = await readSkinCss(skinId);
        if (cancelled) return;
        if (!css.trim()) {
          clearInjected();
          writeSkinCache(null);
          await applyBackdropBeforeShow(null);
          notifyReady();
          return;
        }
        // 先写缓存再换样式：即便本次进程立刻退出，下次启动也有首帧样式。
        writeSkinCache({ id: skinId, css, scopes: meta.scopes });
        swapInjected(skinId, css);
        // 材质是窗口合成的一部分，也必须赶在 show 之前就位
        await applyBackdropBeforeShow(css);
        if (cancelled) return;
        // 样式与材质都已就位，此刻显示窗口的首帧就带皮肤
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
   * 每次注入前本来就会 swapInjected，无需卸载时再清。 */
}
