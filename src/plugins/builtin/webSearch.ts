/**
 * 内置插件：网页搜索与 URL 直达。
 *
 * 三种入口，全部走 `openUrl` 动作（宿主用 opener 插件打开，不经过 shell）：
 * - `g <关键词>` / `google <关键词>`  → Google
 * - `bd <关键词>` / `baidu <关键词>`  → 百度
 * - `bing <关键词>`                   → Bing
 * - 裸域名 / http(s) 链接             → 直接打开
 *
 * 前缀式触发（而不是"猜"）是有意的：启动台的搜索框主要用来找应用，
 * 随便输入就被当成搜索会打断原有习惯。
 */

import { registerBuiltinSearch } from "../registry";
import type { SearchPlugin, SearchResult } from "../types";

type Engine = {
  /** 触发前缀 */
  keys: string[];
  name: string;
  /** 关键词占位符 */
  url: (q: string) => string;
};

const ENGINES: Engine[] = [
  {
    keys: ["g", "google"],
    name: "Google",
    url: (q) => `https://www.google.com/search?q=${encodeURIComponent(q)}`,
  },
  {
    keys: ["bd", "baidu"],
    name: "百度",
    url: (q) => `https://www.baidu.com/s?wd=${encodeURIComponent(q)}`,
  },
  {
    keys: ["bing"],
    name: "Bing",
    url: (q) => `https://www.bing.com/search?q=${encodeURIComponent(q)}`,
  },
];

/** 常见顶级域；只认这些是为了避免把 `主入口.main` 之类误判成网址 */
const TLDS = [
  "com", "cn", "net", "org", "io", "dev", "app", "co", "me", "tv", "xyz",
  "info", "top", "site", "ai", "edu", "gov", "cc", "fun", "pro",
];

const HOST_RE = /^(?:https?:\/\/)?((?:[\w-]+\.)+([a-z]{2,}))(\/[^\s]*)?$/i;

/** 把裸域名补全为 https 链接；不像网址则返回 null */
export function asUrl(input: string): string | null {
  const text = input.trim();
  if (!text || /\s/.test(text)) return null;

  if (/^https?:\/\//i.test(text)) {
    const m = HOST_RE.exec(text);
    return m && TLDS.includes(m[2].toLowerCase()) ? text : null;
  }
  const m = HOST_RE.exec(text);
  if (!m) return null;
  if (!TLDS.includes(m[2].toLowerCase())) return null;
  // 必须真的像域名：至少一个点 + 主机名长度 >= 3
  if (m[1].length < 3) return null;
  return `https://${m[1]}${m[3] ?? ""}`;
}

/** 解析前缀式网页搜索；不是该语法返回 null */
export function parseWebQuery(
  input: string,
): { engine: Engine; keywords: string } | null {
  const text = input.trim();
  const space = text.search(/\s/);
  if (space <= 0) return null;
  const head = text.slice(0, space).toLowerCase();
  const keywords = text.slice(space + 1).trim();
  if (!keywords) return null;
  const engine = ENGINES.find((e) => e.keys.includes(head));
  return engine ? { engine, keywords } : null;
}

export const webSearchPlugin: SearchPlugin = {
  id: "builtin.web-search",
  title: "网页",
  minLength: 3,

  async search(query): Promise<SearchResult[]> {
    const web = parseWebQuery(query);
    if (web) {
      return [
        {
          id: `web:${web.engine.name}:${web.keywords}`,
          title: `用 ${web.engine.name} 搜索「${web.keywords}」`,
          subtitle: web.engine.url(web.keywords),
          kind: "web",
          action: { type: "openUrl", url: web.engine.url(web.keywords) },
        },
      ];
    }

    const url = asUrl(query);
    if (url) {
      return [
        {
          id: `web:open:${url}`,
          title: `打开 ${url}`,
          subtitle: "在默认浏览器中打开",
          kind: "web",
          action: { type: "openUrl", url },
        },
      ];
    }

    return [];
  },
};

export function register(): void {
  registerBuiltinSearch(webSearchPlugin);
}
