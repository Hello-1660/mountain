//! 应用图标提取与缓存。
//!
//! 提取走 PowerShell + 内联 C#（见 [`ICON_EXTRACTOR_CS`]），结果按
//! exe 路径的哈希缓存为 PNG，供前端 `convertFileSrc` 直接加载。

use base64::{engine::general_purpose::STANDARD, Engine as _};
use sha2::{Digest, Sha256};
use std::fs;
use std::path::Path;

use crate::paths;
use crate::platform::hide_console_for_child;

/// 缓存文件名带算法版本：升级提取算法（v1 的 32×32 太糊）后旧缓存自动失效重新提取
fn exe_icon_cache_name(exe_path: &str) -> String {
    let digest = Sha256::digest(exe_path.to_lowercase().as_bytes());
    format!("{digest:x}.v2.png")
}

/// 读 PNG 的 IHDR 拿宽高；解析失败或尺寸低于 `min` 视为需要重提。
/// 用于把早期回退路径产出的 32×32 缓存自动升级（避免全量缓存失效）。
fn png_dimensions_at_least(path: &Path, min: u32) -> bool {
    use std::io::Read;
    let Ok(mut f) = std::fs::File::open(path) else {
        return false;
    };
    let mut head = [0u8; 24];
    if f.read_exact(&mut head).is_err() {
        return false;
    }
    // PNG 签名 8 字节 + "IHDR" 4 字节 + 宽高各 4 字节（大端）
    if &head[..8] != b"\x89PNG\r\n\x1a\n" || &head[12..16] != b"IHDR" {
        return false;
    }
    let w = u32::from_be_bytes([head[16], head[17], head[18], head[19]]);
    let h = u32::from_be_bytes([head[20], head[21], head[22], head[23]]);
    w >= min && h >= min
}

/// 高分辨率图标提取用的 C# 片段：
/// `System.Drawing.Icon.ExtractAssociatedIcon` 只给 32×32，放大后会糊；
/// `PrivateExtractIcons` 能拿到 exe 内嵌的最大帧（常见 256×256）。
#[cfg(target_os = "windows")]
const ICON_EXTRACTOR_CS: &str = r#"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

public static class MtIconExtractor
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int PrivateExtractIcons(
        string file, int index, int cx, int cy, IntPtr[] phicon, IntPtr[] piconid, int nIcons, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    // ---- IShellItemImageFactory：Explorer 显示文件图标用的同一来源 ----
    // 对 PE 资源里没有图标组的 exe（Node/Electron 封装壳、资源被剥离的工具），
    // PrivateExtractIcons 全尺寸失败，用这个拿 Shell 缓存的最佳图标。
    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [Flags]
    private enum SIIGBF : uint { SIIGBF_BIGGERSIZEOK = 0x00000001 }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
     InterfaceType(ComInterfaceType.InterfaceIsUnknown)]
    private interface IShellItemImageFactory
    {
        // 注意：SIZE 必须按值传递。PowerShell 内联编译的 C#（CodeDom）对
        // `ref struct` 的 COM marshaling 有缺陷，会抛 ArgumentException；
        // [in] 结构体传值与 ref [in] 在 COM 层等价。
        void GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [In] ref Guid riid,
        [Out, MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType; public int bmWidth; public int bmHeight;
        public int bmWidthBytes; public ushort bmPlanes; public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr h, int c, ref BITMAP bmp);

    /// 从 HBITMAP 构造保 alpha 的位图：Shell 返回的是 32bpp PARGB（预乘），
    /// Bitmap.FromHbitmap 会丢 alpha，这里手动反预乘。
    private static Bitmap FromHbitmapWithAlpha(IntPtr hbm)
    {
        BITMAP bm = new BITMAP();
        GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref bm);
        using (Bitmap src = new Bitmap(bm.bmWidth, bm.bmHeight, bm.bmWidthBytes,
                   PixelFormat.Format32bppPArgb, bm.bmBits))
        {
            Bitmap dst = new Bitmap(bm.bmWidth, bm.bmHeight, PixelFormat.Format32bppArgb);
            for (int y = 0; y < bm.bmHeight; y++)
            {
                for (int x = 0; x < bm.bmWidth; x++)
                {
                    Color p = src.GetPixel(x, y);
                    if (p.A == 0) { dst.SetPixel(x, y, Color.Transparent); continue; }
                    int a = p.A;
                    dst.SetPixel(x, y, Color.FromArgb(a,
                        Math.Min(255, p.R * 255 / a),
                        Math.Min(255, p.G * 255 / a),
                        Math.Min(255, p.B * 255 / a)));
                }
            }
            return dst;
        }
    }

    /// 成功返回 1，失败返回 0
    public static int SaveShell(string file, string outPath, int size)
    {
        Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
        IShellItemImageFactory factory;
        int hr = SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out factory);
        if (hr != 0) return -10;
        try
        {
            SIZE sz;
            sz.cx = size; sz.cy = size;
            IntPtr hbm;
            factory.GetImage(sz, SIIGBF.SIIGBF_BIGGERSIZEOK, out hbm);
            if (hbm == IntPtr.Zero) return -11;
            try
            {
                using (Bitmap bmp = FromHbitmapWithAlpha(hbm))
                {
                    bmp.Save(outPath, ImageFormat.Png);
                }
                return 1;
            }
            finally { DeleteObject(hbm); }
        }
        catch { return -12; }
        finally { try { Marshal.ReleaseComObject(factory); } catch { } }
    }

    /// 成功返回 1，失败返回 0；< 0 表示具体失败原因，便于排查
    public static int Save(string file, string outPath, int size)
    {
        IntPtr[] hIcon = new IntPtr[1];
        IntPtr[] iconId = new IntPtr[1];
        int n = 0;
        try { n = PrivateExtractIcons(file, 0, size, size, hIcon, iconId, 1, 0); }
        catch { return -1; }
        if (n <= 0 || hIcon[0] == IntPtr.Zero) return -2;
        try
        {
            // FromHandle 得到的 Icon 在 DestroyIcon 后失效，先 Clone
            using (Icon ic = (Icon)Icon.FromHandle(hIcon[0]).Clone())
            {
                // 小帧（应用图标组本身只有 32×32 的，如 appverif/nvm/ollama）
                // 前置用高质量 Bicubic 放大到 128：浏览器/hover 缩放就不再二次插值，
                // 边缘比"32 纹理被拉伸"干净得多
                int outSize = ic.Width >= 128 ? ic.Width : 128;
                using (Bitmap bmp = new Bitmap(outSize, outSize, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawIcon(ic, new Rectangle(0, 0, outSize, outSize));
                    }
                    bmp.Save(outPath, ImageFormat.Png);
                }
            }
            return 1;
        }
        catch { return -3; }
        finally { DestroyIcon(hIcon[0]); }
    }

    /// 逐级回退取最大可用帧：不少 exe 图标组没有 256 帧（只有 48/32），
    /// 固定请求 256 会失败并回退到 32×32 的系统关联图标，显示即模糊。
    /// 全部尺寸失败再用 Shell 图标工厂兜底（PE 无图标组的封装壳程序）。
    /// 返回 1 表示成功写出；0 表示所有来源都失败。
    public static int SaveBest(string file, string outPath)
    {
        int[] sizes = { 256, 128, 64, 48 };
        foreach (int sz in sizes)
        {
            if (Save(file, outPath, sz) == 1) return 1;
        }
        return SaveShell(file, outPath, 256);
    }
}
"#;

/// 批量提取图标：**一次** PowerShell 进程处理全部待提取条目。
///
/// 原先是「每个应用各起一个 PowerShell」，首次安装时 100+ 个应用意味着
/// 100+ 次进程创建（每次数百毫秒），是启动期最大的开销来源。
/// 这里把 C# 提取器的编译/加载只做一次，然后在一个进程内循环处理全部条目。
///
/// 单个条目失败不影响其余条目（脚本内 `try/catch` 吞掉），
/// 最终以「产物文件是否存在且非空」判定每个条目的结果。
#[cfg(target_os = "windows")]
fn extract_icons_batch(pairs: &[(String, std::path::PathBuf)]) -> Result<(), String> {
    if pairs.is_empty() {
        return Ok(());
    }
    let items: Vec<serde_json::Value> = pairs
        .iter()
        .map(|(exe, out)| {
            serde_json::json!({
                "exe": exe,
                "out": out.to_string_lossy(),
            })
        })
        .collect();
    let payload = serde_json::to_string(&items).map_err(|e| format!("序列化提取清单失败: {e}"))?;

    // 通过临时文件传清单：`-Command` 的命令行有长度上限，
    // 100+ 条路径直接拼进去会超限
    let payload_path = std::env::temp_dir().join(format!(
        "mountain-icons-{}-{}.json",
        std::process::id(),
        crate::util::now_unix_ms()
    ));
    fs::write(&payload_path, payload).map_err(|e| format!("写入提取清单失败: {e}"))?;

    let payload_b64 = STANDARD.encode(payload_path.to_string_lossy().as_bytes());
    let cs_b64 = STANDARD.encode(ICON_EXTRACTOR_CS.as_bytes());
    let script = format!(
        r#"
$ErrorActionPreference = 'Continue'
$payload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{payload_b64}'))
$cs  = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{cs_b64}'))
$items = @()
try {{ $items = (Get-Content -LiteralPath $payload -Raw -Encoding UTF8 | ConvertFrom-Json) }} catch {{ exit 3 }}
if ($null -eq $items) {{ exit 0 }}
Add-Type -AssemblyName System.Drawing

# 提取器 DLL 只编译/加载一次（名称带版本，改过 C# 后旧 DLL 自动失效）
$dll = Join-Path $env:TEMP 'mountain-icon-extractor.v3.dll'
$loaded = $false
if (-not (Test-Path -LiteralPath $dll)) {{
  try {{ Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing -OutputAssembly $dll -ErrorAction SilentlyContinue }} catch {{ }}
}}
if (Test-Path -LiteralPath $dll) {{
  try {{ Add-Type -Path $dll -ErrorAction SilentlyContinue; $loaded = $true }} catch {{ }}
}}
if (-not $loaded) {{
  try {{ Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing -ErrorAction SilentlyContinue; $loaded = $true }} catch {{ }}
}}

foreach ($it in $items) {{
  try {{
    $exe = [string]$it.exe
    $out = [string]$it.out
    if (-not (Test-Path -LiteralPath $exe)) {{ continue }}
    $dir = Split-Path -Parent $out
    if (-not (Test-Path -LiteralPath $dir)) {{ New-Item -ItemType Directory -Path $dir -Force | Out-Null }}

    # 快捷方式本身没有高分辨率图标，先解析到真实目标
    if ($exe.ToLower().EndsWith('.lnk')) {{
      try {{
        $ws = New-Object -ComObject WScript.Shell
        $target = $ws.CreateShortcut($exe).TargetPath
        if ($target -and (Test-Path -LiteralPath $target)) {{ $exe = $target }}
      }} catch {{ }}
    }}

    $saved = $false
    if ($loaded) {{
      try {{ $saved = ([MtIconExtractor]::SaveBest($exe, $out) -eq 1) }} catch {{ $saved = $false }}
    }}

    # 回退：系统关联图标（仅 32×32，但保证有图）
    if (-not $saved) {{
      $icon = [System.Drawing.Icon]::ExtractAssociatedIcon($exe)
      if ($null -ne $icon) {{
        $bmp = $null
        try {{
          $bmp = $icon.ToBitmap()
          $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
        }} finally {{
          if ($null -ne $bmp) {{ $bmp.Dispose() }}
          $icon.Dispose()
        }}
      }}
    }}
  }} catch {{ }}
}}
"#
    );

    // 不要用 -NonInteractive：在部分环境下会妨碍 System.Drawing / GDI+ 初始化，导致永远提不出图标
    let mut ps = std::process::Command::new("powershell");
    hide_console_for_child(&mut ps);
    let output = ps
        .args([
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            &script,
        ])
        .output()
        .map_err(|e| format!("图标提取启动失败: {e}"));

    let _ = fs::remove_file(&payload_path);
    let output = output?;
    if !output.status.success() {
        return Err(format!(
            "批量图标提取失败 (code {:?})",
            output.status.code()
        ));
    }
    Ok(())
}

#[cfg(not(target_os = "windows"))]
fn extract_icons_batch(_pairs: &[(String, std::path::PathBuf)]) -> Result<(), String> {
    Err("仅 Windows 支持图标缓存".into())
}

/// 缓存文件是否需要（重新）提取
fn needs_extract(out: &Path) -> bool {
    if !out.exists() {
        return true;
    }
    if out.metadata().map(|m| m.len() == 0).unwrap_or(true) {
        return true;
    }
    // 早期回退路径产出的小尺寸缓存（32×32）也重提：算法已支持逐级回退
    !png_dimensions_at_least(out, 64)
}

fn cached_icon_path(out: &Path) -> Option<String> {
    if out.exists() && out.metadata().map(|m| m.len() > 0).unwrap_or(false) {
        let abs = out.canonicalize().unwrap_or_else(|_| out.to_path_buf());
        Some(abs.to_string_lossy().to_string())
    } else {
        None
    }
}

/// 批量确保图标存在，返回 `小写 exe 路径 → 缓存文件绝对路径`（提不出的为 None）。
pub fn ensure_icons_batch(
    app: &tauri::AppHandle,
    exe_paths: &[String],
) -> Result<std::collections::HashMap<String, Option<String>>, String> {
    use std::collections::HashMap;

    let mut result: HashMap<String, Option<String>> = HashMap::new();
    if exe_paths.is_empty() {
        return Ok(result);
    }

    #[cfg(not(target_os = "windows"))]
    {
        let _ = app;
        for exe in exe_paths {
            result.insert(exe.to_lowercase(), None);
        }
        return Ok(result);
    }

    #[cfg(target_os = "windows")]
    {
        let dir = paths::icons_dir(app)?;
        fs::create_dir_all(&dir).map_err(|e| e.to_string())?;

        // 同一路径去重，避免重复提取
        let mut seen: std::collections::HashSet<String> = std::collections::HashSet::new();
        let mut todo: Vec<(String, std::path::PathBuf)> = Vec::new();
        for exe in exe_paths {
            let trimmed = exe.trim();
            let key = trimmed.to_lowercase();
            if !seen.insert(key.clone()) {
                continue;
            }
            if !Path::new(trimmed).is_file() {
                result.insert(key, None);
                continue;
            }
            let out = dir.join(exe_icon_cache_name(trimmed));
            if needs_extract(&out) {
                todo.push((trimmed.to_string(), out));
                result.insert(key, None); // 先占位，提取后再覆盖
            } else {
                result.insert(key, cached_icon_path(&out));
            }
        }

        if todo.is_empty() {
            return Ok(result);
        }

        // 单次进程处理全部待提条目；个别失败不影响其余
        if let Err(e) = extract_icons_batch(&todo) {
            eprintln!("[icons] 批量提取失败：{e}");
        }
        for (exe, out) in todo {
            result.insert(exe.to_lowercase(), cached_icon_path(&out));
        }
        Ok(result)
    }
}

/// 返回绝对路径字符串，供前端 `convertFileSrc` 使用；失败则 `Ok(None)`。
pub fn ensure_icon_for_exe(app: &tauri::AppHandle, exe_path: &str) -> Result<Option<String>, String> {
    let trimmed = exe_path.trim();
    if trimmed.is_empty() {
        return Ok(None);
    }
    let map = ensure_icons_batch(app, &[trimmed.to_string()])?;
    Ok(map.get(&trimmed.to_lowercase()).cloned().flatten())
}

/// 供前端在 `convertFileSrc`（asset 协议）加载失败时回退，避免列表无图。
#[tauri::command]
pub fn read_icon_data_url(app: tauri::AppHandle, path: String) -> Result<Option<String>, String> {
    let path = path.trim();
    if path.is_empty() {
        return Ok(None);
    }
    let p = Path::new(path);
    let icons_root = paths::icons_dir(&app)?;
    let icons_canon = fs::canonicalize(&icons_root).map_err(|e| e.to_string())?;
    let target = p
        .canonicalize()
        .map_err(|_| "无法读取图标文件".to_string())?;
    let t = target.to_string_lossy().to_lowercase();
    let root = icons_canon.to_string_lossy().to_lowercase();
    if !t.starts_with(root.as_str()) {
        return Err("路径不在图标缓存目录内".into());
    }
    let bytes = fs::read(&target).map_err(|e| e.to_string())?;
    if bytes.is_empty() {
        return Ok(None);
    }
    let b64 = STANDARD.encode(&bytes);
    Ok(Some(format!("data:image/png;base64,{b64}")))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::{Path, PathBuf};

    fn tmp(tag: &str) -> PathBuf {
        let stamp = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let d = std::env::temp_dir().join(format!("mt-icon-{tag}-{}-{stamp}", std::process::id()));
        fs::create_dir_all(&d).unwrap();
        d
    }

    /// 造一个只含合法 PNG 头的文件（`png_dimensions_at_least` 只读前 24 字节）
    fn fake_png(path: &Path, w: u32, h: u32) {
        let mut b = Vec::new();
        b.extend_from_slice(b"\x89PNG\r\n\x1a\n");
        b.extend_from_slice(&13u32.to_be_bytes());
        b.extend_from_slice(b"IHDR");
        b.extend_from_slice(&w.to_be_bytes());
        b.extend_from_slice(&h.to_be_bytes());
        fs::write(path, b).unwrap();
    }

    #[test]
    fn cache_gating_decides_who_needs_extraction() {
        let d = tmp("gate");

        assert!(needs_extract(&d.join("missing.png")), "缺失应需提取");

        let empty = d.join("empty.png");
        fs::write(&empty, b"").unwrap();
        assert!(needs_extract(&empty), "空文件应需提取");

        let small = d.join("small.png");
        fake_png(&small, 32, 32);
        assert!(needs_extract(&small), "32×32 旧缓存应重提");

        let big = d.join("big.png");
        fake_png(&big, 256, 256);
        assert!(!needs_extract(&big), "256×256 应命中缓存");
        assert!(cached_icon_path(&big).is_some());

        fs::remove_dir_all(&d).ok();
    }

    /// 真实批量提取：一次进程处理多个 exe。
    /// 运行：`cargo test --lib batch_extracts_real_icons -- --ignored --nocapture`
    #[cfg(target_os = "windows")]
    #[test]
    #[ignore = "会真实调用系统图标提取，手动运行"]
    fn batch_extracts_real_icons() {
        let d = tmp("real");
        let targets = [
            "C:\\Windows\\System32\\notepad.exe",
            "C:\\Windows\\System32\\mspaint.exe",
            "C:\\Windows\\System32\\calc.exe",
        ];
        let pairs: Vec<(String, PathBuf)> = targets
            .iter()
            .filter(|p| Path::new(p).is_file())
            .map(|p| {
                let name = Path::new(p)
                    .file_stem()
                    .and_then(|s| s.to_str())
                    .unwrap_or("icon");
                (p.to_string(), d.join(format!("{name}.png")))
            })
            .collect();
        assert!(!pairs.is_empty(), "找不到用于测试的系统 exe");

        let started = std::time::Instant::now();
        extract_icons_batch(&pairs).expect("批量提取失败");
        let spent = started.elapsed();

        for (exe, out) in &pairs {
            let ok = out.exists() && out.metadata().map(|m| m.len() > 0).unwrap_or(false);
            eprintln!(
                "[icons] {} → {}（{}）",
                exe,
                if ok { "OK" } else { "FAIL" },
                out.display()
            );
            assert!(ok, "未产出图标：{exe}");
        }
        eprintln!(
            "[icons] 一次进程处理 {} 个 exe，耗时 {:?}",
            pairs.len(),
            spent
        );

        // A/B 量化「固定开销只付一次」：两次单条（等价于旧的逐应用实现）
        // vs 一次两条。只打印，不做断言（依赖机器性能）。
        if pairs.len() >= 2 {
            let t = std::time::Instant::now();
            for p in pairs.iter().take(2) {
                extract_icons_batch(std::slice::from_ref(p)).expect("单条提取失败");
            }
            let sequential = t.elapsed();

            let t = std::time::Instant::now();
            extract_icons_batch(&pairs[..2]).expect("批量提取失败");
            let batched = t.elapsed();

            eprintln!(
                "[icons] 2 个 exe：两次单条进程 {sequential:?} vs 一次进程 {batched:?}（固定开销摊销）"
            );
        }
        fs::remove_dir_all(&d).ok();
    }
}
