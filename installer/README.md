# sc助手 Windows 安装版

双击安装 EXE，在向导开始时选择简体中文或 English。版权页随安装语言切换。默认目录为 `C:\Program Files\sc助手`，可在目录页修改。首次安装时，创建桌面快捷方式和安装完成后启动默认勾选，可手动取消。开始菜单和 Windows 卸载入口由安装程序创建。

安装包文件名为 `sc-assistant-setup-版本号-win-x86.exe` 和 `sc-assistant-setup-版本号-win-x64.exe`。它会检测对应架构的 .NET 11 Desktop Runtime。缺少时，从微软下载并校验运行时安装器。游戏外换肤的大型资源在程序内下载或导入。

重新运行安装包可覆盖安装到原目录。应用内更新共用服务器和 GitHub 下载源。通过服务器下载时，检测到当前目录的安装登记和兼容的 .NET 桌面运行时后，助手优先使用同架构的安装版更新包。无法确认时使用自包含包。安装程序自带 OCR 模型，日常更新复用校验通过的本地模型。设置和已下载资源由程序保存在原有位置。卸载会移除安装程序记录的文件和快捷方式，保留用户数据及系统运行时。

## 重新构建

在仓库根目录运行以下命令。

```powershell
pwsh -File tools/build-installer.ps1
pwsh -File tools/build-installer.ps1 -Runtime win-x86
.\publish-update.bat all -Mode Build
```

构建脚本读取 `build/Version.props`，发布所选架构的依赖框架版并调用 Inno Setup 编译。需要 .NET 11 SDK 和 Inno Setup 6.7 或兼容的编译器。单独构建安装包时可用 `-CompilerPath` 指定 `ISCC.exe`，用 `-OutputDirectory` 指定输出目录。通过发布 BAT 构建时，安装包和 ZIP 会输出到同一个版本目录。

单独构建的默认产物位于 `.artifacts/installers/<版本>/<架构>/`，包含安装 EXE 和 SHA-256 文件。运行时下载信息在 `installer/runtime-*.json`，更新时应同步替换版本、微软下载地址及校验值。

## GitHub 与服务器目录

双击 `publish-update.bat`，先选架构（1 为 x64，2 为 x86，3 为两者），再选发布方式（回车或 1 为打包 VS 发布目录，2 为自动构建）。

| 目录 | 发布内容 |
| --- | --- |
| 版本目录根部 | 按 `发布结果.txt` 将各架构的完整 ZIP、`update-win-*.json`、安装 EXE 和 `.sha256` 上传到 GitHub Release |
| `server` | IIS 使用的分架构清单、完整包、程序更新包、OCR 分包、安装 EXE 和校验文件，以及根索引 |

IIS 先上传两个架构的版本目录，最后覆盖根目录 `update.json`。请勿将服务器根索引上传到 GitHub。原安装目录和卸载登记保留，安装器 AppId 和 `sc助手.exe` 入口不变。

版本号、发布顺序、旧版更新与历史平铺成品的整理方式见[自动更新发布](../build/UPDATE-PUBLISHING.md)。
