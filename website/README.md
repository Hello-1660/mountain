# Mountain 官网

线上地址：<https://mountain.dxinfeng.top>  
备案号：赣ICP备2025072789号-3（页脚链接至工信部备案系统）
作者 / 发布者：**River Side**

纯静态官网，无构建步骤、无框架、无第三方脚本/字体/统计，离线也能完整渲染。页面包含产品介绍、可切换的功能演示、滚动视差场景、最新版下载、历史版本归档下载、校验值复制、安装说明、更新日志、FAQ 与隐私说明。

## 目录

```
website/
├── index.html                 首页（完整内容，JS 只做渐进增强）
├── styles.css                 全站样式与响应式
├── main.js                    视差、吸顶进度、Tabs、版本清单渲染、复制等
├── version.json               桌面客户端自动更新清单（UpdateService 读取，勿改字段名）
├── releases.json              官网版本清单：当前版本 + 历史归档
├── privacy.html               隐私说明
├── 404.html                   404 页面
├── site.webmanifest / favicon.ico / robots.txt / sitemap.xml
├── assets/                    压缩后的界面截图、图标、OG 分享图
├── downloads/
│   ├── Mountain-Setup-2.0.0-x64.exe     当前最新版（WinUI 3，版本 2.0.0）
│   └── archive/                         7 个经典版官方归档安装包
├── nginx/mountain.dxinfeng.top.conf     Nginx 虚拟主机配置（部署参考，不发布到站点根）
├── _headers                   Cloudflare Pages / Netlify 响应头（Nginx 用上面的配置）
└── CNAME / .nojekyll          兼容 GitHub Pages 的旧文件
```

## 版本与文件说明

### 当前最新版（WinUI 3 重构版）

| 项目 | 值 |
|---|---|
| 版本 | `2.0.0`（AssemblyVersion / FileVersion：`2.0.0.0`） |
| 作者 / 发布者 | `River Side` |
| 发布日期 | `2026-12-18` |
| 安装包 | `downloads/Mountain-Setup-2.0.0-x64.exe`（64.0 MB） |
| 系统 | Windows 11 x64（Build 22000 及以上） |
| SHA-256 | `2BB4B2DC4496A918F4FD2C6B25863B93535EAC94AFE35FA8D583E4CEE8CF3AD4` |

`version.json` 是桌面客户端 `UpdateService` 读取的自动更新清单，字段必须保持小写驼峰：

- `version`、`downloadUrl`、`sha256`、`notes`、`publishedAt`
- `downloadUrl` 必须是 HTTPS，`sha256` 必须是安装器实际哈希，否则客户端会拒绝安装。
- 本次 `version` 为 `2.0.0`，会触发仍在运行的 1.0.0.0 客户端提示更新；新客户端内部 `AssemblyVersion` 为 `2.0.0.0`，`UpdateService.CurrentVersion` 在显示时省略末尾 `.0`，因此界面显示“版本 2.0.0 / 当前版本 v2.0.0”。

### 2.0.0 打包产物

- `dist/Mountain-Setup-2.0.0-x64.exe`：67,128,950 字节，Inno Setup EXE 安装器，VersionInfo 为 `CompanyName=River Side`、`ProductName=Mountain`、`ProductVersion=2.0.0`、`FileVersion=2.0.0.0`、`LegalCopyright=Copyright © 2026 River Side`。
- `dist/Mountain_2.0.0.0_x64.msix`：68,616,891 字节，使用 `dist/devcert-river-side.pfx` 开发自签（主体 `CN=River Side`）；仅用于本地测试，官网不提供 MSIX 下载。
- 构建命令：先执行 `dotnet publish src/Mountain/Mountain.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:EnableMsixTooling=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -o dist/publish-unpackaged/win-x64-clean`，再用 Inno Setup 6 `ISCC.exe installer/Mountain.iss`；MSIX 用 `winapp package ... --cert dist/devcert-river-side.pfx --self-contained`。

### 历史版本归档

`releases.json` 的 `archive` 只收录 7 个经典版（Tauri 2）。它们全部来自 `Hello-1660/mountain` 的 GitHub Releases，并镜像到本站 `downloads/archive/`，下载时不再依赖 GitHub；每个包的 SHA-256 均与 GitHub API 提供的 `digest` 一致。WinUI 3 旧版安装包不放进历史下载区，避免被误认为仍可下载的最新版；2.0.0 对应的旧版只保留在本地 `dist/` 留档。

| 显示版本 | 系列 | 日期 | 类型 | 大小 | 安装包 |
|---|---|---|---|---|---|
| v1.4.0-preview.1 | Tauri 2 经典版 | 2026-11-12 | 预览版 | 5.3 MB | `Mountain._1.4.0-preview.1_x64-setup.exe` |
| v1.3.0 | Tauri 2 经典版 | 2026-10-22 | 稳定版 | 5.1 MB | `Mountain._1.3.0_x64-setup.exe` |
| v1.2.0 | Tauri 2 经典版 | 2026-10-20 | 稳定版 | 3.1 MB | `Mountain._1.2.0_x64-setup.exe` |
| v1.1.0 | Tauri 2 经典版 | 2026-10-19 | 稳定版 | 3.1 MB | `Mountain._1.1.0_x64-setup.exe` |
| v1.0.2 | Tauri 2 经典版 | 2026-10-11 | 稳定版 | 3.1 MB | `Mountain._1.0.2_x64-setup.exe` |
| v1.0.1 | Tauri 2 经典版 | 2026-04-05 | 稳定版 | 3.2 MB | `Mountain._1.0.1_x64-setup.exe` |
| v1.0.0 | Tauri 2 经典版 | 2026-04-05 | 稳定版 | 3.1 MB | `Mountain._0.1.0_x64-setup.exe` |

> 经典版版本号属于旧产品线（最高到 1.3.0 / 1.4 preview），与当前 WinUI 3 版本 `2.0.0` 不是同一条版本序列；页面明确提示新用户下载上方的 2.0.0，带「经典版」标签的归档仅建议用于回退、对照或测试旧环境。

`releases.json` 的 `current` 供官网展示最新版信息，`archive` 供历史版本列表使用：

```json
{
  "current": {
    "version": "2.0.0",
    "displayVersion": "v2.0.0",
    "series": "WinUI 3",
    "channel": "winui",
    "prerelease": false,
    "date": "2026-12-18",
    "size": 67128950,
    "sizeText": "64.0 MB",
    "fileName": "Mountain-Setup-2.0.0-x64.exe",
    "url": "https://mountain.dxinfeng.top/downloads/Mountain-Setup-2.0.0-x64.exe",
    "sha256": "2BB4…3AD4",
    "summary": "版本 2.0.0，作者与发布者统一为 River Side，安装器与官网同步更新。",
    "notes": ["…"]
  },
  "archive": [
    {
      "version": "1.3.0",
      "tag": "v1.3.0",
      "displayVersion": "v1.3.0",
      "series": "Tauri 2",
      "channel": "classic",
      "prerelease": false,
      "date": "2026-10-22",
      "size": 5361958,
      "sizeText": "5.1 MB",
      "fileName": "Mountain._1.3.0_x64-setup.exe",
      "url": "/downloads/archive/Mountain._1.3.0_x64-setup.exe",
      "sha256": "A649…D6C",
      "notes": ["…"],
      "sourceUrl": "https://github.com/Hello-1660/mountain/releases/tag/v1.3.0"
    }
  ]
}
```

前端历史列表支持 `channel` / `series` 字段，但当前历史下载区只展示经典版（`channel: "classic"`、`series: "Tauri 2"`）。`prerelease: true` 的条目会归到「预览版」筛选。当前列表：全部 7、稳定版 6、预览版 1。

## 发布新版本

1. 在仓库完成新版本构建并生成新安装包；把文件复制到 `website/downloads/Mountain-Setup-<version>-x64.exe`。
   - 应用版本：`src/Mountain/Mountain.csproj` 的 `<Version>`（当前 `2.0.0`）；`AssemblyVersion` / `FileVersion` 使用四段式 `2.0.0.0`，`Package.appxmanifest` 与 `app.manifest` 同步。
   - 作者元数据：`Authors` / `Company` / `Copyright` 为 `River Side`，安装器 `MyAppPublisher` / `AppCopyright` 也为 `River Side`。
2. 计算校验值（PowerShell）：

   ```powershell
   Get-FileHash .\website\downloads\Mountain-Setup-<version>-x64.exe -Algorithm SHA256 | Format-List
   ```

3. 同步更新两处清单：
   - `website/version.json`：`version` / `downloadUrl` / `sha256` / `notes` / `publishedAt`（客户端自动更新依赖这里）。
   - `website/releases.json`：把 `current` 改为新版本；`archive` 继续只放 7 个经典版 Tauri 2 归档，不要把上一代 WinUI 3 混入其中。页面上的版本号、日期、文件名、按钮链接、SHA-256 与亮点列表由 `main.js` 读取 `current` 自动更新；首页静态兜底文案也建议同步改一次，保证禁用了 JS 时仍是最新信息。旧版 WinUI 3 安装包可保留在本地 `dist/`，但不要挂到官网历史下载区。
4. 若新版本说明有变，同步更新 `index.html` 中 `data-current-notes` 的兜底 `<li>` 以及更新日志/时间线文案。
5. 上传整个站点（排除 `_preview/`、`README.md`、`nginx/`）到服务器，执行 `sudo nginx -t && sudo systemctl reload nginx`，然后按下方“部署”验证。

## 本地预览

在本目录起一个静态服务器（不要直接双击 `index.html`，`fetch('releases.json')` 需要 HTTP）：

```powershell
python -m http.server 8080 --directory website
# 打开 http://127.0.0.1:8080/
```

需要预览更新/历史列表的筛选、详情折叠、复制按钮、Tabs 与视差时，请使用本地 HTTP，而不是 `file://`。

## 服务器部署（当前线上环境）

- 主机：`ubuntu@124.220.208.92`（SSH 密钥登录）
- 站点目录：`/var/www/mountain`（属主 `www-data`，目录 755 / 文件 644）
- Nginx 虚拟主机：`/etc/nginx/sites-available/mountain` → `/etc/nginx/sites-enabled/mountain`
- 域名 `mountain.dxinfeng.top` 的 A 记录指向 `124.220.208.92`。
- TLS：Let's Encrypt 证书（`CN=mountain.dxinfeng.top`，有效期 2026-12-18 至 2027-03-18），使用 **lego + TLS-ALPN-01** 签发。证书位于 `/etc/lego/certificates/mountain.dxinfeng.top.crt` 与 `.key`。
- 自动续期：`mountain-cert-renew.timer` 每天 03:17（随机延迟最多 2 小时）触发 `mountain-cert-renew.service`。脚本在证书剩余不足 30 天时临时停止 Nginx、运行 `lego renew --tls --no-random-sleep`，并由 `trap` 无论成败都重新启动 Nginx。日志：`/var/log/mountain-cert-renew.log`。
- 续期脚本与 unit 文件已归档在 `website/nginx/`，线上安装于 `/usr/local/sbin/mountain-renew-cert.sh` 和 `/etc/systemd/system/mountain-cert-renew.{service,timer}`。

### 重要：当前 HTTP 被上游阻断

2026-12-18 部署时确认：从公网访问 `http://mountain.dxinfeng.top/` 不会到达本服务器，而是被腾讯/DNSPod 的未备案或未接入阻断页拦截（`302 → https://dnspod.qcloud.com/static/webblock.html?d=mountain.dxinfeng.top`；海外节点由 TencentEdgeOne 返回 418 / 拦截页）。这导致 Let's Encrypt 的 HTTP-01 验证失败，因此证书改用可以直连源站 443 的 **TLS-ALPN-01** 签发，`https://mountain.dxinfeng.top/` 已正常验证可访问。

- 服务器本机请求 `curl -I -H 'Host: mountain.dxinfeng.top' http://127.0.0.1/` 能正常得到 `301 → https://mountain.dxinfeng.top/`，说明 80 端口 vhost 本身没问题；外部 HTTP 请求被上游拦截，服务器日志里看不到这些请求。
- 解除拦截需要在域名备案/接入服务商侧完成备案接入或等待同步（页面备案号是 `赣ICP备2025072789号-3`）。在此之前请使用 HTTPS 访问：`https://mountain.dxinfeng.top/`。
- 备案接入完成后，80→443 的跳转即可直接生效，现有配置无需修改。

### 首次部署/重建 vhost 的要点

```bash
# 1) 上传站点文件到临时目录并同步到 webroot
#    （本地先打包，排除 _preview、nginx、README.md）
ssh ubuntu@124.220.208.92 'rm -rf ~/mountain-deploy && mkdir -p ~/mountain-deploy'
scp mountain-site.tgz ubuntu@124.220.208.92:~/mountain-deploy/
ssh ubuntu@124.220.208.92 'tar -xzf ~/mountain-deploy/mountain-site.tgz -C ~/mountain-deploy && sudo mkdir -p /var/www/mountain && sudo rsync -a --delete --chown=www-data:www-data ~/mountain-deploy/ /var/www/mountain/'

# 2) 若证书尚未签发：安装 lego，在 443 端口空闲的窗口用 TLS-ALPN-01 签发
sudo apt-get install -y lego
sudo systemctl stop nginx
sudo lego --accept-tos --email admin@dxinfeng.top --domains mountain.dxinfeng.top \
  --tls --path /etc/lego run
sudo systemctl start nginx

# 3) 安装最终 vhost、续期脚本和 timer，并重载
sudo cp /path/to/mountain.dxinfeng.top.conf /etc/nginx/sites-available/mountain
sudo ln -sfn /etc/nginx/sites-available/mountain /etc/nginx/sites-enabled/mountain
sudo nginx -t && sudo systemctl reload nginx
sudo install -m 755 website/nginx/mountain-renew-cert.sh /usr/local/sbin/mountain-renew-cert.sh
sudo install -m 644 website/nginx/mountain-cert-renew.service /etc/systemd/system/mountain-cert-renew.service
sudo install -m 644 website/nginx/mountain-cert-renew.timer /etc/systemd/system/mountain-cert-renew.timer
sudo systemctl daemon-reload && sudo systemctl enable --now mountain-cert-renew.timer
```

`website/nginx/mountain.dxinfeng.top.conf` 已包含：80→443 跳转、HTTP/2、TLS、HSTS、CSP、gzip、HTML/JSON 不缓存、assets 7 天缓存、安装包 1 小时缓存、404 页面、禁止点文件访问，以及仅允许 GET/HEAD。Nginx 版本 1.28.3。续期脚本测试：`sudo env MOUNTAIN_FORCE_RENEW=1 MOUNTAIN_RENEW_DAYS=90 /usr/local/sbin/mountain-renew-cert.sh` 已实测可更新证书并恢复 Nginx。

### 部署后检查

```bash
curl -sI https://mountain.dxinfeng.top/ | head -20
curl -s https://mountain.dxinfeng.top/version.json
curl -sI https://mountain.dxinfeng.top/downloads/Mountain-Setup-2.0.0-x64.exe
curl -sI https://mountain.dxinfeng.top/downloads/archive/Mountain._1.3.0_x64-setup.exe
# 仅用于确认源站 80 vhost 的跳转（外部 HTTP 目前会被上游拦截）：
ssh ubuntu@124.220.208.92 "curl -sI -H 'Host: mountain.dxinfeng.top' http://127.0.0.1/ | head -4"
```

检查重点：

- HTTPS 证书有效；服务器本机 80 vhost 返回 301 到 HTTPS（公网 HTTP 的腾讯阻断见上节）；
- `/` 返回 200，页面包含 `赣ICP备2025072789号-3` 的备案链接；
- `/version.json` 与 `releases.json.current` 的版本号、URL、SHA-256 完全一致；
- 最新安装包与 7 个归档包均返回 200，`Content-Length` 与 `releases.json` 的 `size` 一致，下载后 `sha256sum` 与清单一致；
- 浏览器控制台无报错，`prefers-reduced-motion: reduce` 下不做滚动位移。

## 旧文件说明

- `assets/launcher-dark.webp` 为当前 WinUI 3 启动台截图；`launcher-light.webp`、`dock-light.webp` 保留给浅色主题内容/未来使用。
- `assets/settings-about.webp` 是当前版本“关于与更新”设置页截图；不要把 `ui-turn8-update-dialog.png`（v9.9.9 测试假版本）放到官网。
- 安装包未做代码签名，页面与 FAQ 已如实说明 SmartScreen 提示与 SHA-256 校验方法。
