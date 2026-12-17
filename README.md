<p align="center"><img src=".github/sc-icon.png" width="80" height="80" alt="LOL 对局小助手图标"></p>

<h1 align="center">LOL 对局小助手</h1>

<p align="center"><strong>选人配符文，局内看信息，赛后查战绩。</strong></p>

<p align="center">
  简体中文 · <a href="README.en.md">English</a> · <a href="README.zh-TW.md">繁體中文</a>
</p>

<p align="center">
  <a href="https://github.com/shecong/LOL-GameAssistant/releases/latest"><strong>下载 Windows 版</strong></a> ·
  <a href="docs/玩家使用指南.md">玩家指南</a> ·
  <a href="CHANGELOG.md">更新记录</a> ·
  <a href="https://github.com/shecong/LOL-GameAssistant/issues">反馈问题</a>
</p>

---

一款面向 Windows 的《英雄联盟》桌面助手。登录游戏客户端后，助手会识别选人、对局和结算阶段；你可以只查战绩，也可以按需开启其他功能。常规战绩查询和符文推荐不需要 AI 配置。

## 快速开始

1. 从 [GitHub Releases](https://github.com/shecong/LOL-GameAssistant/releases) 下载 Windows 发布包，完整解压后运行 `sc助手.exe`。
2. 正常登录英雄联盟客户端，等待助手识别连接。只想查战绩？打开 **战绩查询 → 我的战绩**，或输入 **名称#标签**。
3. 想开启选人辅助，到 **设置 → 对局自动化** 按需调整。选禁、自动喊话、局内浮窗和云端 AI 不必一起开启。

## 常用功能

| 阶段 | 可以做什么 |
| --- | --- |
| 选人 | 查看队友近况；按优先级选禁、只预选不锁定；选择或自动应用符文与装备方案。 |
| 局内 | 切换经典卡片或双排全景；按配置的快捷键查看双方信息；海克斯大乱斗中查看增幅资料和识别结果。 |
| 赛后 | 按模式、英雄或胜负筛选战绩；点一行展开详情，再点同一行收起；按需查看回放或记录复盘目标。 |
| 更多 | 扫描客户端奖励、浏览魄罗商店、备份游戏设置，或在休息室找队友。 |

> 对局页每人最多读取 **100 条**近期战绩，首批可用数据先显示。选人阶段若客户端未提供对手身份，助手不会猜测名单。跨区查询、回放与奖励以客户端和发布版本实际支持为准。

## 按需配置

<details>
<summary>客户端视觉组件（Pengu）</summary>

在 **下载中心 → Pengu 视觉组件** 管理组件；如需手动安装，从 [Gitee 发行页](https://gitee.com/sc_c/PenguLoader/releases) 获取。激活后需完整重启 LOL 客户端。常规战绩查询不依赖此组件。详见 [玩家指南](docs/玩家使用指南.md)。

</details>

<details>
<summary>实验性功能与账号风险</summary>

游戏换肤等实验性模块独立于常规功能，默认关闭。它不会为账号解锁任何皮肤，游戏更新后可能不兼容；第三方换肤也可能带来账号风险。请根据实际版本和页面提示决定是否使用。

</details>

## 文档与反馈

- **使用与排查**：[完整玩家指南](docs/玩家使用指南.md) · [更新记录](CHANGELOG.md)
- **开发维护**：[架构说明](LOL-GameAssistant/ARCHITECTURE.md) · [SDK 版本](global.json) · [MIT 许可证](LICENSE.txt)
- **反馈**：[GitHub Issues](https://github.com/shecong/LOL-GameAssistant/issues) · 软件内 QQ 群入口（1067459719）

反馈时请注明助手版本、客户端大区和复现步骤。截图和日志发出前请遮盖个人信息与登录凭据。

本项目是非官方社区工具，与 Riot Games 或腾讯无隶属关系。
