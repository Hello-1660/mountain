/**
 * 搜索聚合：内置应用搜索 + 第三方插件。
 *
 * 两条路径刻意分开，原因不同：
 * - **应用列表**（`apps`）同步计算：它决定主列表渲染，必须跟手，不能因为
 *   走了插件管道而在输入时闪烁。实现复用的是同一个 `matchesApp`，
 *   与 `builtin.app-search` 插件不存在两份逻辑。
 * - **插件分区**（`groups`）异步聚合：防抖 150ms，单插件 3s 熔断，
 *   任一插件抛错/超时只影响它自己（`failures`），主流程照常。
 */

import { useEffect, useMemo, useRef, useState } from "react";

import { registerBuiltinPlugins } from "../../../plugins/builtin";
import { builtinSearchPlugins } from "../../../plugins/registry";
import { matchesApp } from "../../../plugins/builtin/appSearch";
import { loadSearchPlugins } from "../../../plugins/loader";
import type {
  SearchContext,
  SearchHostData,
  SearchPlugin,
  SearchResult,
} from "../../../plugins/types";
import type { PluginDto, ScannedApp } from "../../../types";

/** 单插件熔断阈值 */
export const PLUGIN_TIMEOUT_MS = 3000;
/** 插件分区的防抖，避免每次击键都去 import / 调用插件 */
const EXTERNAL_DEBOUNCE_MS = 150;
/** 单插件最多返回条数 */
const PLUGIN_RESULT_LIMIT = 20;
/**
 * 内置「应用搜索」的产出就是主列表本身，不再单独作为分区展示；
 * 若把它也塞进分区，搜索时会出现"应用结果"与主列表重复两份。
 */
const BUILTIN_APP_SEARCH_ID = "builtin.app-search";

export interface PluginResultGroup {
  pluginId: string;
  pluginTitle: string;
  results: SearchResult[];
  /** 插件自定义行渲染（可缺省） */
  render?: SearchPlugin["render"];
  /** 插件的自定义激活逻辑（custom 动作由插件自己消费） */
  activate?: SearchPlugin["activate"];
}

export interface SearchOutcome {
  /** 主列表（应用），query 为空时等于当前域全部应用 */
  apps: ScannedApp[];
  /** 第三方插件的分区结果 */
  groups: PluginResultGroup[];
  /** 本次失败/超时的插件，用于在不打扰的前提下提示 */
  failures: Array<{ pluginId: string; error: string }>;
}

function withTimeout<T>(p: Promise<T>, ms: number, label: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(label)), ms);
    p.then(
      (v) => {
        clearTimeout(timer);
        resolve(v);
      },
      (e: unknown) => {
        clearTimeout(timer);
        reject(e instanceof Error ? e : new Error(String(e)));
      },
    );
  });
}

export function useSearch(params: {
  query: string;
  /** 当前搜索域内的应用（有序，来自分组/搜索域） */
  hostApps: ScannedApp[];
  scopeId: string;
  aliases: Record<string, string>;
  /** 已启用的外部插件（调用方负责按 kinds 过滤并 memo） */
  plugins: PluginDto[];
}): SearchOutcome {
  const { query, hostApps, scopeId, aliases, plugins } = params;

  // 宿主数据用 ref 传递：它们每次渲染都是新引用，直接进依赖会让 effect 反复重跑
  const hostRef = useRef<SearchHostData>({ apps: hostApps, scopeId, aliases });
  hostRef.current = { apps: hostApps, scopeId, aliases };

  const apps = useMemo(() => {
    const needle = query.trim().toLowerCase();
    if (!needle) return hostApps;
    return hostApps.filter((a) => matchesApp(a, needle, aliases));
  }, [query, hostApps, aliases]);

  const [groups, setGroups] = useState<PluginResultGroup[]>([]);
  const [failures, setFailures] = useState<SearchOutcome["failures"]>([]);

  // 只用 id 列表做依赖，避免插件对象引用变化导致重复加载
  const pluginKey = useMemo(
    () => plugins.map((p) => p.id).join("|"),
    [plugins],
  );

  useEffect(() => {
    const needle = query.trim();
    if (!needle) {
      setGroups([]);
      setFailures([]);
      return;
    }

    // 内置插件只注册一次（外部插件由 loader 负责）
    registerBuiltinPlugins();
    // 内置插件随程序打包，无需 import，直接参与聚合
    const builtin = builtinSearchPlugins().filter(
      (p) => p.id !== BUILTIN_APP_SEARCH_ID,
    );
    const metas = plugins;

    // 既没有内置可跑的、也没有外部插件时，没必要进入管道
    if (builtin.length === 0 && metas.length === 0) {
      setGroups([]);
      setFailures([]);
      return;
    }

    const ctrl = new AbortController();

    const timer = setTimeout(() => {
      void (async () => {
        const baseCtx: SearchContext = {
          signal: ctrl.signal,
          limit: PLUGIN_RESULT_LIMIT,
          host: hostRef.current,
        };

        type BatchItem = {
          plugin: SearchPlugin;
          settings: Record<string, unknown>;
        };

        /** 统一跑一批插件，失败只记录不抛出 */
        const runBatch = async (list: BatchItem[]) => {
          const settled = await Promise.allSettled(
            list.map(async ({ plugin, settings }) => {
              const min = plugin.minLength ?? 1;
              if (needle.length < min) return [] as SearchResult[];
              return withTimeout(
                plugin.search(needle, { ...baseCtx, settings }),
                PLUGIN_TIMEOUT_MS,
                `插件「${plugin.title}」超时（>${PLUGIN_TIMEOUT_MS}ms）`,
              );
            }),
          );
          const groups: PluginResultGroup[] = [];
          const fails: SearchOutcome["failures"] = [];
          settled.forEach((r, i) => {
            const plugin = list[i].plugin;
            if (r.status === "fulfilled") {
              if (r.value.length > 0) {
                groups.push({
                  pluginId: plugin.id,
                  pluginTitle: plugin.title,
                  results: r.value,
                  render: plugin.render,
                  activate: plugin.activate,
                });
              }
            } else {
              fails.push({
                pluginId: plugin.id,
                error:
                  r.reason instanceof Error
                    ? r.reason.message
                    : String(r.reason),
              });
            }
          });
          return { groups, fails };
        };

        // 1) 内置插件先出结果：无 import 开销，用户几乎立刻能看到
        const fromBuiltin = await runBatch(
          builtin.map((plugin) => ({ plugin, settings: {} })),
        );
        if (ctrl.signal.aborted) return;
        setGroups(fromBuiltin.groups);
        setFailures(fromBuiltin.fails);

        // 2) 外部插件再补：需要 import + 可能超时，慢一步到达
        if (metas.length === 0) return;
        let loaded: Array<{ meta: PluginDto; plugin: SearchPlugin }> = [];
        try {
          // loader 内部对每个插件做失败隔离，不会抛到这里
          loaded = await loadSearchPlugins(metas);
        } catch {
          loaded = [];
        }
        if (ctrl.signal.aborted) return;

        const fromExternal = await runBatch(
          loaded.map((x) => ({
            plugin: x.plugin,
            settings: (x.meta.settings ?? {}) as Record<string, unknown>,
          })),
        );
        if (ctrl.signal.aborted) return;

        setGroups([...fromBuiltin.groups, ...fromExternal.groups]);
        setFailures([...fromBuiltin.fails, ...fromExternal.fails]);
      })();
    }, EXTERNAL_DEBOUNCE_MS);

    return () => {
      clearTimeout(timer);
      ctrl.abort();
    };
    // plugins 通过 pluginKey 参与依赖，避免对象引用抖动
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, pluginKey]);

  return { apps, groups, failures };
}
