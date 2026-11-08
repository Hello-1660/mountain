/**
 * 最短的外部 L1 插件示例。
 *
 * 宿主约定：模块需导出一个 `search`（可选 `skin`）对象，形状见
 * src/plugins/types.ts 的 SearchPlugin。这里连打包都不需要，纯 ESM。
 *
 * 输入 `note 买菜` → 产出一条「买菜」的便签结果，点击复制。
 * 用前缀触发是刻意的：避免这个示例插件污染所有搜索。
 */

export const search = {
  id: "com.example.mountain.web-note",
  title: "便签示例",
  minLength: 4,

  async search(query, ctx) {
    const text = query.trim();
    // 设置由宿主按 manifest.settings 合并默认值后注入 ctx，
    // 插件本身不需要（也不应该）自己调 IPC。
    const settings = ctx?.settings ?? {};
    const rawPrefix = typeof settings.prefix === "string" ? settings.prefix : "note";
    const prefix = rawPrefix.trim() || "note";
    const escaped = prefix.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    const re = new RegExp(`^${escaped}\\s+`, "i");
    if (!re.test(text)) return [];
    const body = text.replace(re, "").trim();
    if (!body) return [];
    const showHint = settings.showHint !== false;
    return [
      {
        id: `note:${body}`,
        title: body,
        subtitle: showHint ? `来自 ${prefix} 插件 · 点击复制` : "点击复制",
        kind: "note",
      },
    ];
  },

  /** 结果没有 action，点击由插件自己的 activate 处理 */
  async activate(result) {
    try {
      await navigator.clipboard.writeText(result.title);
    } catch {
      /* 剪贴板不可用时静默 */
    }
  },
};
