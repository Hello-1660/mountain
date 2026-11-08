/**
 * 内置插件：计算器 / 温度换算 / 金额格式化。
 *
 * 这是「搜索即命令」的第一个样板：
 * - 结果携带 `custom` 动作（payload 是要复制的文本）
 * - 插件自己实现 `activate` 消费这个动作（写剪贴板）
 * 宿主完全不认识"计算器"这个东西 —— 它只负责渲染分区、把点击转给插件。
 */

import { registerBuiltinSearch } from "../registry";
import type { SearchPlugin, SearchResult } from "../types";
import { parseQuery, type CalcHit } from "./calc/expr";

function subtitleFor(hit: CalcHit): string {
  switch (hit.kind) {
    case "expr":
      return "点击复制结果";
    case "temp":
      return `点击复制 ${hit.copy}`;
    case "money":
      // 明确写出边界，避免用户以为这是汇率换算
      return "金额格式化（不做汇率换算）· 点击复制";
    default:
      return "";
  }
}

export const calculatorPlugin: SearchPlugin = {
  id: "builtin.calculator",
  title: "计算器",
  // `=` + 至少一个字符；温度/金额需要数字 + 单位
  minLength: 2,

  async search(query): Promise<SearchResult[]> {
    const hit = parseQuery(query);
    if (!hit) return [];
    return [
      {
        id: `calc:${hit.kind}:${hit.text}`,
        title: hit.display,
        subtitle: subtitleFor(hit),
        kind: "calc",
        action: { type: "custom", id: "copy", payload: hit.copy },
      },
    ];
  },

  async activate(result) {
    const action = result.action;
    if (action?.type !== "custom" || action.id !== "copy") return;
    const text =
      typeof action.payload === "string" ? action.payload : result.title;
    try {
      await navigator.clipboard.writeText(text);
    } catch {
      // 剪贴板不可用（权限/非安全上下文）时静默失败，结果本身仍然可见
    }
  },
};

export function register(): void {
  registerBuiltinSearch(calculatorPlugin);
}
