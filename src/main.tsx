import React from "react";
import ReactDOM from "react-dom/client";
import App from "./App";
import { markDiag } from "./lib/bootDiag";
import { markStartup } from "./lib/startupMark";
import "./index.css";

/* 启动耗时打点：以 WebView 导航起点为原点（与 Rust 的进程起点不是同一个原点，
 * 跨端对比只看 durMs）。插件化改造后用它判断「启动有没有变慢」。
 * 上报时自动带窗口前缀（dock:/library:），避免两个 WebView 的阶段混在一起。 */
const FE_T0 = performance.now();
markStartup("fe.module-eval", FE_T0);
markDiag("react.moduleEvalAt", FE_T0);

/* 页面不可见（窗口隐藏/最小化）时暂停所有 CSS 动画：
 * AmbientBackground 的 blur(70px) 无限动画在隐藏窗口里仍渲染，
 * 会让 GPU 进程单核满载（风扇常转）。见 tokens.css 的 .win-hidden 门控。 */
const syncAnimGate = () => {
  const hidden = document.visibilityState === "hidden";
  document.documentElement.classList.toggle("win-hidden", hidden);
};
document.addEventListener("visibilitychange", syncAnimGate);
syncAnimGate();

ReactDOM.createRoot(document.getElementById("root") as HTMLElement).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>,
);
markDiag("react.renderAt", performance.now());

/* 首帧渲染完成：等一帧，确保布局已经发生 */
requestAnimationFrame(() => {
  const at = performance.now();
  markStartup("fe.first-frame", at, at - FE_T0);
  markDiag("react.firstFrameAt", at);
});
