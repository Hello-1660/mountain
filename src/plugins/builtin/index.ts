/**
 * 内置插件总入口：在主程序启动时调用一次 `registerBuiltinPlugins()`。
 *
 * 内置插件与外部插件在契约上完全同构 —— 差别只是"随程序打包"还是"从
 * plugins 目录加载"。新增内置能力时在这里挂一行即可。
 */

import * as appSearch from "./appSearch";
import * as calculator from "./calculator";
import * as easterEgg from "./easterEgg";
import * as systemCommands from "./systemCommands";
import * as webSearch from "./webSearch";

let registered = false;

/** 幂等：重复调用不会重复注册 */
export function registerBuiltinPlugins(): void {
  if (registered) return;
  registered = true;
  appSearch.register();
  calculator.register();
  webSearch.register();
  easterEgg.register();
  systemCommands.register();
}
