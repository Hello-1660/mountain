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

  async search(query) {
    const text = query.trim();
    if (!/^note\s+/i.test(text)) return [];
    const body = text.replace(/^note\s+/i, "").trim();
    if (!body) return [];
    return [
      {
        id: `note:${body}`,
        title: body,
        subtitle: "来自外部 L1 插件 · 点击复制",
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
