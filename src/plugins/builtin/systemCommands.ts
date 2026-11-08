/**
 * 内置插件：系统命令。
 *
 * 只做**精确匹配**（输入"关机"就是关机），不做包含匹配 ——
 * "关机"这种词一旦参与模糊匹配，搜索别的东西时很容易误触，后果不可逆。
 *
 * 破坏性动作（关机 / 重启 / 清空回收站）走二次确认：复用库窗口既有的
 * 模态样式，由插件自己渲染，不依赖宿主提供确认 UI。
 */

import { systemAction } from "../../lib/api";
import { registerBuiltinSearch } from "../registry";
import type { SearchPlugin, SearchResult } from "../types";

interface CommandSpec {
  id: string;
  title: string;
  /** 后端 system_action 的动作名 */
  kind: string;
  /** 精确触发的词 */
  alias: string[];
  hint: string;
  danger?: boolean;
}

const COMMANDS: CommandSpec[] = [
  { id: "lock", title: "锁屏", kind: "lock", alias: ["锁屏", "锁定"], hint: "锁定当前会话" },
  { id: "sleep", title: "睡眠", kind: "sleep", alias: ["睡眠", "休眠"], hint: "进入睡眠状态" },
  {
    id: "empty-trash",
    title: "清空回收站",
    kind: "empty-trash",
    alias: ["清空回收站"],
    hint: "永久删除回收站中的内容",
    danger: true,
  },
  { id: "shutdown", title: "关机", kind: "shutdown", alias: ["关机"], hint: "立即关机", danger: true },
  { id: "restart", title: "重启", kind: "restart", alias: ["重启"], hint: "立即重启", danger: true },
];

/** 二次确认弹层；确认后执行 */
function confirmThen(title: string, body: string, onOk: () => void): void {
  document.querySelectorAll("[data-sysconfirm]").forEach((n) => n.remove());

  const mask = document.createElement("div");
  mask.className = "lib-modal-mask";
  mask.setAttribute("data-sysconfirm", "");
  // 关键样式内联：插件挂在 document.body 上，不假设宿主 CSS 的层级一定生效
  Object.assign(mask.style, {
    position: "fixed",
    inset: "0",
    zIndex: "2147483000",
    display: "grid",
    placeItems: "center",
    background: "rgba(4, 6, 12, 0.62)",
  });

  const box = document.createElement("div");
  box.className = "lib-modal";
  box.setAttribute("role", "dialog");
  Object.assign(box.style, {
    minWidth: "320px",
    maxWidth: "min(520px, 86vw)",
    padding: "20px 22px",
    borderRadius: "18px",
    background: "rgba(24, 28, 39, 0.98)",
    border: "1px solid rgba(255,255,255,0.12)",
    boxShadow: "0 24px 60px rgba(0,0,0,0.55)",
    color: "#f5f7fc",
  });

  const h = document.createElement("h3");
  h.className = "lib-modal-title";
  h.textContent = title;

  const p = document.createElement("p");
  p.className = "lib-modal-body";
  p.textContent = body;

  const actions = document.createElement("div");
  actions.className = "lib-modal-actions";

  const cancel = document.createElement("button");
  cancel.type = "button";
  cancel.className = "btn btn--secondary";
  cancel.textContent = "取消";

  const ok = document.createElement("button");
  ok.type = "button";
  ok.className = "btn btn--primary";
  ok.textContent = "确认执行";

  const close = () => {
    mask.remove();
    document.removeEventListener("keydown", onKey);
  };
  function onKey(e: KeyboardEvent) {
    if (e.key === "Escape") close();
  }

  cancel.addEventListener("click", close);
  ok.addEventListener("click", () => {
    close();
    onOk();
  });
  mask.addEventListener("click", close);
  box.addEventListener("click", (e) => e.stopPropagation());
  document.addEventListener("keydown", onKey);

  actions.append(cancel, ok);
  box.append(h, p, actions);
  mask.append(box);
  document.body.appendChild(mask);
}

export const systemCommandsPlugin: SearchPlugin = {
  id: "builtin.system-commands",
  title: "系统",
  minLength: 2,

  async search(query): Promise<SearchResult[]> {
    const q = query.trim();
    const hit = COMMANDS.find((c) => c.alias.includes(q));
    if (!hit) return [];
    return [
      {
        id: `sys:${hit.id}`,
        title: hit.title,
        subtitle: `${hit.hint}${hit.danger ? " · 需二次确认" : ""}`,
        kind: "system",
      },
    ];
  },

  async activate(result) {
    const id = result.id.replace(/^sys:/, "");
    const cmd = COMMANDS.find((c) => c.id === id);
    if (!cmd) return;

    const exec = () => {
      void systemAction(cmd.kind).catch((e: unknown) => {
        console.warn(`[system] ${cmd.title} 执行失败：`, String(e));
      });
    };

    if (cmd.danger) {
      confirmThen(`确认${cmd.title}？`, `${cmd.hint}。此操作不可撤销。`, exec);
      return;
    }
    exec();
  },
};

export function register(): void {
  registerBuiltinSearch(systemCommandsPlugin);
}
