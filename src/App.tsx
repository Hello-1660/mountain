import { getCurrentWebviewWindow } from "@tauri-apps/api/webviewWindow";

import DockBar from "./features/dock/DockBar";
import LibraryView from "./features/library/LibraryView";
import { useActiveSkin } from "./hooks/useActiveSkin";

/** 按窗口 label 分发：dock 跑便捷栏，library 跑「全部应用」 */
export default function App() {
  // 皮肤可能同时作用于两个窗口，因此在分发之前统一注入
  useActiveSkin();

  const label = getCurrentWebviewWindow().label;
  if (label === "library") return <LibraryView />;
  return <DockBar />;
}
