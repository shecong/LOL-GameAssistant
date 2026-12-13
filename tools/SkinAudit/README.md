# 版本化本地皮肤包

助手「游戏外换肤 → 资源管理」中生成。使用当前安装的资源索引和同一资源目录的工具，再从本机客户端 default-assets*.wad 读取 skins.json 补充当前英雄的新条目。无需启动游戏。旧包、原始索引和游戏安装目录不改写。

命令行（在仓库根目录运行）：

- `dotnet run --project tools/SkinAudit -c Release -- Annie`：仅检查并生成安妮，输出到独立目录，不发布。
- `dotnet run --project tools/SkinAudit -c Release -- --publish`：全量核对并发布。带 `--force` 忽略缓存；Ctrl+C 停止，不切换当前库。常规更新复验已完成项，重试未通过项。
- `dotnet run --project tools/SkinAudit -c Release -- --rollback`：切换上一个版本。首次发布后回退到原资源模式。切换后刷新助手目录。退出对局再切换。

结果：%LOCALAPPDATA%\LOL-GameAssistant\Cslol\verified-packs\时间戳。selection.json 指向完整版本。catalog.json 只列入通过项；manifest.json 是输入快照。每个英雄的 relations.json 列出该版本 WAD 的 SHA256、候选角色、未识别槽位。report.json、quarantine.json、review.tsv 分别为全量、隔离及可读报告。training.tsv 是人工验收清单，不会自动判定实机通过。可选的上级 history-paths.json 是从既有历史样本解析出的路径参照，键为 英雄:编号，值为路径数组。

校验范围：PROP 记录边界、直接链接路径、主键与特效表键、历史路径差异、压缩块校验值、解压字节复核。每个英雄首次新包用 mod-tools 建立临时覆盖层，后续包用助手 WadPatcher 在该副本合并并逐项复读；不是每包独立启动游戏。离线通过不代表所有模型、粒子、动态形态或声音经过实测。旧 variant、形态、未解析引用等均不按文件名猜配。未通过项不出现在新版普通选择目录。非默认槽位导出仍是独立的原有路径，不属于本次验证。
