/**
 * 第三方插件的搜索分区。
 *
 * 刻意与主列表分离：插件结果不参与应用列表的排序、选中、拖拽，
 * 只作为「附加信息」挂在下方。这样插件既不会污染主结果，出问题也不影响主流程。
 */

import type { PluginResultGroup } from "../hooks/useSearch";
import type { SearchResult } from "../../../plugins/types";

interface Props {
  groups: PluginResultGroup[];
  onActivate: (group: PluginResultGroup, result: SearchResult) => void;
}

export default function PluginResults({ groups, onActivate }: Props) {
  if (groups.length === 0) return null;
  return (
    <>
      {groups.map((g) => (
        <section className="lib-plugin-group" key={g.pluginId}>
          <p className="lib-plugin-group-title">{g.pluginTitle}</p>
          <ul className="lib-plugin-list">
            {g.results.map((r) => (
              <li key={`${g.pluginId}:${r.id}`}>
                <button
                  type="button"
                  className="lib-plugin-item"
                  onClick={() => onActivate(g, r)}
                  title={r.subtitle ?? r.title}
                >
                  {g.render ? (
                    <>{g.render(r)}</>
                  ) : (
                    <>
                      <span className="lib-plugin-item-title">{r.title}</span>
                      {r.subtitle && (
                        <span className="lib-plugin-item-sub">{r.subtitle}</span>
                      )}
                    </>
                  )}
                </button>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  );
}
