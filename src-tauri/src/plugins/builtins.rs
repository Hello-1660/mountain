//! 内置插件：随应用一起发布的示例插件。
//!
//! 为什么用 `include_bytes!` 而不是 Tauri resources：
//! - 文件直接编进二进制，**不依赖打包配置**，dev / release 行为一致
//! - 启动时「播撒」到 `{app_data_dir}/plugins/`，之后与用户安装的插件
//!   走完全相同的发现/校验/读取链路，`read_skin_css`、`list_plugins` 等
//!   一行都不用改
//!
//! 语义：内置 = **默认存在**，不是"不可删除"。用户可以修改、停用、卸载；
//! 卸载会记入 `plugins.json` 的 `removedBuiltins`，避免下次启动又冒出来，
//! 也可以在管理面板点「恢复内置」一键装回。

use std::fs;
use std::path::{Path, PathBuf};

use super::dirs;

struct BuiltinFile {
    name: &'static str,
    bytes: &'static [u8],
}

struct BuiltinPlugin {
    dir: &'static str,
    id: &'static str,
    files: &'static [BuiltinFile],
}

macro_rules! bf {
    ($dir:literal, $name:literal) => {
        BuiltinFile {
            name: $name,
            bytes: include_bytes!(concat!(
                "../../../examples/plugins/",
                $dir,
                "/",
                $name
            )),
        }
    };
}

static BUILTINS: &[BuiltinPlugin] = &[
    BuiltinPlugin {
        dir: "aurora-skin",
        id: "com.example.mountain.aurora",
        files: &[
            bf!("aurora-skin", "manifest.json"),
            bf!("aurora-skin", "skin.css"),
            bf!("aurora-skin", "preview.png"),
        ],
    },
    BuiltinPlugin {
        dir: "liquid-glass",
        id: "com.example.mountain.liquid-glass",
        files: &[
            bf!("liquid-glass", "manifest.json"),
            bf!("liquid-glass", "skin.css"),
            bf!("liquid-glass", "preview.png"),
        ],
    },
    BuiltinPlugin {
        dir: "frosted-glass",
        id: "com.example.mountain.frosted-glass",
        files: &[
            bf!("frosted-glass", "manifest.json"),
            bf!("frosted-glass", "skin.css"),
            bf!("frosted-glass", "preview.png"),
        ],
    },
    BuiltinPlugin {
        dir: "games",
        id: "com.example.mountain.games",
        files: &[bf!("games", "manifest.json")],
    },
    BuiltinPlugin {
        dir: "web-note",
        id: "com.example.mountain.web-note",
        files: &[
            bf!("web-note", "manifest.json"),
            bf!("web-note", "index.mjs"),
        ],
    },
];

/// 内置插件内容版本。manifest 或 CSS 升级时 +1，
/// 启动会把旧版本目录同步到最新（用户改动会被覆盖，所以自定义请另存新 id）。
const BUILTIN_VERSION: &str = "2";
const VERSION_FILE: &str = ".mountain-builtin-version";

/// 该 id 是否为随应用发布的内置插件
pub fn is_builtin_id(id: &str) -> bool {
    BUILTINS.iter().any(|b| b.id == id)
}

/// 内置插件的 id 列表（供管理界面展示"可恢复"项）
#[allow(dead_code)]
pub fn builtin_ids() -> Vec<&'static str> {
    BUILTINS.iter().map(|b| b.id).collect()
}

/// 把内置插件播撒到插件目录；只补缺失的，不覆盖用户改过的文件。
/// 返回本次新装的目录数。
pub fn seed(app: &tauri::AppHandle) -> Result<usize, String> {
    let root: PathBuf = dirs::plugins_dir(app)?;
    let state = super::load_state(app);
    let mut installed = 0usize;

    for b in BUILTINS {
        if state.removed_builtins.iter().any(|x| x == b.id) {
            continue;
        }
        let target = root.join(b.dir);
        let version = fs::read_to_string(target.join(VERSION_FILE)).unwrap_or_default();
        let up_to_date = version.trim() == BUILTIN_VERSION;
        if target.join("manifest.json").exists() && up_to_date {
            continue;
        }
        fs::create_dir_all(&target).map_err(|e| format!("创建 {} 失败：{e}", b.dir))?;
        for f in b.files {
            // f.name 是编译期常量，仍做一次防穿越检查，避免以后手滑
            if f.name.contains('/') || f.name.contains('\\') || f.name.contains("..") {
                continue;
            }
            fs::write(target.join(f.name), f.bytes)
                .map_err(|e| format!("写入 {}/{} 失败：{e}", b.dir, f.name))?;
        }
        let _ = fs::write(target.join(VERSION_FILE), BUILTIN_VERSION);
        installed += 1;
    }
    if installed > 0 {
        eprintln!("[plugins] 已预置 {installed} 个内置插件");
    }
    Ok(installed)
}

/// 根据插件目录名反查内置 id（卸载时标记用）
pub fn id_for_dir(dir: &Path) -> Option<&'static str> {
    let name = dir.file_name()?.to_string_lossy();
    BUILTINS.iter().find(|b| b.dir == name.as_ref()).map(|b| b.id)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn builtin_ids_are_unique() {
        let ids = builtin_ids();
        let mut sorted = ids.clone();
        sorted.sort();
        sorted.dedup();
        assert_eq!(ids.len(), sorted.len(), "内置插件 id 重复");
        assert_eq!(ids.len(), 5);
    }

    #[test]
    fn every_builtin_has_manifest_and_safe_names() {
        for b in BUILTINS {
            assert!(
                b.files.iter().any(|f| f.name == "manifest.json"),
                "{} 缺 manifest.json",
                b.dir
            );
            for f in b.files {
                assert!(!f.name.contains('/') && !f.name.contains(".."));
                assert!(!f.bytes.is_empty(), "{}/{} 内容为空", b.dir, f.name);
            }
        }
    }
}
