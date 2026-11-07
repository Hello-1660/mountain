# 节点操作规程

## 台账位置

**唯一权威清单**：`.workbuddy/memory/PROGRESS.md`
**维护脚本**：`.workbuddy/skills/mountain-dev/scripts/node.py`（stdlib only，无依赖）

节点 ID：`W{n}-{seq}`（架构改造）/ `PL-{seq}`（插件实现）。
状态：`pending` / `in_progress` / `done` / `blocked`。
列顺序固定 8 列：ID · 标题 · 状态 · 依赖 · 验收口径 · 完成于 · commit · 备注。

## 命令速查

```bash
python .workbuddy/skills/mountain-dev/scripts/node.py list [--status pending]
python .workbuddy/skills/mountain-dev/scripts/node.py next      # 下一个可开工的节点
python .workbuddy/skills/mountain-dev/scripts/node.py show W1-1
python .workbuddy/skills/mountain-dev/scripts/node.py add  --id W1-5 --title "..." [--deps W1-1] [--ac "..."]
python .workbuddy/skills/mountain-dev/scripts/node.py set  W1-5 --status in_progress [--note "..."]
python .workbuddy/skills/mountain-dev/scripts/node.py done W1-5 [--commit abc1234] [--force]
python .workbuddy/skills/mountain-dev/scripts/node.py block W1-5 --reason "..."
```

`next` 的选取规则：先找 `in_progress`（优先续做），否则找第一个**依赖全部 done** 的 `pending`。

## 一、怎样读取节点

1. **开工前必读**：`node.py next` 确定本轮要做的节点；`node.py show <ID>` 看清验收口径
2. 需要全局视图时用 `node.py list`
3. 节点背后的设计细节查 `PLUGIN-ARCHITECTURE.md`；历史决策查 `.workbuddy/memory/YYYY-MM-DD.md`
4. 不要凭记忆判断进度 —— 台账是唯一事实来源

## 二、何时新建节点

**必须新建**的情形：

- 拆分 Wave 时，把每个 Wave 拆成可独立验收的子节点（已在台账中完成）
- 实施中发现计划外的工作项（如"需要新增一个 IPC 命令"）
- 需求变更引入新能力
- 发现技术债或风险，需要登记跟踪
- 评审中提出的改进项
- 测试/验证 uncovered 的边界，需要补做

**不要新建**的情形：

- 只是某个节点内部的一个小步骤 —— 写进该节点的备注或当日日志即可
- 已在其他节点验收口径里覆盖的内容

新建时必须同时给出**验收口径**（`--ac`），没有验收口径的节点不允许进入 `in_progress`。

## 三、何时补充节点

- **验收口径缺失或含糊**：开工前先补 `--ac`，再动手
- **发现新的依赖**：`set <ID> --deps ...`
- **范围变化**：拆分出子节点，原节点保留为父目标
- **拿到新信息**（性能数字、平台限制）：补 `--note`

补充不改变状态；状态变更是独立动作。

## 四、何时标记完成

**严格规则：验证证据齐备才能标 `done`。**

必须先跑通本轮改动涉及的验证项（见下节清单），并在当日日志里记录证据输出，然后：

```bash
python .workbuddy/skills/mountain-dev/scripts/node.py done W1-1 --commit <sha>
```

- 脚本会校验**依赖是否全部 done**，未满足则拒绝（确有必要才加 `--force`）
- 若只完成一部分、或有无法验证的项 → **保持 `in_progress`**，不要标 done
- 若被外部因素卡住（等用户信息、等依赖库）→ `node.py block <ID> --reason "..."`

**禁止**：为了"看起来进度好"而提前标 done；把未验证项藏起来。

## 五、验证清单（标 done 前逐项打勾）

| # | 验证项 | 命令 |
|---|---|---|
| 1 | Rust 编译 | `cd src-tauri && cargo check --message-format short` |
| 2 | Rust 单测 | `cd src-tauri && cargo test --lib` |
| 3 | 前端类型 | `npx tsc --noEmit` |
| 4 | 前端构建 | `npm run build` |
| 5 | 启动基线 | `npm run tauri dev` → 8 秒后控制台读 `[startup] ── 启动耗时基线 ──` 表 |
| 6 | 行为回归 | 对照该节点验收口径（如"搜索结果 100% 一致"） |

第 1~4 项在交付前必须全绿；第 5~6 项若本轮无法执行（如未启动桌面端），
必须在回复的「已知限制」里显式声明。

## 六、收工流程

1. 更新节点状态（`done` / `blocked` / 保持 `in_progress`）
2. 追加当日日志 `.workbuddy/memory/YYYY-MM-DD.md`（做了什么、关键决策、坑、验证结果）
3. 若形成了长期约定，同步 `.workbuddy/memory/MEMORY.md`
4. 每个 Wave 单独一个 commit，便于回滚
5. 向用户汇报时按「变更摘要 / 验证证据 / 已知限制 / 下一步」组织
