//! 皮肤插件（L0）：**只读 CSS 文本，不执行任何插件代码**。
//!
//! 皮肤的公开契约面就是 `src/styles/tokens.css` 里那批 `:root` 自定义属性；
//! 插件写一个 CSS 文件覆写同名变量即可换肤，不需要 JS 权限。
//!
//! 静态校验只挡"远程加载"与"可执行 CSS"这几类危险写法：
//! CSS 本身无法做运行时沙箱，能守住的边界是"不联网、不执行脚本"。

#![allow(dead_code)] // 部分辅助函数供后续 Wave 使用

use std::fs;
use std::path::Path;

use crate::models::SkinDto;
use crate::plugins::manifest::PluginKind;

/// 内置皮肤的标识；选中它等于"不使用任何插件皮肤"
pub const BUILTIN_SKIN_ID: &str = "builtin.aurora";
pub const BUILTIN_SKIN_NAME: &str = "Soft Aurora（内置）";

/// 单个皮肤 CSS 的大小上限
const MAX_CSS_BYTES: usize = 256 * 1024;

/// 静态校验：返回全部问题（空 = 通过）
pub fn validate_css(css: &str) -> Vec<String> {
    let mut problems = Vec::new();

    if css.len() > MAX_CSS_BYTES {
        problems.push(format!(
            "CSS 过大（{} 字节，上限 {MAX_CSS_BYTES}）",
            css.len()
        ));
    }

    let lower = css.to_lowercase();
    for (idx, line) in lower.lines().enumerate() {
        let l = line.trim();
        // 远程样式表：既可能是隐私问题（外发请求），也可能是供应链入口
        if l.starts_with("@import")
            && (l.contains("http://") || l.contains("https://") || l.contains("//"))
        {
            problems.push(format!("第 {} 行：禁止远程 @import", idx + 1));
        }
    }
    if lower.contains("javascript:") {
        problems.push("禁止 javascript: URL".into());
    }
    if lower.contains("expression(") {
        problems.push("禁止 IE expression()".into());
    }
    if lower.contains("behavior:") {
        problems.push("禁止 behavior 属性".into());
    }

    // 选择器护栏：皮肤可以写 `.lib-*` / `.dock-*` / `:root` 的规则，
    // 但不许改裸元素（否则一个皮肤就能把整个应用的排版掀了）。
    // 这是逐行的粗粒度检查，不是 CSS 解析器 —— 宁可漏判也不误杀。
    for (idx, line) in lower.lines().enumerate() {
        let l = line.trim();
        if !l.contains('{') || l.starts_with('@') {
            continue;
        }
        let selector = l.split('{').next().unwrap_or("").trim();
        for part in selector.split(',') {
            let p = part.trim();
            let bare = p == "html"
                || p == "body"
                || p == "*"
                || p.starts_with("html ")
                || p.starts_with("body ")
                || p.starts_with("* ");
            if bare {
                problems.push(format!("第 {} 行：不允许修改裸元素选择器「{p}」", idx + 1));
            }
        }
    }

    problems
}

/// 列出全部皮肤：内置皮肤 + 已启用插件的皮肤
pub fn list_skins() -> Vec<SkinDto> {
    let mut out = vec![SkinDto {
        id: BUILTIN_SKIN_ID.to_string(),
        name: BUILTIN_SKIN_NAME.to_string(),
        scopes: vec!["library".into(), "dock".into()],
        preview_path: None,
        error: None,
    }];

    crate::plugins::with_registry(|reg| {
        for entry in reg.plugins() {
            if !entry.has_kind(PluginKind::Skin) {
                continue;
            }
            let Some(skin) = &entry.manifest.contributes.skin else {
                continue;
            };
            let css_path = entry.dir.join(&skin.css);
            // 列表阶段就校验：坏皮肤不上架，避免用户选中后一片空白
            let error = match fs::read_to_string(&css_path) {
                Ok(css) => {
                    let problems = validate_css(&css);
                    if problems.is_empty() {
                        None
                    } else {
                        Some(problems.join("；"))
                    }
                }
                Err(e) => Some(format!("读取 {} 失败：{e}", skin.css)),
            };
            out.push(SkinDto {
                id: entry.id().to_string(),
                name: entry.manifest.name.clone(),
                scopes: if skin.scopes.is_empty() {
                    vec!["library".into(), "dock".into()]
                } else {
                    skin.scopes.clone()
                },
                preview_path: skin
                    .preview
                    .as_ref()
                    .map(|p| entry.dir.join(p).to_string_lossy().to_string()),
                error,
            });
        }
    });

    out
}

/// 读取某个皮肤的 CSS 文本。内置皮肤返回空串（表示"清空插件样式"）。
pub fn read_skin_css(id: &str) -> Result<String, String> {
    if id == BUILTIN_SKIN_ID {
        return Ok(String::new());
    }

    let mut result: Result<String, String> = Err(format!("找不到皮肤：{id}"));
    crate::plugins::with_registry(|reg| {
        let Some(entry) = reg.get(id) else {
            return;
        };
        let Some(skin) = &entry.manifest.contributes.skin else {
            result = Err(format!("插件 {id} 未提供皮肤"));
            return;
        };
        let css_path = entry.dir.join(&skin.css);
        result = match fs::read_to_string(&css_path) {
            Ok(css) => {
                let problems = validate_css(&css);
                if problems.is_empty() {
                    Ok(css)
                } else {
                    Err(problems.join("；"))
                }
            }
            Err(e) => Err(format!("读取皮肤样式失败：{e}")),
        };
    });
    result
}

/// 预览图路径（供前端走 asset 协议加载）
pub fn preview_path(dir: &Path, rel: &str) -> String {
    dir.join(rel).to_string_lossy().to_string()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn accepts_plain_variable_override() {
        let css = ":root { --bg-void: #0b0e14; --accent: #7c9cff; }";
        assert!(validate_css(css).is_empty());
    }

    #[test]
    fn rejects_remote_import() {
        for css in [
            "@import url(https://evil.example/x.css);",
            "@import \"http://evil.example/x.css\";",
            "@import url(//cdn.example/x.css);",
        ] {
            let p = validate_css(css);
            assert!(!p.is_empty(), "应拒绝远程 @import：{css}");
            assert!(p[0].contains("@import"));
        }
    }

    #[test]
    fn allows_local_import() {
        assert!(validate_css("@import url(\"theme-base.css\");").is_empty());
    }

    #[test]
    fn rejects_scriptish_css() {
        assert!(!validate_css("a { background: url(javascript:alert(1)); }").is_empty());
        assert!(!validate_css("a { width: expression(alert(1)); }").is_empty());
        assert!(!validate_css("a { behavior: url(x.htc); }").is_empty());
    }

    #[test]
    fn rejects_oversize_css() {
        let css = format!(
            ":root{{--x:{}",
            "a".repeat(MAX_CSS_BYTES + 10)
        );
        assert!(validate_css(&css).iter().any(|p| p.contains("过大")));
    }

    #[test]
    fn allows_class_scoped_rules() {
        let css = r#"
:root { --accent: #fff; }
.lib-top { backdrop-filter: blur(30px); }
.lib-card:hover, .dock-tile:hover { box-shadow: inset 0 1px 0 #fff; }
@media (max-width: 900px) { .lib-rail { display: none; } }
"#;
        assert!(validate_css(css).is_empty());
    }

    #[test]
    fn rejects_bare_element_selectors() {
        for css in ["body { background: #000; }", "html { zoom: 2; }", "* { margin: 0; }"] {
            let p = validate_css(css);
            assert!(!p.is_empty(), "应拒绝裸元素选择器：{css}");
            assert!(p[0].contains("裸元素"), "{p:?}");
        }
    }

    #[test]
    fn builtin_skin_has_no_css() {
        assert_eq!(read_skin_css(BUILTIN_SKIN_ID).unwrap(), "");
    }

    /// 端到端校验仓库里的**所有**示例插件：清单 + 皮肤 CSS 都要通过同一套检查。
    /// 这条测试保证"文档里给出的插件格式"真的能用，而不是只写在纸面上。
    #[test]
    fn example_plugins_pass_validation() {
        use crate::plugins::manifest::PluginManifest;

        let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../examples/plugins");
        assert!(root.is_dir(), "示例插件根目录缺失：{}", root.display());

        let mut checked = 0usize;
        let mut entries: Vec<_> = std::fs::read_dir(&root)
            .expect("读取示例目录失败")
            .filter_map(|e| e.ok())
            .map(|e| e.path())
            .filter(|p| p.join("manifest.json").is_file())
            .collect();
        entries.sort();

        for dir in entries {
            let name = dir.file_name().unwrap_or_default().to_string_lossy().to_string();
            let raw = std::fs::read_to_string(dir.join("manifest.json"))
                .unwrap_or_else(|e| panic!("{name} 读取 manifest 失败：{e}"));
            let manifest = PluginManifest::parse(&raw)
                .unwrap_or_else(|e| panic!("{name} 解析 manifest 失败：{e}"));

            let problems = manifest.validate(&dir);
            assert!(problems.is_empty(), "{name} 清单校验失败：{problems:?}");

            // 皮肤类示例的 CSS 也要过静态校验
            if let Some(skin) = &manifest.contributes.skin {
                let css = std::fs::read_to_string(dir.join(&skin.css))
                    .unwrap_or_else(|e| panic!("{name} 读取 {} 失败：{e}", skin.css));
                let css_problems = validate_css(&css);
                assert!(css_problems.is_empty(), "{name} 皮肤 CSS 校验失败：{css_problems:?}");
                assert!(
                    manifest.kinds.contains(&PluginKind::Skin),
                    "{name} 有 contributes.skin 但 kinds 未声明 skin"
                );
            }

            // 声明了前端模块的，入口文件必须真实存在（loader 靠它 import）
            let entry = manifest
                .entry
                .as_ref()
                .and_then(|e| e.frontend.as_ref());
            if let Some(fe) = entry {
                assert!(
                    dir.join(fe).is_file(),
                    "{name} 的 entry.frontend 不存在：{fe}"
                );
            }

            checked += 1;
        }

        assert!(checked >= 2, "示例插件应至少两个（一个皮肤、一个 L1 搜索）");
    }
}
