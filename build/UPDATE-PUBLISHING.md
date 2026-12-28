# 自动更新发布

双击仓库根目录的 `publish-update.bat`，按回车或选 1，自动构建两个架构。需要 PowerShell 7、.NET 11 SDK 和 Inno Setup。统一在 `build/Version.props` 提升版本号，已发布版本不能复用。

Visual Studio 打开 `LOL-GameAssistant.slnx`，主项目为 `LOL-GameAssistant/LOL-GameGUI.csproj`。项目中的 `AssemblyName` 决定程序名 `sc助手.exe`，安装版与便携版的文件名由发布脚本设置。调整发布名称时请保留解决方案和项目文件的原名。

```text
26.1226.2/
  用户下载/
    sc助手-x86-安装版.exe
    sc助手-x86-便携版.zip
    sc助手-x64-安装版.exe
    sc助手-x64-便携版.zip
  服务器更新/
    update.json
    v26.1226.2/
      win-x86/update.json
      win-x64/update.json
      … 各架构完整包、程序分包、OCR 资源、安装器及校验文件
```

公开下载页、GitHub Release 和群分享都只用 `用户下载` 中的四个文件。便携版包含运行环境和 OCR，安装器按需安装 .NET 桌面运行时。两种版本的入口都叫 `sc助手.exe`，Pengu 插件通过 Gitee 独立下载。

## 多版本更新说明

每次发布在 `build/release-notes/` 新增与版本号同名的 UTF-8 文件（例如 `26.1212.1.txt`），保留旧文件。两种发布脚本都会把不高于发布版本的说明按版本号从新到旧写入根索引的 `releaseHistory` 数组，每项包含 `version` 和 `notes`。旧客户端通过 `releaseNotes` 读取当前版本说明，新客户端优先展示列表。空文件跳过；没有本版说明时仍显示历史。无需下载旧索引。

`-ReleaseNotesFile` 仅覆盖本次发布的当前版本说明。要在以后保留该说明，请将它存入上述目录。索引超过 64 KB 时从最旧版本开始整段舍弃；当前版本单独超限则停止发布。

```powershell
# 检查构建环境和现成更新器，不生成发布包
.\publish-update.bat x64 -Mode Build -CheckOnly
# 自动构建主程序并生成更新包和安装包
.\publish-update.bat x64 -Mode Build
# 生成 x64 和 x86 的 ZIP、更新清单及安装 EXE
.\publish-update.bat all -Mode Build
# 打包 VS 已发布到干净目录的主程序
.\publish-update.bat x64 -PublishDirectory 'E:\releases\版本号\win-x64\publish'
# Inno Setup 安装在自定义目录时，指定编译器的完整路径
.\publish-update.bat x64 -Mode Build -InstallerCompilerPath 'D:\Tools\Inno Setup 6\ISCC.exe'
# 跳过安装版 EXE 和安装版专用更新 ZIP，无需 Inno Setup
.\publish-update.bat x64 -Mode Build -SkipInstaller
# 更新器源码或程序入口名变更后，重新构建对应架构的更新器
.\publish-update.bat x86 -Mode Build -RebuildUpdater
```

`all` 会检查 x64 和 x86，任一架构未就绪会在生成更新包前停止。双击 BAT 时，选项 2 只构建 x86，3 只构建 x64，4 只生成服务器更新目录。命令行 `all -Mode Build -ServerOnly` 对应选项 4。
默认同时生成安装包。脚本会查找项目内的便携版、系统和当前用户安装的 Inno Setup 6/7 以及 PATH 中的 `ISCC.exe`。如果安装在其他位置，可用 `-InstallerCompilerPath` 指定完整路径。

使用命令行 Existing 模式且有 E 盘时，默认从 `E:\releases\版本号\win-架构\publish` 读取 VS 发布文件，成品写入 `E:\release-assets\版本号`。没有 E 盘时，默认读取项目的 `LOL-GameAssistant\bin\publish\win-架构`，成品写入仓库的 `artifacts\release\版本号`。手动指定的 `-PublishDirectory`、`-PublishRoot` 和 `-OutputRoot` 优先。

VS 文件夹发布与日常运行请使用不同目录。可用仓库里的 `Windows-x64` / `Windows-x86` 发布配置，或把自己的 `FolderProfile` 指向独立暂存目录（例如 `bin\publish-staging\win-x64\`）。日常运行使用完整安装版，或将完整包解压到发布目录之外。打包和客户端准备更新时都会拒绝缺少下载源配置或基础换肤核心的包，避免旧清单中管理的文件被当成过期文件删除。
重建更新器需要对应架构的 MSVC 编译工具和 Windows SDK 库。构建脚本会遍历已安装的 VS/Build Tools 及 MSVC 版本，选择匹配的工具链。
双击 BAT 使用默认输出目录时，若同版本目录已经存在，会自动生成带时间和随机后缀的新目录，保留旧产物。命令行显式指定输出根目录时仍禁止覆盖。
`-RebuildUpdater -CheckOnly` 只检查编译环境；实际兼容性检查在构建后打包时执行。

## 安装版、便携版和 OCR 资源

沿用 `publish-update.bat all -Mode Build` 即可。每个架构的清单保留 `schemaVersion = 1`、原顶层字段和完整 ZIP，并增加可选附件。以 x64 为例，x86 只替换架构名。

| 附件 | 清单位置 | 用途 |
| --- | --- | --- |
| `LOL-GameAssistant-win-x64.zip` | 顶层 `package` | 完整自包含便携包，含 OCR，供手动解压和原有自动更新使用 |
| `LOL-GameAssistant-win-x64-portable.zip` | `portableUpdate` | 自包含程序更新，省略 OCR |
| `LOL-GameAssistant-win-x64-fdd.zip` | `frameworkDependent` | 复用安装器的程序文件，省略运行时和 OCR，最低运行时版本来自 `installer/runtime-x64.json` |
| `LOL-GameAssistant-win-x64-ocr-1.0.0.zip` | `ocr` | 独立模型包，文件名中的版本来自 `build/OcrDependencies.props` |

手动安装请选择安装 EXE 或第一行的完整 ZIP。其余三个分包由新版客户端组合使用。安装版通过 Inno 卸载登记、安装路径和运行时识别。旧客户端首次升级仍用完整包，之后可重新识别原安装目录。无法确认运行时或本次未提供安装版分包时，改用自包含程序。没有扩展节点的旧清单仍按原协议下载。分包返回 404 时回退到完整 ZIP，校验失败时停止安装。

两个程序更新包都保留完整的 `update-files.txt`。客户端按目标清单逐一校验并复用 `Resources/OCR/<版本>/` 下的 `det.onnx`、`rec.onnx`、`cls.onnx` 和 `dict.txt`，版本变化、缺失或损坏时另取模型包。只有完整目录通过校验后才交给原生更新器。切勿直接把程序分包覆盖到安装目录。

构建从 NuGet 模型包提取原始文件，无需手工下载模型。更换模型版本时使用干净的发布目录。首装 EXE 和完整 ZIP 始终带模型。请保留已发布版本的完整清单和 OCR 附件，以便用户修复对应版本。复用旧内嵌模型的发布目录时只生成旧协议的完整更新 ZIP。

## 上线和兼容

1. 将 `服务器更新/v版本号/` 复制到 IIS 网站根目录。保留旧版本和独立换肤资源目录。确认两个架构的 `update.json`、完整 ZIP、安装器和清单列出的分包都可下载，再替换网站根目录的 `update.json`。单架构构建不能用于覆盖双架构的线上根索引。
2. 创建同版本的 GitHub Release，标签用 `v版本号`。只上传 `用户下载` 下的四个文件，保持原名。更新说明提醒旧版用户先选「服务器下载」。无需额外上传清单、哈希和 OCR 包，也无需修改历史发行。
3. 旧版的服务器下载继续使用 `v版本号/win-架构/update.json`、英文包名以及 `sc助手.exe`。保留安装器 AppId、原安装目录登记和原生更新器入口。旧客户端固定查找 GitHub 同标签下的 `update-win-架构.json` 和英文 ZIP，无法从只有四个新附件的 GitHub 发行直接升级。极早期只接受 `LOL-GameGUI.exe` 的程序需手动安装一次完整包。
4. 新版使用 GitHub 下载时，优先读取历史发行清单，兼容 x64 的 `update.json`。只有清单返回 404 时才从 [GitHub 指定标签的发行信息](https://docs.github.com/en/rest/releases/releases#get-a-release-by-tag-name) 读取当前架构完整 ZIP 的文件名、大小和 SHA-256。遇到缺少摘要、同架构候选重复或校验失败会停止。GitHub 更新采用完整自包含包，安装登记保留。服务器仍可在后续升级时选择安装版分包。
5. 模型修复优先使用已安装版本的服务器 OCR 分包。服务器不可达时，新版可以从同版本 GitHub 便携包只提取所需模型，并对照本地文件清单逐个校验。请保留已发布版本的服务器目录。

需要整理历史平铺成品时，可用 `tools/prepare-server-release.ps1 -AssetDirectory <旧成品目录>`。脚本会检查包大小及 SHA-256，保留旧版默认输出目录 `server`。传入新版版本目录时直接复用已生成的 `服务器更新`。

脚本回归检查可按需运行 `tools/tests/UpdatePublishing.Tests.ps1` 和 `tools/tests/ServerReleaseLayout.Tests.ps1`。
