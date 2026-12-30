<p align="center"><img src=".github/sc-icon.png" width="80" height="80" alt="LOL 对局小助手图标"></p>

<h1 align="center">LOL 对局小助手</h1>

<p align="center"><strong>选人配符文，局内看双方近况，赛后查战绩。</strong></p>

<p align="center">
  简体中文 · <a href="README.en.md">English</a> · <a href="README.zh-TW.md">繁體中文</a>
</p>

<p align="center">
  <a href="https://github.com/shecong/LOL-GameAssistant/releases/latest"><strong>下载 Windows 版</strong></a> ·
  <a href="docs/玩家使用指南.md">完整图文指南</a> ·
  <a href="docs/玩家使用指南.md#faq">常见问题</a> ·
  <a href="CHANGELOG.md">更新记录</a> ·
  <a href="https://github.com/shecong/LOL-GameAssistant/issues">反馈问题</a>
</p>

---

这是一款面向 Windows 的《英雄联盟》桌面助手。登录 LOL 客户端后，助手会识别大厅、选人、对局和结算阶段。**查战绩、配符文、看增幅统计和打野历史路线都无需配置 AI。**

## 第一次使用

从 [GitHub Releases](https://github.com/shecong/LOL-GameAssistant/releases/latest) 选择一个适合自己电脑的文件。

| Windows | 安装版 | 便携版 |
| --- | --- | --- |
| 64 位 | `sc-assistant-setup-版本号-win-x64.exe` | `LOL-GameAssistant-win-x64.zip` |
| 32 位 | `sc-assistant-setup-版本号-win-x86.exe` | `LOL-GameAssistant-win-x86.zip` |

**从旧版升级**时，在「下载中心 → 助手更新」选择服务器或 GitHub。遇到只有中文包名的历史版本，优先选择服务器。[查看更新说明](docs/玩家使用指南.md#update)

1. 安装版按向导安装后从开始菜单打开「sc助手」。便携版完整解压后运行 `sc助手.exe`。[安装与登录说明](docs/玩家使用指南.md#start)
2. 打开助手时，若安装目录为空，助手会在后台查找并保存 LOL 安装目录。可在 **设置 → 助手端与数据** 查看或手动选择安装文件夹。登录 LOL 客户端后，等右上角显示游戏状态，在 **首页** 核对名称和大区。
3. 只想看战绩时，打开 **战绩查询 → 我的战绩**。想减少自动操作，可以在 **设置 → 对局自动化** 选「纯净辅助」。

> [Pengu 视觉插件](docs/玩家使用指南.md#pengu-updates)独立发布，助手 EXE、安装包和更新包均不含插件。首次启动时，两种性能模式都会从 [Gitee 正式版](https://gitee.com/sc_c/PenguLoader/releases) 下载组件，校验 SHA-256 后自动安装并尝试启用。安装失败时，下次启动会重试。
>
> **首次对局前，请检查「高级功能 → 游戏换肤」。** 在 Windows 11 及以上系统上，新配置可能已开启游戏内换肤。第三方换肤存在账号处罚风险，不需要时请按[停用说明](docs/玩家使用指南.md#skins)关闭。

![首页左侧显示账号、段位和各模式场次，右侧按时间列出近期战绩](docs/screenshots/home.png)

图中使用简体中文离线界面和虚构数据。部分英雄、装备图标留空，开关状态仅作演示。点击截图可查看原图。

## 选人前后

| 想做什么 | 操作方法 | 界面截图 |
| --- | --- | --- |
| [自动接受、选禁和赛后操作](docs/玩家使用指南.md#automation) | 在「设置 → 对局自动化」先选预设，再排英雄优先级。想自己锁定时，勾选「仅预选，不锁定」。 | [预设与选禁](docs/screenshots/automation.png) |
| [手动配符文和装备](docs/玩家使用指南.md#builds) | 预选英雄后，点客户端原生符文控件旁的「推荐符文」。Pengu 不可用时，点兼容伴随窗里的「符文装备」。确认模式和分路，比较路线后应用。 | [方案选择](docs/screenshots/picker.png) · [比较依据](docs/screenshots/compare.png) |
| [保存自己的方案](docs/玩家使用指南.md#presets) | 在「智能建议 → 我的符文方案」点「从当前选人捕获」，填写名称和优先级后保存。需要自动应用时，同时开启符文装备自动配置。 | [个人方案](docs/screenshots/rune-presets.png) |
| [选人战绩与大乱斗备战席](docs/玩家使用指南.md#aram) | 悬停我方英雄头像 1 秒查看全队战绩。快捷换人栏可拖至客户端四边，自动记住相对位置。在「对局自动化」设置备战席优先级，按原生头像上的标记换英雄，也可开启自动交换。 | [兼容伴随窗](docs/screenshots/companion.png) |

## 局内看双方近况

进入 **对局**，在右上角切换布局。「经典卡片」每人默认显示 **5 条**战绩，卡片内滚动查看更多。在「设置」可选 3、5、7 或 10 条，行数不影响最近十场统计和评分。「双排全景」固定蓝方在上、红方在下，金色标记自己。[布局和统计口径](docs/玩家使用指南.md#live)

![双排全景按上下两排显示双方五名玩家，金色卡片标记自己](docs/screenshots/live.png)

双击玩家头像查战绩。悬停表现标签看判断依据，点击可展开。点击「近期遇到」或「遇到过」查看[交手档案](docs/玩家使用指南.md#encounters)，核对当时是队友还是对手、双方英雄和 KDA。交手记录默认不在本机留存，可为每位玩家单独开启。

经典卡片点「画像」，双排全景右键选「玩家画像」，可按同模式、当前英雄或当前分路查看近期表现。点击指标可核对样本、计算方式和缺失项。[玩家画像的判断依据](docs/玩家使用指南.md#player-profile)

对局页每人最多读取 **100 条**近期战绩摘要，先显示已取得的数据。选人阶段若客户端尚未公开身份，对应位置会显示等待或未知。

| 想做什么 | 操作方法 | 界面截图 |
| --- | --- | --- |
| [临时查看局内面板](docs/玩家使用指南.md#battle) | 在「设置 → AI 与推荐 → 局内对局信息面板」开启面板并选择「显示样式」。默认「标准」可对照英雄战绩、玩家标签、六维能力和开黑队伍，「速览」减少遮挡，「经典」保留原版计分板。游戏在前台时按住面板快捷键（默认与 <kbd>~</kbd> 同键），松开或切出游戏即收起。面板不抢焦点，鼠标点击可穿透。 | [局内面板 · 经典样式](docs/screenshots/battle.png) |
| [看打野历史路线](docs/玩家使用指南.md#jungle) | 在适用的峡谷对局中按 <kbd>F10</kbd>，再按一次收起。路线由历史样本推算，无法显示对手的实时位置。 | [路线与样本](docs/screenshots/route.png) |
| [看海克斯增幅](docs/玩家使用指南.md#augments) | 用窗口或无边框模式，三张卡片完整出现后扫描。识别不准时按卡位校正，最后在游戏中自行选择。 | [增幅设置](docs/screenshots/augments.png) · [识别校正](docs/screenshots/augment-review.png) |
| [快捷喊话](docs/玩家使用指南.md#shout) 与 [KDA 评估](docs/玩家使用指南.md#kda) | 在「设置 → 喊话」确认频道与热键。启用后，<kbd>F6</kbd> 至 <kbd>F8</kbd> 分别发送默认、自定义或多选短句，<kbd>F9</kbd> 发送 KDA。 | [词库与按键](docs/screenshots/shout.png) · [评估与发送](docs/screenshots/kda.png) |
| [使用 AI 建议](docs/玩家使用指南.md#ai) | 在「设置 → AI 与推荐」配置服务商、模型和密钥，连接成功后保存并启用时间线建议。到「智能建议」查看依据和记录。 | [连接配置](docs/screenshots/ai-connection.png) · [建议页](docs/screenshots/coach.png) |

## 赛后查战绩

在 **战绩查询** 输入 `名称#标签`，或点击「我的战绩」。例如想复盘某个英雄的败局，先选英雄，再把「全部结果」改成「失败」。单击一行展开双方数据，再点一次收起。「独立窗口」可保留这场比赛，方便继续查其他记录。

![战绩查询页上方可搜索、收藏和导出，中间可按模式、英雄和结果筛选](docs/screenshots/history.png)

- **[跨区查询与观战](docs/玩家使用指南.md#history)**　跨区先选大区再输入 PUUID。同区玩家有可观战的对局时，可点击「尝试观战」。
- **[对局详情](docs/screenshots/detail.png) 与 [回放](docs/玩家使用指南.md#tools)**　在详情中切换三种对比布局。打开回放入口会带入对局 ID，能否下载取决于客户端和游戏版本。
- **[导出 CSV](docs/玩家使用指南.md#export)**　点击「导出战绩」并选择保存位置。导出会重新读取最多 5,000 场记录，不受当前页和筛选条件限制。

## 客户端工具与设置

| 功能 | 在哪里、怎么用 | 界面截图 |
| --- | --- | --- |
| [领奖与魄罗商店](docs/玩家使用指南.md#rewards) | 「设置 → 客户端工具 → 回放与备份」里扫描奖励或打开商店。每种只想换一份时，先取消「兑换全部数量」，再核对数量和总价。 | [领奖](docs/screenshots/rewards.png) · [多选兑换](docs/screenshots/shop.png) |
| [好友与组队](docs/玩家使用指南.md#social) | 在「好友活动」查看好友近况，或去「lol休息室」报名招募。报名后仍需通过好友邀请加入游戏大厅。 | [好友](docs/screenshots/friends.png) · [招募](docs/screenshots/recruit.png) · [开黑大厅](docs/screenshots/party-hub.png) |
| [游戏设置备份](docs/玩家使用指南.md#backup) | 在「回放与备份」给当前配置命名并保存。恢复前对照当前值和备份值，选择要恢复的类别。 | [备份入口](docs/screenshots/replay-backup.png) · [恢复预览](docs/screenshots/preview.png) |
| [资料与外观](docs/玩家使用指南.md#profile) 和 [英雄数据](docs/玩家使用指南.md#heroes) | 在「客户端工具」选择相应分类，预览头像和生涯背景，或按模式查看英雄评级与平衡修正。 | [资料](docs/screenshots/profile.png) · [英雄数据](docs/screenshots/heroes.png) |
| [助手外观与快捷键](docs/玩家使用指南.md#window) | 在「外观与窗口」换主题、语言、背景或置顶键。在「通用管理」按关键词查开关。 | [窗口](docs/screenshots/appearance.png) · [开关](docs/screenshots/switches.png) |
| [LOL 客户端视觉插件](docs/玩家使用指南.md#pengu-settings) | 高性能模式启动时检查更新，节能模式按需检查。在「下载中心 → Pengu 视觉组件」确认更新后，可在大厅点击「快速重启客户端」。到「设置 → 客户端视觉插件」调整选人信息和壁纸。 | [组件管理](docs/screenshots/pengu.png) · [视觉选项](docs/screenshots/visual.png) |
| [高级功能](docs/玩家使用指南.md#skins) | 使用前先核对系统兼容性和风险。需要还原时，区分「恢复基础皮肤」与「恢复原皮并停用」。 | [游戏换肤](docs/screenshots/skins.png) · [其他设置](docs/screenshots/ranges.png) |
| [更新与排查](docs/玩家使用指南.md#maintenance) | 在「下载中心 → 助手更新」检查新版。在「日志」查看失败原因、暂停自动化或检查[联网权限](docs/玩家使用指南.md#traffic)。 | [更新](docs/screenshots/update.png) · [诊断](docs/screenshots/diagnostics.png) · [流量](docs/screenshots/traffic.png) |

## 文档与反馈

- [完整图文指南](docs/玩家使用指南.md) · [常见问题](docs/玩家使用指南.md#faq) · [更新记录](CHANGELOG.md) · [Pengu 发行页](https://gitee.com/sc_c/PenguLoader/releases)
- [架构说明](LOL-GameAssistant/ARCHITECTURE.md) · [SDK 版本](global.json) · [MIT 许可证](LICENSE.txt)
- [GitHub Issues](https://github.com/shecong/LOL-GameAssistant/issues) · 软件内 QQ 群入口（1067459719）

反馈时请注明助手版本、客户端大区和复现步骤。分享截图或日志前请遮盖个人信息、登录凭据和 AI 密钥。

本项目是非官方社区工具，与 Riot Games 或腾讯无隶属关系。
