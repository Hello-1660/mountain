/**
 * 计算器的纯逻辑（无 React、无副作用，便于单独验证）。
 *
 * 三条语法，刻意写死而不做"猜到像数学就接管"：
 * - `= <表达式>`      → 求值；`=` 前缀是明确意图，避免劫持正常搜索
 * - `<数字><c|f>`     → 温度换算（确定性换算，双向）
 * - `<数字><币种>`    → 金额格式化（**只格式化，不做汇率换算**）
 *
 * 为什么不做汇率：汇率需要联网或内置会过期的静态表，两者都会让结果不可信。
 * 与其给出一个看着像真的错数字，不如明确只做格式化。
 */

export type CalcHit =
  | { kind: "expr"; text: string; value: number; display: string; copy: string }
  | {
      kind: "temp";
      text: string;
      c: number;
      f: number;
      display: string;
      copy: string;
    }
  | {
      kind: "money";
      text: string;
      amount: number;
      currency: string;
      display: string;
      copy: string;
    };

/* ---------------- 表达式求值 ---------------- */

class Parser {
  private i = 0;
  private readonly src: string;

  // 不用「参数属性」写法（`constructor(private src: string)`）：
  // 那是代码生成而非纯类型擦除，Node 的 strip-only 模式与部分工具链不支持
  constructor(src: string) {
    this.src = src;
  }

  parse(): number {
    const v = this.expr();
    this.ws();
    if (this.i < this.src.length) throw new Error("多余的字符");
    return v;
  }

  private ws(): void {
    while (this.i < this.src.length && /\s/.test(this.src[this.i])) this.i++;
  }

  private peek(): string {
    this.ws();
    return this.src[this.i] ?? "";
  }

  private expr(): number {
    let v = this.term();
    for (;;) {
      const c = this.peek();
      if (c === "+") {
        this.i++;
        v += this.term();
      } else if (c === "-") {
        this.i++;
        v -= this.term();
      } else {
        return v;
      }
    }
  }

  private term(): number {
    let v = this.factor();
    for (;;) {
      const c = this.peek();
      if (c === "*") {
        this.i++;
        v *= this.factor();
      } else if (c === "/") {
        this.i++;
        const d = this.factor();
        if (d === 0) throw new Error("除数为 0");
        v /= d;
      } else if (c === "%") {
        this.i++;
        const d = this.factor();
        if (d === 0) throw new Error("除数为 0");
        v %= d;
      } else {
        return v;
      }
    }
  }

  private factor(): number {
    this.ws();
    if (this.src[this.i] === "-") {
      this.i++;
      return -this.factor();
    }
    if (this.src[this.i] === "+") {
      this.i++;
      return this.factor();
    }
    if (this.src[this.i] === "(") {
      this.i++;
      const v = this.expr();
      this.ws();
      if (this.src[this.i] !== ")") throw new Error("缺少右括号");
      this.i++;
      return v;
    }
    return this.number();
  }

  private number(): number {
    this.ws();
    const start = this.i;
    while (this.i < this.src.length && /[0-9._]/.test(this.src[this.i])) this.i++;
    // 科学计数法：1e3 / 2.5E-2
    if (this.src[this.i] === "e" || this.src[this.i] === "E") {
      const save = this.i;
      this.i++;
      if (this.src[this.i] === "+" || this.src[this.i] === "-") this.i++;
      const digits = this.i;
      while (this.i < this.src.length && /[0-9]/.test(this.src[this.i])) this.i++;
      if (this.i === digits) this.i = save; // 不是指数，回退
    }
    const raw = this.src.slice(start, this.i);
    if (!raw) throw new Error("缺少数字");
    const v = Number(raw.replace(/_/g, ""));
    if (!Number.isFinite(v)) throw new Error("非法数字");
    return v;
  }
}

/** 求值失败返回 null（不抛异常，调用方无需 try） */
export function evaluateExpression(src: string): number | null {
  const text = src.trim();
  if (!text) return null;
  try {
    const v = new Parser(text).parse();
    return Number.isFinite(v) ? v : null;
  } catch {
    return null;
  }
}

/* ---------------- 单位与金额 ---------------- */

const CURRENCY_SYMBOL: Record<string, string> = {
  usd: "$",
  eur: "€",
  cny: "¥",
  rmb: "¥",
  jpy: "¥",
  gbp: "£",
  hkd: "HK$",
};

/** 去掉浮点噪声：不使用指数表示，最多 10 位小数 */
export function formatNumber(v: number): string {
  if (!Number.isFinite(v)) return "—";
  if (Number.isInteger(v)) return String(v);
  const s = v.toFixed(10).replace(/0+$/, "").replace(/\.$/, "");
  return s;
}

const TEMP_RE = /^(-?\d+(?:\.\d+)?)\s*(?:°\s*)?([cf])$/i;
const MONEY_RE = /^(-?\d+(?:\.\d+)?)\s*(usd|eur|cny|rmb|jpy|gbp|hkd)$/i;

/**
 * 解析一条查询；不是计算类查询返回 null。
 * 纯函数：同样的输入永远得到同样的输出，便于直接断言。
 */
export function parseQuery(query: string): CalcHit | null {
  const raw = query.trim();

  // 1) `= 表达式`
  if (raw.startsWith("=")) {
    const body = raw.slice(1).trim();
    if (!body) return null;
    const value = evaluateExpression(body);
    if (value === null) return null;
    return {
      kind: "expr",
      text: body,
      value,
      display: `${body} = ${formatNumber(value)}`,
      copy: formatNumber(value),
    };
  }

  // 2) 温度：37C / 98.6f / -5°C
  const t = TEMP_RE.exec(raw);
  if (t) {
    const n = Number(t[1]);
    const unit = t[2].toLowerCase();
    const c = unit === "c" ? n : ((n - 32) * 5) / 9;
    const f = unit === "c" ? (n * 9) / 5 + 32 : n;
    return {
      kind: "temp",
      text: raw,
      c,
      f,
      display: `${formatNumber(c)}°C = ${formatNumber(f)}°F`,
      // 复制「与输入不同的那个单位」，符合直觉：输 37C 复制 98.6°F
      copy: unit === "c" ? `${formatNumber(f)}°F` : `${formatNumber(c)}°C`,
    };
  }

  // 3) 金额：100USD（只格式化，不换算）
  const m = MONEY_RE.exec(raw);
  if (m) {
    const amount = Number(m[1]);
    const currency = m[2].toUpperCase();
    const symbol = CURRENCY_SYMBOL[m[2].toLowerCase()] ?? "";
    return {
      kind: "money",
      text: raw,
      amount,
      currency,
      display: `${symbol}${amount.toFixed(2)} ${currency}`,
      copy: `${symbol}${amount.toFixed(2)}`,
    };
  }

  return null;
}
