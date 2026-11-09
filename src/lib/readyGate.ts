/**
 * 显示闸门：窗口「可以显示」需要多个条件同时成立，这里负责聚合。
 *
 * 目前只有 dock 用到。它的宽度不是固定值——要等磁贴渲染完、量出真实内容宽，
 * 再通过 `fitDockSize` 把窗口设置成那个宽度。而 `frontend_ready` 只看样式就绪，
 * 于是出现过这样的时序：
 *
 * ```text
 * 1260ms  样式就绪 → show（此时窗口还是配置里的 400px）
 * 1350ms  fitDockSize 回来 → set_size 变宽
 * ```
 *
 * 先窄后宽，就是用户眼里"闪了一下"。窗口只要还没显示，晚 90ms 完全看不出来；
 * 但显示了之后再变形，就一定会被看见。
 *
 * 所以把「尺寸已定」也纳入显示前的等待条件。
 * 注意：闸门只延时、不阻塞——到点无论有没有标记都放行，
 * 窗口绝不能因为某个条件永远不成立而打不开。
 */

let dockSized = false;
const waiters: (() => void)[] = [];

/** dock 的窗口尺寸已经设置完毕（或失败后放弃） */
export function markDockSized(): void {
  dockSized = true;
  // 一次性唤醒所有等待者；之后继续调用也安全
  waiters.splice(0).forEach((fn) => fn());
}

/**
 * 等到 dock 尺寸就绪，最多等 `timeoutMs`。
 * 超时直接放行：宁可闪一下，也不能不显示。
 */
export function whenDockSized(timeoutMs = 300): Promise<void> {
  if (dockSized) return Promise.resolve();
  return new Promise<void>((resolve) => {
    const timer = window.setTimeout(resolve, timeoutMs);
    waiters.push(() => {
      window.clearTimeout(timer);
      resolve();
    });
  });
}
