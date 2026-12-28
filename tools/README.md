# 工具目录

从仓库根目录运行已有命令。旧脚本入口保留在 `tools/`，下面的子目录存放对应实现。

| 目录 | 用途 |
| --- | --- |
| [publishing](publishing/) | 程序更新、安装包、文件换肤资源包和手机端部署包 |
| [resources](resources/) | 应用图标、界面语言、增幅词条、英雄名称和皮肤资源 |
| [diagnostics](diagnostics/) | 商店与资源诊断、运行记录采集 |
| [tests](tests/) | 发布流程的脚本测试 |
| [vendor/python-deps](vendor/python-deps/) | 现有工具使用的固定版本 Python 依赖 |

## 入口与维护

- 双击仓库根目录的 `publish-update.bat`，先选架构，再选打包 VS 发布目录或自动构建。版本目录下的 `发布结果.txt` 列出 GitHub 附件，`server/` 用于 IIS。[查看发布说明](../build/UPDATE-PUBLISHING.md)
- `publish-update-menu.ps1` 和 `prepare-server-release.ps1` 直接使用 `publishing/` 中的发布逻辑。版本说明仍读取 `build/release-notes/`。
- 手机端仍从 `tools/publish-companion.ps1` 进入，读取 HBuilderX 输出的 `LOL-Mobile/unpackage/dist/build/h5`。HTTPS 部署工具位于 [companion-https](companion-https/)。
- 桌面项目直接打包的 `build-skin-packs-fast.py` 和需要特定工作目录的原生工具保留原路径。
- 修改脚本逻辑时编辑子目录中的实现。变更 PowerShell 参数时也要同步旧入口的参数声明，保留命名参数、别名和开关的传递方式。
