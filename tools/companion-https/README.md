# Windows 公网 IP 证书与手机伴侣

适用于公网 IP 为 `159.75.148.241` 的 Windows x64 服务器。安装程序需要 .NET Framework 4.7.2 或更新版本。中转服务包含独立 .NET 运行时。首次安装前确认 TCP 443 可从公网直达服务器，且服务器能访问 Let's Encrypt。云安全组与系统防火墙需要允许 TCP 443 入站，5088 不对公网开放。

| 入口 | 用途 |
| --- | --- |
| `http://159.75.148.241/` | 原 IIS 官网、更新和静态资源，保留原配置 |
| `http://159.75.148.241:5000` | 原休息室和 HTTP API，保持原进程运行 |
| `https://159.75.148.241` | 新的电脑和 App 基地址，浏览器访问根路径会转到手机页 |
| `https://159.75.148.241/companion/` | 手机网页 |
| `wss://159.75.148.241/hubs/companion` | 私有设备通道 |
| `http://127.0.0.1:5088` | 独立中转，仅回环监听 |

## 安装和状态

只在该服务器打开 `SC-Companion-HTTPS-Setup.exe`。核对目标 IP 后点击「安装并申请证书」。安装程序检查端口、服务名和安装目录，遇到冲突停止，不接管已有服务。签发方会验证公网 IP，并将证书收录到公开透明度日志。

两项服务以独立虚拟账户运行，开机自动启动。再次打开安装包只读显示服务和证书状态。关闭安装窗口、断开远程桌面均不影响后台续期。不要频繁重装或清空证书目录。

- `SCCompanionHttps` 运行 Caddy，使用 [Let's Encrypt 短期 IP 证书](https://letsencrypt.org/2026/01/15/6day-and-ip-general-availability)和 [TLS-ALPN-01](https://letsencrypt.org/docs/challenge-types/#tls-alpn-01) 验证。Caddy 在后台自动申请、更新并加载证书。验证和续期始终依赖公网 TCP 443，不能在前面放置终止 TLS 的代理。
- `SCCompanionRelay` 运行独立手机中转。它与旧 API 使用不同的数据库。后续只在这一个实例中维护手机绑定，不要将同一条配对连接分流到另一个进程。

## 维护

安装根目录为 `C:\Program Files\SCCompanion`。更新前保留整个 `https\state`（含账号密钥和证书）与 `relay\state`（含设备库）。备份数据库前先停中转或使用 SQLite 在线备份。密钥与数据库备份应限制访问，禁止放入 IIS 站点或分享给其他人。

| 情况 | 处理方式 |
| --- | --- |
| 一直等待签发 | 查看 `https\state\caddy.log` 的最新错误。连接超时应检查云防火墙、系统防火墙和公网 TCP 443 转发。收到限流提示请等待服务按签发方要求重试 |
| 页面提示 502 | 在服务管理器检查 `SCCompanionRelay`，确认 5088 仅供该服务在本机使用 |
| 更新网页 | 用 H5 发行目录的内容更新 `relay\wwwroot\companion`，保留 `relay\state`。先传入新资源，最后替换入口文件 |
| 更新中转 | 仅停止 `SCCompanionRelay`，备份后替换 `relay` 中的程序和配套文件，保留原数据库，再启动该服务 |
| 停用新入口 | 在服务管理器先停止 `SCCompanionHttps`，再停止 `SCCompanionRelay`，将二者启动类型设为手动。旧站点与旧 API 无需更改。停用期间不会续期 |

## 从源码生成安装包

在开发电脑用 HBuilderX 发行 H5 至 `LOL-Mobile/unpackage/dist/build/h5`。使用 .NET 11 SDK 与 Windows 自带的 .NET Framework 编译器，在仓库根目录执行 `./tools/companion-https/build.ps1`。脚本按 [Caddy 官方发行包](https://github.com/caddyserver/caddy/releases/tag/v2.11.9) 的 SHA512 校验 Windows x64 组件，并创建 `.artifacts/companion-https/<批次>/installer/SC-Companion-HTTPS-Setup.exe`。编译过程不启动服务或申请证书。
