#!/usr/bin/env python3
"""Mountain 节点台账维护工具（stdlib only）。

节点台账 = .workbuddy/memory/PROGRESS.md，是项目进度的唯一权威清单。
本脚本保证表格格式一致，避免手工编辑把格式写坏。

用法：
  python node.py list [--status pending|in_progress|done|blocked]
  python node.py next                      # 下一个可开工的节点（依赖已全部完成）
  python node.py show W1-1
  python node.py add  --id W1-5 --title "..." [--deps W1-1,W1-2] [--ac "..."] [--status pending]
  python node.py set  W1-5 --status in_progress [--note "..."]
  python node.py done W1-5 [--commit abc1234] [--force]
  python node.py block W1-5 --reason "..."
"""

import argparse
import re
import sys
from datetime import date
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
LEDGER = ROOT / ".workbuddy" / "memory" / "PROGRESS.md"

COLUMNS = ["ID", "标题", "状态", "依赖", "验收口径", "完成于", "commit", "备注"]
VALID_STATUS = ("pending", "in_progress", "done", "blocked", "dropped")

HEADER_LINE = "| " + " | ".join(COLUMNS) + " |"
SEP_LINE = "| " + " | ".join("---" for _ in COLUMNS) + " |"

ROW_RE = re.compile(r"^\|(.+)\|\s*$")


def read():
    """返回 (preamble_lines, rows)；rows 为 list[list[str]]，长度恒为 8。"""
    if not LEDGER.exists():
        return [], []
    lines = LEDGER.read_text(encoding="utf-8").splitlines()
    preamble, rows = [], []
    for ln in lines:
        m = ROW_RE.match(ln.strip())
        if not m:
            preamble.append(ln)
            continue
        cells = [c.strip() for c in m.group(1).split("|")]
        if len(cells) != len(COLUMNS):
            preamble.append(ln)
            continue
        if cells[0] in ("ID",) or set(cells[0]) <= set("-"):
            continue  # 表头/分隔行由 write() 重新生成
        rows.append(cells)
    return preamble, rows


def write(preamble, rows):
    while preamble and not preamble[-1].strip():
        preamble.pop()
    out = list(preamble)
    out.append("")
    out.append(HEADER_LINE)
    out.append(SEP_LINE)
    out.extend("| " + " | ".join(r) + " |" for r in rows)
    LEDGER.parent.mkdir(parents=True, exist_ok=True)
    LEDGER.write_text("\n".join(out) + "\n", encoding="utf-8")


def by_id(rows):
    return {r[0]: r for r in rows}


def deps_of(row):
    raw = row[3].strip()
    if raw in ("", "-"):
        return []
    return [d.strip() for d in raw.split(",") if d.strip() and d.strip() != "-"]


def unresolved_deps(row, index):
    missing = []
    for d in deps_of(row):
        dep = index.get(d)
        if dep is None or dep[2] != "done":
            missing.append(d)
    return missing


def cmd_list(args):
    _, rows = read()
    if args.status:
        rows = [r for r in rows if r[2] == args.status]
    if not rows:
        print("（无节点）")
        return
    for r in rows:
        flag = "✓" if r[2] == "done" else "!"
        print(f"{flag} {r[0]:<8} {r[2]:<11} {r[1]}")
    print(f"\n共 {len(rows)} 个节点")


def cmd_next(args):
    _, rows = read()
    index = by_id(rows)
    for r in rows:
        if r[2] in ("done", "blocked"):
            continue
        if r[2] == "in_progress":
            print(f"继续未完成的节点：{r[0]}  {r[1]}")
            print(f"  验收口径：{r[4] or '（未填写）'}")
            return
    for r in rows:
        if r[2] != "pending":
            continue
        missing = unresolved_deps(r, index)
        if missing:
            continue
        print(f"下一个可开工：{r[0]}  {r[1]}")
        print(f"  依赖：{', '.join(deps_of(r)) or '无'}")
        print(f"  验收口径：{r[4] or '（未填写）'}")
        return
    print("没有可开工的节点：全部完成，或剩余节点都被依赖/阻塞卡住。")


def cmd_show(args):
    _, rows = read()
    index = by_id(rows)
    r = index.get(args.id)
    if not r:
        sys.exit(f"找不到节点 {args.id}")
    print(f"ID      : {r[0]}")
    print(f"标题    : {r[1]}")
    print(f"状态    : {r[2]}")
    print(f"依赖    : {', '.join(deps_of(r)) or '无'}"
          f"  （未满足：{', '.join(unresolved_deps(r, index)) or '无'}）")
    print(f"验收口径: {r[4] or '（未填写）'}")
    print(f"完成于  : {r[5] or '-'}")
    print(f"commit  : {r[6] or '-'}")
    print(f"备注    : {r[7] or '-'}")


def cmd_add(args):
    preamble, rows = read()
    if any(r[0] == args.id for r in rows):
        sys.exit(f"节点 {args.id} 已存在，如需修改请用 set")
    rows.append([
        args.id,
        args.title,
        args.status,
        args.deps or "-",
        args.ac or "（待补充）",
        "-",
        "-",
        args.note or "-",
    ])
    write(preamble, rows)
    print(f"已新增节点 {args.id}：{args.title}")


def cmd_set(args):
    preamble, rows = read()
    index = by_id(rows)
    r = index.get(args.id)
    if not r:
        sys.exit(f"找不到节点 {args.id}")
    if args.status:
        if args.status not in VALID_STATUS:
            sys.exit(f"非法状态 {args.status}，可选：{', '.join(VALID_STATUS)}")
        r[2] = args.status
    if args.deps is not None:
        r[3] = args.deps or "-"
    if args.ac is not None:
        r[4] = args.ac or "（待补充）"
    if args.commit is not None:
        r[6] = args.commit or "-"
    if args.note is not None:
        r[7] = args.note or "-"
    write(preamble, rows)
    print(f"已更新 {args.id}：状态={r[2]}")


def cmd_done(args):
    preamble, rows = read()
    index = by_id(rows)
    r = index.get(args.id)
    if not r:
        sys.exit(f"找不到节点 {args.id}")
    missing = unresolved_deps(r, index)
    if missing and not args.force:
        sys.exit(f"依赖未完成：{', '.join(missing)}。确认无误可加 --force。")
    r[2] = "done"
    r[5] = date.today().isoformat()
    if args.commit:
        r[6] = args.commit
    if args.note:
        r[7] = args.note
    write(preamble, rows)
    print(f"已标记完成 {args.id}（{r[5]}）")


def cmd_drop(args):
    preamble, rows = read()
    index = by_id(rows)
    r = index.get(args.id)
    if not r:
        sys.exit(f"找不到节点 {args.id}")
    r[2] = "dropped"
    r[7] = f"已取消：{args.reason}"
    write(preamble, rows)
    print(f"已取消 {args.id}：{args.reason}")


def cmd_block(args):
    preamble, rows = read()
    index = by_id(rows)
    r = index.get(args.id)
    if not r:
        sys.exit(f"找不到节点 {args.id}")
    r[2] = "blocked"
    r[7] = args.reason
    write(preamble, rows)
    print(f"已阻塞 {args.id}：{args.reason}")


def main():
    p = argparse.ArgumentParser(description="Mountain 节点台账")
    sub = p.add_subparsers(dest="cmd", required=True)

    s = sub.add_parser("list", help="列出节点")
    s.add_argument("--status", choices=VALID_STATUS)
    s.set_defaults(func=cmd_list)

    s = sub.add_parser("next", help="下一个可开工节点")
    s.set_defaults(func=cmd_next)

    s = sub.add_parser("show", help="查看单个节点")
    s.add_argument("id")
    s.set_defaults(func=cmd_show)

    s = sub.add_parser("add", help="新增节点")
    s.add_argument("--id", required=True)
    s.add_argument("--title", required=True)
    s.add_argument("--deps", default=None, help="逗号分隔，如 W1-1,W1-2")
    s.add_argument("--ac", default=None, help="验收口径")
    s.add_argument("--status", default="pending", choices=VALID_STATUS)
    s.add_argument("--note", default=None)
    s.set_defaults(func=cmd_add)

    s = sub.add_parser("set", help="修改节点字段")
    s.add_argument("id")
    s.add_argument("--status", choices=VALID_STATUS)
    s.add_argument("--deps")
    s.add_argument("--ac")
    s.add_argument("--commit")
    s.add_argument("--note")
    s.set_defaults(func=cmd_set)

    s = sub.add_parser("done", help="标记完成（校验依赖）")
    s.add_argument("id")
    s.add_argument("--commit")
    s.add_argument("--note")
    s.add_argument("--force", action="store_true")
    s.set_defaults(func=cmd_done)

    s = sub.add_parser("drop", help="取消节点（不做）")
    s.add_argument("id")
    s.add_argument("--reason", required=True)
    s.set_defaults(func=cmd_drop)

    s = sub.add_parser("block", help="标记阻塞")
    s.add_argument("id")
    s.add_argument("--reason", required=True)
    s.set_defaults(func=cmd_block)

    args = p.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
