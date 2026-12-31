# 自动更新发布

先在 `build/Version.props` 提升版本号，然后双击仓库根目录的 `publish-update.bat`。需要 PowerShell 7、.NET 11 SDK 和 Inno Setup。

先打包再创建正式版标签。打包时会核对本地三段版本标签和更新说明，版本须高于已有正式版标签，且不能低于已有说明中的最高版本。脚本不会联网读取 GitHub 或服务器版本。没有 Git 元数据时只核对本地说明。

从 26.1231.1 开始，更新器使用安装目录锁和带校验值的回滚日志。首次打包时请重建对应架构的原生更新器。升级前如有旧版未完成的事务，先用原版更新器恢复，或将完整包安装到新目录。不要把旧版日志移入新安装目录。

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
      … 各架构的完整便携包，以及可选的安装器、校验文件和安装版更新附件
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
# 只发布便携版，每个架构一个含运行时和 OCR 的完整 ZIP，无需 Inno Setup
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

便携版按架构只生成一个完整 ZIP，手动下载和自动更新使用同一份文件。使用 `publish-update.bat all -Mode Build -SkipInstaller` 即可生成 x86、x64 两份便携包及更新清单。直接调用 `tools/publishing/publish-update.ps1` 时，省略 `-BuildInstaller` 即可仅生成便携版。

GitHub 和 IIS 的便携版清单都使用顶层 `package`。同时构建安装版时，IIS 才额外提供安装版更新所需的两个附件。以 x64 为例，x86 只替换架构名。

| 附件 | 清单位置 | 用途 |
| --- | --- | --- |
| `LOL-GameAssistant-win-x64.zip` | 顶层 `package` | 便携版完整包，含程序、更新器、运行时和 OCR，供手动解压及自动更新使用 |
| `LOL-GameAssistant-win-x64-fdd.zip` | `frameworkDependent` | 复用安装器的程序文件，省略运行时和 OCR，最低运行时版本来自 `installer/runtime-x64.json` |
| `LOL-GameAssistant-win-x64-ocr-1.1.0.zip` | `ocr` | 独立模型包，文件名中的版本来自 `build/OcrDependencies.props` |

手动安装请选择安装 EXE 或第一行的完整 ZIP。便携版更新始终下载完整 ZIP，无需额外下载或拼接模型。安装版通过 Inno 卸载登记、安装路径和运行时识别。无法确认运行时、没有安装版更新附件或附件返回 404 时，改用完整 ZIP。文件校验失败时停止安装。

完整 ZIP 和安装版程序更新包均保留各自的 `update-files.txt`。安装版使用程序分包时，按目标清单校验并复用 `Resources/OCR/<版本>/` 下的 `det.onnx`、`rec.onnx`、`cls.onnx` 和 `dict.txt`，版本变化、缺失或损坏时另取模型包。只有完整目录通过校验后才交给原生更新器。切勿直接把安装版程序分包覆盖到安装目录。

构建时从 NuGet 提取模型。资源包 `1.1.0` 使用 PP-OCRv6 Tiny 的检测器、Small 的识别器和配套字典，以及 TextLineOrientation 的方向模型。三个 NuGet 模型包的版本由 `SimdPaddleOcrModelPackageVersion` 指定。改变模型组合时单独提升 `build/OcrDependencies.props` 中的 `SimdPaddleOcrModelsVersion`，使用干净的发布目录。请保留已发布版本的完整清单和 OCR 附件，以便用户修复对应版本。

首装 EXE 和完整 ZIP 都必须带外置模型。发布目录的 `Resources/OCR` 下只能有一个与配置一致的规范三段版本目录，目录内必须恰好有上述四个非空文件。缺少模型、残留其他版本目录或混入旧模型 DLL 时，请重新发布到干净目录。菜单预检和直接打包都会拒绝仅有旧版内嵌模型的目录。

## 上线和兼容

1. 将 `server/v版本号/` 复制到 IIS 网站根目录。保留旧版本和独立换肤资源目录。确认两个架构的清单、完整 ZIP、安装器和分包都可下载，再用 `server/update.json` 替换网站根索引。单架构构建不能用于覆盖双架构的线上根索引。
2. 创建同版本的 GitHub Release，标签用 `v版本号`。按 `发布结果.txt` 上传版本目录根部各架构的完整 ZIP、`update-win-架构.json`、安装 EXE 和 `.sha256`。保留原名，服务器分包只需上传到 IIS。
3. 如需兼容只读取 `update.json` 的旧版 x64，可将 `update-win-x64.json` 复制一份并以 `update.json` 为附件名上传。版本目录根部的 `update.json` 只包含服务器索引和更新说明，请勿作为 GitHub 附件。极早期只接受 `LOL-GameGUI.exe` 的程序需手动安装一次完整包。
4. 助手优先读取分架构清单。只有清单返回 404 时才从 GitHub 同标签的发行信息中查找历史中文包名及 SHA-256。遇到缺少摘要、同架构候选重复或校验失败会停止。GitHub 更新采用完整自包含包，安装登记保留。服务器仍可在后续升级时选择安装版分包。
5. 手动修复 OCR 时，若服务器只发布便携版，客户端会下载同版本完整 ZIP，仅提取并校验所需模型。服务器提供同版本独立模型时可直接使用该附件。服务器不可达时可从 GitHub 同版本便携包恢复。请保留已发布版本的服务器目录。

需要整理历史平铺成品时，可用 `tools/prepare-server-release.ps1 -AssetDirectory <旧成品目录>`。脚本会检查包大小及 SHA-256，默认输出到 `server`。传入已完成的 BAT 版本目录时直接复用 `server`，也可读取曾使用 `服务器更新` 的历史目录。

独立导出会在写入前检查目标目录的现有版本、架构和分包。已有双架构时，升级根索引必须同时提供两个架构。同版本补传不能用仅含完整包的清单覆盖已有分包清单。含旧便携分包的成品请重新打包到新目录。`prepare-server-release.ps1` 的 `-SkipInstaller` 仅跳过复制安装 EXE，不会改写现有更新清单。

脚本回归检查可按需运行 `tools/tests/UpdatePublishing.Tests.ps1` 和 `tools/tests/ServerReleaseLayout.Tests.ps1`。
