/**
 * 设置面板里的插件管理。
 *
 * 覆盖增删改查：
 * - 查：usePlugins() 拉列表（含自定义设置的 schema 与当前值）
 * - 增： installPluginFromFolder() 选目录安装
 * - 改： 启停 + 按 manifest.settings 渲染的表单（setPluginSettings）
 * - 删： 二次确认后 uninstallPlugin()；内置插件可一键恢复
 *
 * 所有写操作都由后端 emit `plugins-changed`，usePlugins 会自动刷新，
 * 这里再补一次 refresh() 只是防御（万一事件丢失）。
 */

import { useEffect, useState } from "react";

import {
  installPluginFromFolder,
  reloadPlugins,
  restoreBuiltinPlugins,
  setPluginEnabled,
  setPluginSettings,
  uninstallPlugin,
} from "../../../lib/api";
import { usePlugins } from "../../../plugins/usePlugins";
import type { PluginDto } from "../../../types";

const KIND_LABEL: Record<string, string> = {
  skin: "皮肤",
  search: "搜索",
  scan: "扫描",
};

type Draft = Record<string, unknown>;

/** 按 manifest.settings 渲染的自定义设置表单 */
function SettingsForm({
  plugin,
  busy,
  onSave,
}: {
  plugin: PluginDto;
  busy: boolean;
  onSave: (values: Draft) => void;
}) {
  const [draft, setDraft] = useState<Draft>(plugin.settings ?? {});

  useEffect(() => {
    setDraft(plugin.settings ?? {});
  }, [plugin.id, plugin.settings]);

  const put = (key: string, value: unknown) =>
    setDraft((d) => ({ ...d, [key]: value }));

  return (
    <div className="lib-plugin-settings">
      {plugin.settingsSchema.map((spec) => {
        const value = draft[spec.key];
        return (
          <div className="lib-plugin-field" key={spec.key}>
            <label className="lib-plugin-label" htmlFor={`ps-${plugin.id}-${spec.key}`}>
              {spec.label}
              {spec.description && (
                <span className="lib-plugin-hint">{spec.description}</span>
              )}
            </label>

            {spec.kind === "boolean" ? (
              <button
                type="button"
                className="lib-switch"
                role="switch"
                aria-checked={value === true}
                aria-label={spec.label}
                onClick={() => put(spec.key, value !== true)}
              />
            ) : spec.kind === "select" ? (
              <select
                id={`ps-${plugin.id}-${spec.key}`}
                className="lib-input lib-plugin-control"
                value={String(value ?? "")}
                onChange={(e) => put(spec.key, e.currentTarget.value)}
              >
                {(spec.options ?? []).map((o) => (
                  <option key={o.value} value={o.value}>
                    {o.label}
                  </option>
                ))}
              </select>
            ) : (
              <input
                id={`ps-${plugin.id}-${spec.key}`}
                className="lib-input lib-plugin-control"
                type={spec.kind === "number" ? "number" : "text"}
                value={value === undefined || value === null ? "" : String(value)}
                onChange={(e) =>
                  put(
                    spec.key,
                    spec.kind === "number"
                      ? Number(e.currentTarget.value)
                      : e.currentTarget.value,
                  )
                }
              />
            )}
          </div>
        );
      })}
      <button
        type="button"
        className="btn btn--secondary"
        disabled={busy}
        onClick={() => onSave(draft)}
      >
        保存设置
      </button>
    </div>
  );
}

export default function PluginManager() {
  const {
    plugins,
    broken,
    removedBuiltins,
    ready,
    error,
    refresh,
  } = usePlugins();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; bad: boolean } | null>(null);
  const [expanded, setExpanded] = useState<string | null>(null);
  const [confirmId, setConfirmId] = useState<string | null>(null);

  const run = async (fn: () => Promise<unknown>, ok?: string) => {
    setBusy(true);
    setMessage(null);
    try {
      await fn();
      await refresh();
      if (ok) setMessage({ text: ok, bad: false });
    } catch (e) {
      setMessage({ text: String(e), bad: true });
    } finally {
      setBusy(false);
    }
  };

  const enabledCount = plugins.filter((p) => p.enabled).length;

  return (
    <section className="lib-plugins">
      <div className="lib-plugins-head">
        <span className="lib-plugin-name">插件</span>
        <span className="lib-plugin-hint">
          {ready ? `${plugins.length} 个 · ${enabledCount} 启用` : "发现中…"}
        </span>
      </div>

      <div className="lib-plugins-actions">
        <button
          type="button"
          className="btn btn--secondary"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const r = await installPluginFromFolder();
              if (r) setMessage({ text: "插件已安装", bad: false });
            })
          }
        >
          安装插件…
        </button>
        <button
          type="button"
          className="btn btn--secondary"
          disabled={busy}
          onClick={() => void run(() => reloadPlugins(), "已重新发现")}
        >
          重新发现
        </button>
        {removedBuiltins.length > 0 && (
          <button
            type="button"
            className="btn btn--secondary"
            disabled={busy}
            onClick={() =>
              void run(() => restoreBuiltinPlugins(), "内置插件已恢复")
            }
          >
            恢复内置 ({removedBuiltins.length})
          </button>
        )}
      </div>

      {message && (
        <p className={message.bad ? "lib-plugin-msg is-bad" : "lib-plugin-msg"}>
          {message.text}
        </p>
      )}
      {error && <p className="lib-plugin-msg is-bad">{error}</p>}

      <div className="lib-plugins-list">
        {plugins.map((p) => (
          <div className="lib-plugin-row" key={p.id}>
            <div className="lib-plugin-row-main">
              <div className="lib-plugin-row-text">
                <span className="lib-plugin-name">
                  {p.name}
                  {p.builtin && <em className="lib-plugin-badge">内置</em>}
                </span>
                <span className="lib-plugin-hint">
                  v{p.version} · {p.kinds.map((k) => KIND_LABEL[k] ?? k).join(" / ")}
                  {!p.enabled && " · 已停用"}
                </span>
              </div>
              <button
                type="button"
                className="lib-switch"
                role="switch"
                aria-checked={p.enabled}
                aria-label={`启用 ${p.name}`}
                disabled={busy}
                onClick={() =>
                  void run(() => setPluginEnabled(p.id, !p.enabled))
                }
              />
            </div>

            <div className="lib-plugin-row-tools">
              {p.settingsSchema.length > 0 && (
                <button
                  type="button"
                  className="lib-plugin-link"
                  onClick={() =>
                    setExpanded((v) => (v === p.id ? null : p.id))
                  }
                >
                  {expanded === p.id ? "收起设置" : `设置 (${p.settingsSchema.length})`}
                </button>
              )}
              <button
                type="button"
                className="lib-plugin-link is-danger"
                onClick={() => setConfirmId((v) => (v === p.id ? null : p.id))}
              >
                卸载
              </button>
            </div>

            {confirmId === p.id && (
              <div className="lib-plugin-confirm">
                <span>确定卸载「{p.name}」？插件目录会被删除。</span>
                <button
                  type="button"
                  className="btn btn--secondary"
                  disabled={busy}
                  onClick={() => {
                    setConfirmId(null);
                    void run(() => uninstallPlugin(p.id), "已卸载");
                  }}
                >
                  确认卸载
                </button>
              </div>
            )}

            {expanded === p.id && (
              <SettingsForm
                plugin={p}
                busy={busy}
                onSave={(values) =>
                  void run(
                    () => setPluginSettings(p.id, values),
                    "设置已保存",
                  )
                }
              />
            )}
          </div>
        ))}

        {ready && plugins.length === 0 && (
          <p className="lib-plugin-hint lib-plugins-empty">
            还没有插件，点「安装插件…」选择一个含 manifest.json 的目录。
          </p>
        )}
      </div>

      {broken.length > 0 && (
        <div className="lib-plugins-broken">
          <span className="lib-plugin-name">不可用的插件目录</span>
          {broken.map((b) => (
            <p className="lib-plugin-hint" key={b.dir}>
              {b.name}：{b.problems.join("；")}
            </p>
          ))}
        </div>
      )}
    </section>
  );
}
