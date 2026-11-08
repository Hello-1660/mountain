/** 设置浮层：开机自启、最近/启动最多开关、版本与更新 */

import { useCallback, useEffect, useState } from "react";
import { isTauri } from "@tauri-apps/api/core";
import { openUrl } from "@tauri-apps/plugin-opener";

import { convertFileSrc } from "@tauri-apps/api/core";

import { IconCheck, IconDownload } from "../../../components/icons";
import {
  listScanSources,
  listSkins,
  reloadPlugins,
  setScanSourceEnabled,
} from "../../../lib/api";
import type { ScanSourceDto, SkinDto } from "../../../types";
import type { Settings } from "../hooks/useSettings";

interface Props {
  settings: Settings;
  showRecent: boolean;
  showFrequent: boolean;
  onToggleUiSetting: (key: "showRecent" | "showFrequent", v: boolean) => void;
  /** 立即触发一次全量扫描（复用库窗口的 runScan） */
  onScanNow: () => void;
  scanning: boolean;
  /** 当前皮肤 id（缺省为内置） */
  activeSkin: string | null;
  onSelectSkin: (id: string | null) => void;
}

export default function SettingsPopover({
  settings,
  showRecent,
  showFrequent,
  onToggleUiSetting,
  onScanNow,
  scanning,
  activeSkin,
  onSelectSkin,
}: Props) {
  const {
    autostartOn,
    autostartLoading,
    handleAutostartToggle,
    localVersion,
    updateCheck,
    updateBusy,
    handleCheckUpdate,
    updateInstalling,
    setUpdatePrompt,
  } = settings;

  /* ---------- 扫描源 ---------- */
  const [sources, setSources] = useState<ScanSourceDto[]>([]);
  const [sourcesError, setSourcesError] = useState<string | null>(null);

  useEffect(() => {
    if (!isTauri()) return;
    void listScanSources()
      .then(setSources)
      .catch((e: unknown) => setSourcesError(String(e)));
  }, []);

  /* ---------- 皮肤 ---------- */
  const [skins, setSkins] = useState<SkinDto[]>([]);

  useEffect(() => {
    if (!isTauri()) return;
    void listSkins().then(setSkins).catch(() => {});
  }, []);

  /** 拷入 / 删除插件后重新发现：注册表在启动时扫描，不刷新就看不到新插件 */
  const rediscover = useCallback(async () => {
    try {
      await reloadPlugins();
      setSkins(await listSkins());
      setSources(await listScanSources());
      setSourcesError(null);
    } catch (e) {
      setSourcesError(String(e));
    }
  }, []);

  const toggleSource = useCallback(async (id: string, enabled: boolean) => {
    try {
      setSources(await setScanSourceEnabled(id, enabled));
      setSourcesError(null);
    } catch (e) {
      setSourcesError(String(e));
    }
  }, []);

  return (
    <div className="lib-popover" role="dialog" aria-label="设置">
      <p className="lib-popover-title">设置</p>

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">开机自动启动</span>
          <span className="lib-setting-hint">
            登录后只显示桌面便捷栏，不会打开本窗口
          </span>
        </span>
        <button
          type="button"
          className="lib-switch"
          role="switch"
          aria-checked={autostartOn}
          aria-label="开机自动启动"
          disabled={autostartLoading || !isTauri()}
          onClick={() => void handleAutostartToggle(!autostartOn)}
        />
      </div>

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">最近使用记录</span>
          <span className="lib-setting-hint">
            关闭仅隐藏入口，启动记录继续保存
          </span>
        </span>
        <button
          type="button"
          className="lib-switch"
          role="switch"
          aria-checked={showRecent}
          aria-label="显示最近使用"
          onClick={() => onToggleUiSetting("showRecent", !showRecent)}
        />
      </div>

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">启动最多记录</span>
          <span className="lib-setting-hint">
            关闭仅隐藏入口，启动次数继续统计
          </span>
        </span>
        <button
          type="button"
          className="lib-switch"
          role="switch"
          aria-checked={showFrequent}
          aria-label="显示启动最多"
          onClick={() => onToggleUiSetting("showFrequent", !showFrequent)}
        />
      </div>

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">全局快捷键</span>
          <span className="lib-setting-hint">随时呼出「全部应用」</span>
        </span>
        <span className="lib-kbd">Alt Shift M</span>
      </div>

      <p className="lib-popover-sub">皮肤</p>
      {skins.map((s) => {
        const active = (activeSkin ?? "builtin.aurora") === s.id;
        return (
          <button
            type="button"
            key={s.id}
            className={"lib-skin-row" + (active ? " is-active" : "")}
            disabled={!!s.error}
            title={s.error ?? s.name}
            onClick={() => onSelectSkin(s.id === "builtin.aurora" ? null : s.id)}
          >
            {s.previewPath ? (
              <img
                className="lib-skin-swatch"
                src={convertFileSrc(s.previewPath)}
                alt=""
              />
            ) : (
              <span className="lib-skin-swatch" />
            )}
            <span className="lib-skin-text">
              <span className="lib-setting-name">{s.name}</span>
              <span className="lib-setting-hint">
                {s.error ?? s.scopes.join(" · ")}
              </span>
            </span>
            {active && <IconCheck size={12} strokeWidth={2.4} />}
          </button>
        );
      })}

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">插件目录</span>
          <span className="lib-setting-hint">
            拷入新插件后点此重新发现（无需重启）
          </span>
        </span>
        <button
          type="button"
          className="btn btn--secondary"
          disabled={!isTauri()}
          onClick={() => void rediscover()}
        >
          重新发现
        </button>
      </div>

      <p className="lib-popover-sub">扫描源</p>
      {sources.map((s) => (
        <div className="lib-setting-row" key={s.id}>
          <span className="lib-setting-text">
            <span className="lib-setting-name">{s.title}</span>
            <span className="lib-setting-hint">
              {s.builtin ? `内置 · ${s.id}` : s.id}
            </span>
          </span>
          <button
            type="button"
            className="lib-switch"
            role="switch"
            aria-checked={s.enabled}
            aria-label={`启用扫描源 ${s.title}`}
            disabled={!isTauri()}
            onClick={() => void toggleSource(s.id, !s.enabled)}
          />
        </div>
      ))}
      {sourcesError && <p className="lib-warn-text">{sourcesError}</p>}

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">立即扫描</span>
          <span className="lib-setting-hint">
            按当前启用的源重新扫描并更新图标
          </span>
        </span>
        <button
          type="button"
          className="btn btn--secondary"
          disabled={scanning || !isTauri()}
          onClick={onScanNow}
        >
          {scanning ? "扫描中…" : "开始"}
        </button>
      </div>

      <div className="lib-setting-row">
        <span className="lib-setting-text">
          <span className="lib-setting-name">版本</span>
          <span className="lib-setting-hint">
            {(localVersion ?? updateCheck?.currentVersion)
              ? `当前 v${localVersion ?? updateCheck?.currentVersion}`
              : "本地版本"}
          </span>
        </span>
        <button
          type="button"
          className="btn btn--secondary"
          disabled={!isTauri() || updateBusy}
          onClick={() => void handleCheckUpdate()}
        >
          {updateBusy ? "检查中…" : "检查更新"}
        </button>
      </div>

      {updateCheck && (
        <div style={{ padding: "4px 4px 0" }}>
          {updateCheck.fetchError ? (
            <p className="lib-warn-text">{updateCheck.fetchError}</p>
          ) : updateCheck.hasUpdate ? (
            <button
              type="button"
              className="lib-link-button"
              disabled={updateInstalling}
              onClick={() => {
                const url = updateCheck.downloadUrl;
                if (url) {
                  setUpdatePrompt({
                    version: updateCheck.latestVersion ?? "",
                    url,
                  });
                } else if (updateCheck.releaseUrl) {
                  void openUrl(updateCheck.releaseUrl);
                }
              }}
            >
              <IconDownload size={13} />
              有新版本 {updateCheck.latestVersion} · 点击更新
            </button>
          ) : (
            <p className="lib-setting-hint">
              <IconCheck size={12} strokeWidth={2.4} /> 已是最新版本
            </p>
          )}
        </div>
      )}

      {!isTauri() && (
        <p className="lib-setting-hint" style={{ padding: "4px 4px 0" }}>
          以上开关仅在桌面版生效
        </p>
      )}
    </div>
  );
}
