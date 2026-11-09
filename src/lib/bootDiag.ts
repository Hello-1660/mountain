/**
 * 首帧诊断采集。
 *
 * 存在的理由：`启动时闪一下原皮肤` 这个问题反复出现，但每一轮都只能靠猜。
 * 这里把「样式什么时候进的 DOM / React 什么时候画的第一帧 / 什么时候通知后端显示」
 * 全部记下来，随 `frontend_ready` 上报，由后端写到 `{app_data}/boot-diag.json`。
 *
 * 读完那份文件就能判定闪烁属于哪一类：
 * - 注入时刻晚于首帧 → 注入时机问题（skin_boot 的 init script）
 * - 注入时刻早于首帧 → 样式没缺席，问题在窗口合成（透明窗口 / DWM 材质）
 *
 * 纯诊断，任何一处失败都不得影响渲染。
 */

export type BootDiag = Record<string, number | string | boolean>;

export function bootDiag(): BootDiag {
  const g = window as unknown as { __MT_BOOT_DIAG__?: BootDiag };
  g.__MT_BOOT_DIAG__ ??= {};
  return g.__MT_BOOT_DIAG__;
}

export function markDiag(key: string, value: number | string | boolean): void {
  try {
    bootDiag()[key] = value;
  } catch {
    // 无视：诊断不能影响主流程
  }
}
