# 自动更新发布

入口仍为仓库根目录 `publish-update.bat`，需 PowerShell 7。版本号统一读取 `build/Version.props`。

## 多版本更新说明

每次发布在 `build/release-notes/` 新增与版本号同名的 UTF-8 文件（例如 `26.1212.1.txt`），保留旧文件。两种发布脚本都会把不高于发布版本的说明按版本号从新到旧写入根索引的 `releaseHistory` 数组，每项包含 `version` 和 `notes`。旧客户端通过 `releaseNotes` 读取当前版本说明，新客户端优先展示列表。空文件跳过；没有本版说明时仍显示历史。无需下载旧索引。

`-ReleaseNotesFile` 仅覆盖本次发布的当前版本说明。要在以后保留该说明，请将它存入上述目录。索引超过 64 KB 时从最旧版本开始整段舍弃；当前版本单独超限则停止发布。

```powershell
# 检查构建环境和现成更新器，不生成发布包
.\publish-update.bat x64 -Mode Build -CheckOnly
# 自动构建主程序并生成更新包和安装包（默认 E:\release-assets\版本号）
.\publish-update.bat x64 -Mode Build
# 生成 x64 和 x86 的 ZIP、更新清单及安装 EXE
.\publish-update.bat all -Mode Build
# 打包 VS 已发布到干净目录的主程序
.\publish-update.bat x64 -PublishDirectory 'E:\releases\版本号\win-x64\publish'
# 更新器源码或程序入口名变更后，重新构建对应架构的更新器
.\publish-update.bat x86 -Mode Build -RebuildUpdater
```

`all` 会检查 x64 和 x86，任一架构未就绪会在生成更新包前停止。双击 BAT 时，菜单选项 `3` 同时打包这两种架构。
默认同时生成安装包。编译器可通过 `-InstallerCompilerPath` 指定。只生成 ZIP 和更新清单时使用 `-SkipInstaller`。

VS 文件夹发布与日常运行请使用不同目录。可用仓库里的 `Windows-x64` / `Windows-x86` 发布配置，或把自己的 `FolderProfile` 指向独立暂存目录（例如 `bin\publish-staging\win-x64\`）。日常运行使用完整安装版，或将完整包解压到发布目录之外。打包和客户端准备更新时都会拒绝缺少下载源配置或基础换肤核心的包，避免旧清单中管理的文件被当成过期文件删除。
重建更新器需要对应架构的 MSVC 编译工具和 Windows SDK 库。构建脚本会遍历已安装的 VS/Build Tools 及 MSVC 版本，选择匹配的工具链。
双击 BAT 使用默认输出目录时，若同版本目录已经存在，会自动生成带时间和随机后缀的新目录，保留旧产物。命令行显式指定输出根目录时仍禁止覆盖。
`-RebuildUpdater -CheckOnly` 只检查编译环境；实际兼容性检查在构建后打包时执行。

## 程序改名的影响

- 当前主程序是 `sc助手.exe`，更新配置的 `entryExecutable`、客户端校验和原生更新器必须一致。仅手动重命名旧 EXE 不足以完成迁移。
- 打包脚本读取项目的 `AssemblyName` 并核对当前协议入口，还会检查所复用更新器中是否包含当前入口名称，拦截仍只接受 `LOL-GameGUI.exe` 的旧更新器。
- 本机 `E:\release-assets\26.1025.1` 的 x86 ZIP 包含旧更新器。重建更新器后，使用新的输出目录重新打包。
- 改名前、只接受 `LOL-GameGUI.exe` 的客户端无法直接安装新入口包，需要下载一次完整包并运行 `sc助手.exe`。新包附带的新更新器不能修复旧客户端首次迁移，因为安装任务使用的是本机旧更新器的副本。
- 客户端按协议名称查找 ZIP 附件 `LOL-GameAssistant-win-x64.zip` 和 `LOL-GameAssistant-win-x86.zip`。

## 上传顺序

IIS：将 ZIP 和对应的 `update-win-*.json` 上传到 `v版本号/win-架构/`，在服务器把完整配置命名为 `update.json`。所有架构验证后，最后上传输出根目录的 `update.json` 版本索引。

GitHub：ZIP 和 `update-win-*.json` 作为对应版本 Release 附件上传。旧 x64 清单文件名兼容可另外复制完整的 `update-win-x64.json` 为 `update.json`；这仅兼容清单名称，不能解决 EXE 改名迁移。不要上传根目录的版本索引来代替完整清单。

`sc-assistant-setup-<版本>-win-<架构>.exe` 与对应的 `.sha256` 文件可以放到 IIS 同架构目录，也可以作为 GitHub Release 附件。用户首次安装使用 EXE，已安装的程序通过服务器或 GitHub 下载同架构的更新 ZIP。

脚本回归检查：`pwsh -NoProfile -File tools/tests/UpdatePublishing.Tests.ps1`。
