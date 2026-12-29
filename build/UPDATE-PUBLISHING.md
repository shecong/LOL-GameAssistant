# 自动更新发布

先在 `build/Version.props` 提升版本号，然后双击仓库根目录的 `publish-update.bat`。需要 PowerShell 7、.NET 11 SDK 和 Inno Setup。

1. 选择架构。输入 `1` 打包 x64，`2` 打包 x86，`3` 同时打包两种架构。
2. 选择发布方式。按回车或输入 `1` 打包 VS 已发布的文件夹，输入 `2` 自动构建主程序并打包。如果找不到 VS 发布目录，按提示填写实际路径。
3. 打开输出目录中的 `发布结果.txt` 查看本次生成的 GitHub 附件和 IIS 上传路径。

Visual Studio 打开 `LOL-GameAssistant.slnx`，主项目为 `LOL-GameAssistant/LOL-GameGUI.csproj`。项目中的 `AssemblyName` 决定程序名 `sc助手.exe`，安装版与便携版的文件名由发布脚本设置。调整发布名称时请保留解决方案和项目文件的原名。

```text
26.1228.1/
  LOL-GameAssistant-win-x64.zip
  sc-assistant-setup-26.1228.1-win-x64.exe
  sc-assistant-setup-26.1228.1-win-x64.exe.sha256
  update-win-x64.json
  LOL-GameAssistant-win-x86.zip
  sc-assistant-setup-26.1228.1-win-x86.exe
  sc-assistant-setup-26.1228.1-win-x86.exe.sha256
  update-win-x86.json
  update.json
  发布结果.txt
  server/
    update.json
    v26.1228.1/
      win-x86/update.json
      win-x64/update.json
      … 各架构完整包、程序分包、OCR 资源、安装器及校验文件
```

玩家手动下载时选择对应架构的安装 EXE 或完整 ZIP。便携版包含运行环境和 OCR，安装器按需安装 .NET 桌面运行时。两种版本的入口都叫 `sc助手.exe`，Pengu 插件通过 Gitee 独立下载。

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

`all` 会检查 x64 和 x86，任一架构未就绪会在生成更新包前停止。如只需 IIS 文件，使用 `publish-update.bat all -Mode Build -ServerOnly`。
默认同时生成安装包。脚本会查找项目内的便携版、系统和当前用户安装的 Inno Setup 6/7 以及 PATH 中的 `ISCC.exe`。如果安装在其他位置，可用 `-InstallerCompilerPath` 指定完整路径。

有 E 盘时，默认从 `E:\releases\版本号\win-架构\publish` 读取 VS 发布文件，成品写入 `E:\release-assets\版本号`。没有 E 盘时，默认读取项目的 `LOL-GameAssistant\bin\publish\win-架构`，成品写入仓库的 `artifacts\release\版本号`。手动指定的 `-PublishDirectory`、`-PublishRoot` 和 `-OutputRoot` 优先。

VS 文件夹发布与日常运行请使用不同目录。可用仓库里的 `Windows-x64` / `Windows-x86` 发布配置，或把自己的 `FolderProfile` 指向独立暂存目录（例如 `bin\publish-staging\win-x64\`）。日常运行使用完整安装版，或将完整包解压到发布目录之外。打包和客户端准备更新时都会拒绝缺少下载源配置或基础换肤核心的包，避免旧清单中管理的文件被当成过期文件删除。
重建更新器需要对应架构的 MSVC 编译工具和 Windows SDK 库。构建脚本会遍历已安装的 VS/Build Tools 及 MSVC 版本，选择匹配的工具链。
双击 BAT 使用默认输出目录时，若同版本目录已经存在，会自动生成带时间和随机后缀的新目录，保留旧产物。命令行显式指定输出根目录时仍禁止覆盖。
`-RebuildUpdater -CheckOnly` 只检查编译环境；实际兼容性检查在构建后打包时执行。

## 安装版、便携版和 OCR 资源

GitHub 的 `update-win-架构.json` 仅指向完整 ZIP。IIS 的 `server/v版本号/win-架构/update.json` 保留 `schemaVersion = 1`、原顶层字段和完整 ZIP，并增加可选附件。以 x64 为例，x86 只替换架构名。

| 附件 | 清单位置 | 用途 |
| --- | --- | --- |
| `LOL-GameAssistant-win-x64.zip` | 顶层 `package` | 完整自包含便携包，含 OCR，供手动解压和原有自动更新使用 |
| `LOL-GameAssistant-win-x64-portable.zip` | `portableUpdate` | 自包含程序更新，省略 OCR |
| `LOL-GameAssistant-win-x64-fdd.zip` | `frameworkDependent` | 复用安装器的程序文件，省略运行时和 OCR，最低运行时版本来自 `installer/runtime-x64.json` |
| `LOL-GameAssistant-win-x64-ocr-1.1.0.zip` | `ocr` | 独立模型包，文件名中的版本来自 `build/OcrDependencies.props` |

手动安装请选择安装 EXE 或第一行的完整 ZIP。其余三个分包由新版客户端组合使用。安装版通过 Inno 卸载登记、安装路径和运行时识别。旧客户端首次升级仍用完整包，之后可重新识别原安装目录。无法确认运行时或本次未提供安装版分包时，改用自包含程序。没有扩展节点的旧清单仍按原协议下载。分包返回 404 时回退到完整 ZIP，校验失败时停止安装。

两个程序更新包都保留完整的 `update-files.txt`。客户端按目标清单逐一校验并复用 `Resources/OCR/<版本>/` 下的 `det.onnx`、`rec.onnx`、`cls.onnx` 和 `dict.txt`，版本变化、缺失或损坏时另取模型包。只有完整目录通过校验后才交给原生更新器。切勿直接把程序分包覆盖到安装目录。

构建时从 NuGet 提取模型。资源包 `1.1.0` 使用 PP-OCRv6 Tiny 的检测器、Small 的识别器和配套字典，以及 TextLineOrientation 的方向模型。三个 NuGet 模型包的版本由 `SimdPaddleOcrModelPackageVersion` 指定。改变模型组合时单独提升 `SimdPaddleOcrModelsVersion`，使用干净的发布目录。首装 EXE 和完整 ZIP 始终带模型。请保留已发布版本的完整清单和 OCR 附件，以便用户修复对应版本。复用旧内嵌模型的发布目录时只生成旧协议的完整更新 ZIP。

## 上线和兼容

1. 将 `server/v版本号/` 复制到 IIS 网站根目录。保留旧版本和独立换肤资源目录。确认两个架构的清单、完整 ZIP、安装器和分包都可下载，再用 `server/update.json` 替换网站根索引。单架构构建不能用于覆盖双架构的线上根索引。
2. 创建同版本的 GitHub Release，标签用 `v版本号`。按 `发布结果.txt` 上传版本目录根部各架构的完整 ZIP、`update-win-架构.json`、安装 EXE 和 `.sha256`。保留原名，服务器分包只需上传到 IIS。
3. 如需兼容只读取 `update.json` 的旧版 x64，可将 `update-win-x64.json` 复制一份并以 `update.json` 为附件名上传。版本目录根部的 `update.json` 只包含服务器索引和更新说明，请勿作为 GitHub 附件。极早期只接受 `LOL-GameGUI.exe` 的程序需手动安装一次完整包。
4. 助手优先读取分架构清单。只有清单返回 404 时才从 GitHub 同标签的发行信息中查找历史中文包名及 SHA-256。遇到缺少摘要、同架构候选重复或校验失败会停止。GitHub 更新采用完整自包含包，安装登记保留。服务器仍可在后续升级时选择安装版分包。
5. 模型修复优先使用已安装版本的服务器 OCR 分包。服务器不可达时，新版可以从同版本 GitHub 便携包只提取所需模型，并对照本地文件清单逐个校验。请保留已发布版本的服务器目录。

需要整理历史平铺成品时，可用 `tools/prepare-server-release.ps1 -AssetDirectory <旧成品目录>`。脚本会检查包大小及 SHA-256，默认输出到 `server`。传入已完成的 BAT 版本目录时直接复用 `server`，也可读取曾使用 `服务器更新` 的历史目录。

脚本回归检查可按需运行 `tools/tests/UpdatePublishing.Tests.ps1` 和 `tools/tests/ServerReleaseLayout.Tests.ps1`。
