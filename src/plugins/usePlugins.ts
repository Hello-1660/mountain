/**
 * 插件元数据的 React 入口。
 *
 * 只拉 `list_plugins` 的元数据（不 import 任何插件模块），并订阅
 * `plugins-changed` —— 用户在设置面板启停插件、或往目录里拷了新插件后，
 * 列表会自动刷新。模块本体仍由 `loader.ts` 在真正需要时懒加载。
 */

import { useCallback, useEffect, useState } from "react";
import { isTauri } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";

import { listPlugins } from "../lib/api";
import type { BrokenPluginDto, PluginDto, PluginListDto } from "../types";
import { clearPluginCache } from "./loader";

export interface PluginsState {
  /** 后端首次发现是否完成；false 时列表可能暂时为空 */
  ready: boolean;
  plugins: PluginDto[];
  /** 装坏的插件目录，用于在设置面板提示用户 */
  broken: BrokenPluginDto[];
  /** 被用户卸载的内置插件 id */
  removedBuiltins: string[];
  error: string | null;
}

const EMPTY: PluginsState = {
  ready: false,
  plugins: [],
  broken: [],
  removedBuiltins: [],
  error: null,
};

export function usePlugins() {
  const [state, setState] = useState<PluginsState>(EMPTY);

  const apply = useCallback((dto: PluginListDto) => {
    setState({
      ready: dto.ready,
      plugins: dto.plugins,
      broken: dto.broken,
      removedBuiltins: dto.removedBuiltins ?? [],
      error: null,
    });
  }, []);

  const refresh = useCallback(() => {
    if (!isTauri()) {
      // 浏览器预览没有后端：直接视为就绪且无插件
      setState({ ...EMPTY, ready: true });
      return;
    }
    void listPlugins()
      .then(apply)
      .catch((e: unknown) => {
        setState((s) => ({ ...s, ready: true, error: String(e) }));
      });
  }, [apply]);

  useEffect(() => {
    refresh();
  }, [refresh]);

  useEffect(() => {
    if (!isTauri()) return;
    let unlisten: (() => void) | undefined;
    void listen<PluginListDto>("plugins-changed", (e) => {
      // 启停或增删插件后，之前加载过的模块缓存必须失效
      clearPluginCache();
      apply(e.payload);
    }).then((fn) => {
      unlisten = fn;
    });
    return () => {
      unlisten?.();
    };
  }, [apply]);

  /** 按能力筛选已启用插件（W2 扫描 / W3 搜索 / W4 皮肤复用） */
  const enabledOf = useCallback(
    (kind: PluginDto["kinds"][number]) =>
      state.plugins.filter((p) => p.enabled && p.kinds.includes(kind)),
    [state.plugins],
  );

  return { ...state, refresh, enabledOf };
}

export type PluginsApi = ReturnType<typeof usePlugins>;
