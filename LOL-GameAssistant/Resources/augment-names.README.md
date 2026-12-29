# 强化中文名数据

`augment-names.json` 最初在 2026-09-24 生成，现保存强化 ID、中文名、英文名、稀有度和可用的图标地址。程序把它嵌入发布包，断网时仍可识别卡片并显示历史增幅。

- 海克斯大乱斗的[中文表](https://hextech.dtodo.cn/data/aram-mayhem-augments.zh_cn.json)与[英文表](https://hextech.dtodo.cn/data/aram-mayhem-augments.en_us.json)按 `id` 关联。对照两种语言的内部 `name`、`rarity` 和 `enabled` 一致后，读取各自的 `displayName`。上游的 `name` 是内部代号，`iconSmall` 与 `iconLarge` 是文件名。
- 斗魂竞技场：<https://raw.communitydragon.org/latest/cdragon/arena/zh_cn.json> 的 `id` / `name` / `iconSmall`。

新赛季出现未知 ID 时，更新这个映射文件即可；界面会对未知 ID 显示编号。

本次核对的海克斯大乱斗源表有 275 项，其中 265 项启用。离线表补入单曲红人（3060）、登峰造极境（3159）、史莱姆时间（3262）、超坚定风采（3263）、秘术卫士（3264）和坚不可破（3265），同步记录稀有度与简短效果说明。保留先前的 13 项历史海克斯名称和所有竞技场条目。

按[英文源表](https://aramgg.com/data/aram-mayhem-augments.en_us.json)补齐 72 个英文显示名，校正 9 项大小写或标点。1343、1361 使用当前英文名，OCR 兼容旧版 `Quest:` 前缀。

[ARAMKit 16.24 的排行榜](https://data.aramkit.com/data/16.24-20261225-eb63a9af5022/stats/all/augment-rankings.json)有 235 项，[中文资源表](https://data.aramkit.com/resources/16.24-19bc5a6bb36d/zh-CN/resources/augments.json)和[英文资源表](https://data.aramkit.com/resources/16.24-19bc5a6bb36d/en-US/resources/augments.json)各有 241 项。其中 237 项与中文源表重合，另外补入重型（3170）、力量（3171）、鞭挞（3172）、厄运（3173）的名称、稀有度和说明。资源表收录不代表有排行样本，不补造胜率。离线海克斯表合计 292 项，包括 13 项历史记录。OCR 区分「罪恶快感」和「罪恶快感！」，保留「邦！」的感叹号，忽略只有标点的读数。

2026-10-31 已与海克斯大乱斗数据源核对并同步：源表共 282 条，比内置旧表新增 35 条（ID 3004–3163 中的部分条目），无已有名称变更，并补齐 31 个已有条目缺失的稀有度。合并后名称表共 507 条，保留竞技场及历史 ID；新增条目同时保存真实稀有度，供 OCR 名称匹配和推荐分组使用。源表未提供可直接使用的图标 URL 或英文显示名，新增条目不猜测这些字段。

在仓库根目录运行 `node tools/sync-mayhem-augments.mjs --check` 检查上游差异（有差异时退出码为 1），去掉 `--check` 同步名称、稀有度及说明。更新前会校验全部条目，不删除历史 ID。此脚本用于更新发布包的内置兜底资源。

程序运行时也会自动更新海克斯大乱斗对照表：启动后后台检查，成功后每 6 小时复查，失败后 5 分钟重试；扫描卡片和读取增幅推荐前也会复用同一检查任务及检查间隔。上游支持 ETag 时发送 `If-None-Match`，收到 304 则沿用本地版本；否则下载并以 SHA-256 内容摘要判断版本变化。无需匹配游戏补丁号，因为上游未提供独立的补丁版本字段。

校验完整的 ID、名称、稀有度及说明后，更新立即用于后续扫描、校正列表、推荐与战绩查询。历史内置 ID、英文名和已有图标地址保留。缓存原子写入 `%LOCALAPPDATA%/LOL-GameAssistant/mayhem-augments-cache.json`，下次启动先验证摘要并读取缓存。网络失败、内容不合法或缓存损坏时继续使用有效缓存或内置表；磁盘不可写时仍可使用本次下载的内存版本。最多接受 4 MiB、至少 200 条的上游表，防止错误响应覆盖有效数据。更新状态可在运行诊断的“增幅对照表”查看。安装支持此功能的新程序后，后续对照表更新无需重新编译或重启。

`augment-descriptions.json` 在 2026-10-06 从上述海克斯大乱斗数据源的 `description` 字段生成，保存 247 条中文作用说明，并嵌入发布包。优先使用说明字段，避免将需要局内动态参数的 tooltip 当作确定数值显示。详情窗口将游戏富文本标签转换为普通文本；新版本更新名称时也应同步更新说明文件。

2026-10-31 同步后有 282 条说明。本次补入 10 条，共 292 条。两站去重后收录的 279 个 ID 均有本地说明。说明是离线摘要，实际效果以游戏内显示为准。装备名称、说明及图标另从当前 LCU 客户端的 `/lol-game-data/assets/v1/items.json` 读取。

现有同步脚本和运行时更新器只读取中文源表。更新词库时还要按 ID 核对英文表，以及 [ARAMKit 版本索引](https://data.aramkit.com/data/versions.json) 中最新版本的 `resourcePath` 下的中英文资源。仅核对排行榜会漏掉没有统计样本的名称。
