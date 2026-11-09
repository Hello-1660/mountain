/**
 * 首屏数据（宿主注入）。
 *
 * 宿主在 WebView 创建之前把 `store` / `catalog` 快照写进 `window.__MT_BOOT_DATA__`
 * （见 `src-tauri/src/boot_data.rs`）。这里负责把它取出来，
 * 供组件用 `useState(初值)` 同步初始化——于是第一次 render 就是完整界面，
 * 而不是「先渲染空壳、等 IPC 回来再填」。
 *
 * 三条纪律：
 *
 * 1. **幂等**。`bootStore()` / `bootCatalog()` 每次返回同一份启动快照，
 *    不做"取走即失效"的消费标记——React StrictMode 会把初始化函数跑两遍，
 *    带副作用的取用方式在第二遍会拿到 null，行为不可预测。
 *    快照只有在窗口重建（= 新 WebView）时才会变，不存在被旧值污染的路径。
 * 2. **必须有兜底**。注入可能因为体积超限、首次运行没有数据、浏览器预览等原因缺席，
 *    此时返回 null，调用方照旧走 `loadStore()` 异步链路。
 * 3. **失败不外抛**。拿到畸形数据只是退回 IPC，绝不能让界面白屏。
 */

import type { AppCatalogDto, AppStore } from "../types";

type BootPayload = {
  store?: AppStore;
  catalog?: AppCatalogDto;
};

let resolved: BootPayload | null | undefined;

function payload(): BootPayload | null {
  if (resolved !== undefined) return resolved;
  try {
    const g = window as unknown as { __MT_BOOT_DATA__?: BootPayload };
    resolved = g.__MT_BOOT_DATA__ ?? null;
  } catch {
    resolved = null;
  }
  return resolved;
}

/** 首屏 store 快照；宿主未注入时返回 null */
export function bootStore(): AppStore | null {
  return payload()?.store ?? null;
}

/** 首屏应用目录快照（只有 library 窗口会被注入）；未注入时返回 null */
export function bootCatalog(): AppCatalogDto | null {
  return payload()?.catalog ?? null;
}

/**
 * 首屏皮肤 id，供 `useActiveSkin` 同步初始化。
 *
 * 与 `__MT_BOOT_DATA__` 不同，这个**不消费**：皮肤是幂等状态，
 * 重复读取只是得出同一个结论，不存在覆盖问题。
 *
 * 返回 `undefined` 表示宿主没注入皮肤信息（浏览器预览等）——
 * 调用方据此保留"还不知道"的三态语义。
 */
export function bootSkinId(): string | null | undefined {
  try {
    const g = window as unknown as {
      __MT_BOOT_SKIN__?: { id?: string; css?: string };
    };
    const skin = g.__MT_BOOT_SKIN__;
    if (!skin || typeof skin.id !== "string") return undefined;
    return skin.id.trim() ? skin.id : null;
  } catch {
    return undefined;
  }
}
