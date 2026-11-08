/**
 * 内置插件：应用搜索。
 *
 * 这是把原先写死在 `useLibraryDerived.filtered` 里的匹配逻辑**下沉为插件**的结果。
 * 匹配规则与迁移前逐条一致，顺序也一致（保持域内既有排序，不重排）：
 *
 *   名称 包含 | 别名 包含 | 完整路径 包含   —— 三者任一命中
 *
 * 之所以作为插件而不是留在宿主里：内置与第三方走同一条路径，
 * 后续要给「应用搜索」加权重、拼音、模糊匹配时不必改宿主。
 */

import type { ScannedApp } from "../../types";
import { registerBuiltinSearch } from "../registry";
import type { SearchPlugin, SearchResult } from "../types";

/** 别名（小写路径 → 别名）；host 已做小写化，这里再兜一次底 */
function aliasOf(aliases: Record<string, string>, path: string): string {
  return aliases[path.trim().toLowerCase()] ?? "";
}

export function matchesApp(
  app: ScannedApp,
  needle: string,
  aliases: Record<string, string>,
): boolean {
  if (!needle) return true;
  const alias = aliasOf(aliases, app.path);
  return (
    app.name.toLowerCase().includes(needle) ||
    alias.toLowerCase().includes(needle) ||
    app.path.toLowerCase().includes(needle)
  );
}

export const appSearchPlugin: SearchPlugin = {
  id: "builtin.app-search",
  title: "应用",
  minLength: 1,

  async search(query, ctx) {
    const needle = query.trim().toLowerCase();
    if (!needle) return [];

    const results: SearchResult[] = [];
    for (const app of ctx.host.apps) {
      if (!matchesApp(app, needle, ctx.host.aliases)) continue;
      const alias = aliasOf(ctx.host.aliases, app.path);
      results.push({
        id: `app:${app.path}`,
        title: alias || app.name,
        subtitle: app.path,
        iconPath: app.iconPath,
        kind: "app",
        action: {
          type: "launch",
          path: app.path,
          ...(app.shortcut ? { shortcut: app.shortcut } : {}),
          ...(app.workingDirectory
            ? { workingDirectory: app.workingDirectory }
            : {}),
        },
      });
      if (results.length >= ctx.limit) break;
      if (ctx.signal.aborted) break;
    }
    return results;
  },
};

/** 注册到内置注册表（由 `builtin/index.ts` 统一调用） */
export function register(): void {
  registerBuiltinSearch(appSearchPlugin);
}
