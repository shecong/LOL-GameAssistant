# LOL GameAssistant 领域架构约定

项目按 DDD（领域驱动设计）逐步收敛为以下四层：

```text
Presentation（根目录中的 GameMain 和 BaseViewForm 下的功能模块）
        ↓ 仅调用应用接口
Application（用例、端口、编排）
        ↓ 只依赖
Domain（规则、值对象、领域结果）
        ↑ 由基础设施实现端口
Infrastructure（LCU、文件、HTTP、Windows 进程）
Bootstrap（单实例协调、装配接口与实现）
```

## 依赖规则

- `Domain` 不能引用 WinForms、LCU、HTTP、文件系统或配置类。
- `Application` 声明用例和端口接口；不能直接创建 `HttpClient`、读取 LCU token 或操作控件。
- `Infrastructure` 实现应用端口，集中处理 LCU、目录扫描、系统 API 与外部网络。
- `Presentation` 只收集输入、展示结果和调用应用服务；不得拼接 LCU 路径或持有认证信息。
- `Bootstrap/AppCompositionRoot.cs` 是装配基础设施实现的唯一入口。

## 窗体与启动文件

- 主项目根目录存放程序入口 `Program.cs` 和唯一的主窗体 `GameMain.cs`，两者使用 `LOL_GameAssistant` 命名空间。主窗体的分部文件、设计器和资源在 VS 中归入 `GameMain.cs`。
- `Bootstrap/SingleInstanceCoordinator.cs` 负责单实例协调。其余窗体和控件按功能放入 `BaseViewForm`，保留 `LOL_GameAssistant.BaseViewForm` 命名空间。
- 窗体或控件的主文件、分部实现、`.Designer.cs` 和 `.resx` 放在同一目录。在 VS 中从主文件打开设计器。`Directory.Build.targets` 负责文件嵌套和设计入口，新增或移动入口时同步更新对应的 `SubType`。

| 目录（相对于 `BaseViewForm`） | 内容 |
| --- | --- |
| `Home`、`About` | 首页、关于页 |
| `ChampionSelect`、`Coaching` | 选人伴随窗、出装对比、符文预设、教练建议及增幅复核 |
| `LiveGame`、`Overlays` | 实时对局、`LiveGame/Players` 玩家卡片、`LiveGame/Layout` 对局工作区、局内浮窗及 `JungleRoute` 路线地图 |
| `MatchHistory` | 战绩卡片、回放管理、`Query` 查询页及 `Details` 详情窗 |
| `Social` | 好友、休息室和组队 |
| `ClientTools` | 客户端工具、备份、缓存、`Pengu` 插件及 `Rewards` 奖励商店 |
| `Skins`、`Downloads` | 换肤页面、下载中心和软件更新 |
| `Settings`、`Diagnostics` | 设置、账号、快捷喊话、日志及诊断 |
| `Shared` | 多个页面共用的基础控件 |

## 按功能定位源码

解决方案入口为 `LOL-GameAssistant.slnx`，桌面项目为 `LOL-GameAssistant/LOL-GameGUI.csproj`。下表中的路径相对于桌面项目。子目录用于组织源码，保留 `LOL_GameAssistant.Helper` 和 `LOL_GameAssistant.Infrastructure.LeagueClient` 命名空间。

| 要修改的功能 | 目录 |
| --- | --- |
| 通用控件行为、滚动、消息提示、页面生命周期和窗口布局 | `Helper/UI` |
| 界面语言、主题、配色、图标和壁纸 | `Helper/Appearance` |
| 系统窗口、任务栏、快捷键及 Windows 权限 | `Helper/Windows` |
| HTTP、WebSocket 和流量统计 | `Helper/Network` |
| 启动诊断、运行日志和界面耗时 | `Helper/Diagnostics` |
| 版本检查、更新提示和安装流程 | `Helper/Updates` |
| 客户端启动、连接、请求和游戏阶段事件 | `Infrastructure/LeagueClient` 根目录 |
| TCLS 登录与本地账号 | `Infrastructure/LeagueClient/Tcls` |
| 客户端工具、奖励领取、魄罗商店及回放文件 | `Infrastructure/LeagueClient/ClientFeatures` |
| 符文、装备、OP.GG 推荐及应用结果校验 | `Infrastructure/LeagueClient/Builds` |
| 战绩、排位、玩家资料和缓存 | `Infrastructure/LeagueClient/PlayerData` |
| 选人会话、选人聊天及皮肤资源 | `Infrastructure/LeagueClient/ChampionSelect` |
| 好友、组队、大厅和喊话 | `Infrastructure/LeagueClient/Social` |
| 本地对线知识、游戏内实时数据 | `Infrastructure/Coaching/LocalLaneKnowledgeReader.cs`、`Infrastructure/LiveGame/LocalLiveClientDataReader.cs` |

同一分部类的文件放在同一目录，例如 `LcuClientFeatureService*.cs` 均在 `ClientFeatures`。移动文件时，检查 `Directory.Build.targets` 中的设计器路径，以及测试和工具项目的 `Compile Include`。测试项目通过 `Link` 展示外部源码时，沿用主项目中的相对路径。

### 设置与实时对局

- `BaseViewForm/Settings/SettingForm.cs` 保留构造、字段和配置加载。页面导航、通用布局、外观、客户端、选人、喊话和推荐页分别放在同目录的 `SettingForm.Navigation.cs`、`SettingForm.SegmentControls.cs`、`SettingForm.Appearance.cs`、`SettingForm.Client.cs`、`SettingForm.ChampionSelection.cs`、`SettingForm.Shout.cs`、`SettingForm.Ai.cs`。
- `BaseViewForm/LiveGame/LiveGameForm.Roster.cs` 负责队伍名单与预加载，`LiveGameForm.Premades.cs` 负责组队信息，`LiveGameForm.CardLayout.cs` 负责经典卡片布局。工作区布局在 `Layout/LiveGameWorkspace*.cs`。
- `BaseViewForm/LiveGame/Players` 包含玩家卡片的窗体、设计器和资源。战绩读取、重试和展示在 `LivePlayerForm.History.cs`，评级和结果通知在 `LivePlayerForm.Rating.cs`，评分规则仍由 `Domain/MatchAnalysis` 管理。
- `Entity/SettingConfig.cs` 与 `Entity/FavoritePlayer.cs` 保存兼容旧版的数据结构。对应的 JSON 读写在 `Infrastructure/Settings/SettingCache.cs` 和 `Infrastructure/Players/FavoriteStore.cs`。这两个存储类沿用 `LOL_GameAssistant.Entity` 命名空间，旧版文件名、备份与读取顺序保持兼容。

### 换肤、工具和测试

`Infrastructure/Skins` 下的源码保留 `LOL_GameAssistant.Infrastructure.Skins` 命名空间。已有的 `Wad` 子目录及其命名空间保持原样。

| 目录 | 职责 |
| --- | --- |
| `InGame` | 游戏内换肤服务、通信和状态诊断 |
| `FileSkin` | 游戏外文件换肤、资源检查、下载与偏好 |
| `Foreign` | 外服换肤 |
| `ChampionSelect` | 选人阶段的选择、状态与联动 |
| `SkinPacks` | 皮肤包生成、读取和检查 |
| `Wad` | WAD 文件处理 |
| `Shared` | 模式间共用的历史、归属、热度和选择逻辑 |

仓库根目录下的 `LOL-GameAssistant.Tests` 和 `LOL-GameAssistant.UiTests` 按功能分目录。测试类保留原命名空间，UI 测试的程序集配置保留在项目根目录。独立工具 `tools/SkinAudit/SkinAudit.csproj` 单独链接部分换肤源码。

发布、资源和诊断脚本的原入口继续可用，具体位置见[工具目录](../tools/README.md)。`.artifacts` 用于本机生成物，随仓库提供的工具依赖存放在 `tools/vendor/python-deps`。

## 已迁移的关键用例

| 用例 | 领域 | 应用 | 基础设施 |
| --- | --- | --- | --- |
| 客户端启动、连接与事件 | `Domain/LeagueClient` | `IGameClientLauncher`、`ILeagueClientConnection`、`ILeagueClientEventStream` | `LocalGameClientLauncher`、`LeagueClientConnection`、`LcuGameFlowEventStream` |
| 好友列表与观战 | `Domain/Friends` | `IFriendDirectoryService`、`IFriendSpectateService`、`IProfileIconService`、`ILcuRequestSender` | `LcuFriendDirectoryService`、`LcuFriendSpectateService`、`LcuProfileIconService`、`LcuHttpRequestSender` |
| 赛后表现 | `Domain/MatchAnalysis` | 由表现层适配已结束对局数据 | 无外部依赖 |
| 召唤师资料 | `Domain/Players` | `IPlayerProfileService` | `LcuPlayerProfileService` |
| 战绩与排位 | `Domain/Matches`、`Domain/MatchAnalysis`、`Domain/Ranked` | `IMatchHistoryService`、`IRankedStatsService` | `LegacyMatchHistoryService`、`LegacyMatchReadModelMapper`、`LegacyRankedStatsService` |
| 游戏资源 | `Domain/GameData` | `IGameDataVersionService`、`IGameAssetService` | `LegacyGameDataVersionService`、`LegacyGameAssetService` |
| 英雄目录 | `Domain/GameData` | `IChampionCatalog` | `LegacyChampionCatalog` |
| 大厅与选人 | `Domain/LeagueClient`、`Domain/ChampionSelect` | `ILobbyService`、`IChampionSelectService` | `LegacyLobbyService`、`LegacyChampionSelectService` |
| 实时当前玩家 | `Domain/LiveGame` | `ILiveClientGameStateService` | `LiveClientGameStateService` |
| 开黑关系推断 | `Domain/Teams` | `IPremadeDetectionService` | `LegacyPremadeDetectionService` |
| AI 训练建议 | `Domain/Coaching` | `IAiCoachingService` | `LegacyAiCoachingService` |
| 本地设置与收藏 | `Domain/Settings` | `IApplicationSettingsStore`、`ISettingsSecretProtector`、`IFavoritePlayerStore` | `LegacyApplicationSettingsStore`、`LegacySettingsMapper`、`DpapiSettingsSecretProtector`、`LegacyFavoritePlayerStore` |
| 应用更新 | `Domain/ApplicationInfo` | `IUpdateReleaseService` | `GitHubUpdateReleaseService` |
| 用户导出 | 无额外业务规则 | `ITextExportService` | `TextExportService` |

## 旧 LCU DTO 的边界

`Entity` 目录中的 `GameHeadModel`、`GameDetailModel`、`LolRankedDataParser`、`ChampSelectSession` 等类型
只作为旧 LCU / JSON 反序列化 DTO 使用，允许出现于 `LoLApi` 与 `Infrastructure`，禁止出现在
`Domain`、`Application`、`BaseViewForm` 和 `GameMain`。基础设施必须先映射为
`Domain/Matches`、`Domain/Ranked`、`Domain/LeagueClient` 或 `Domain/ChampionSelect` 的稳定读模型。

WinForms 不得调用 `Game_Api`、`Assets_api`、`Select_Api`、`GetlolLcu` 或 `HttpClentHelper`，
也不得直接读写 `settings.json` / `favorites.json`、调用 DPAPI、解析网络响应或读取英雄静态表；
这些工作必须经 `Application` 端口进入 `Infrastructure`。迁移不得改写已有保存字段、LCU 端点或用户界面行为。

## 旧模块迁移顺序

1. 将 `LoLApi` 中的静态 LCU 调用拆为 `Infrastructure/LeagueClient` 适配器。
2. 将战绩、好友、对局建议等业务流程抽到 `Application` 用例。
3. 将 `Entity` 中属于业务规则的类型迁到 `Domain`；仅保留 LCU/JSON DTO 在基础设施层。
4. 将 `BaseViewForm` 重命名并迁入 `Presentation`，通过构造函数接收应用接口。

迁移过程中保留旧配置 JSON 字段的兼容读取，不在未经用户确认的情况下修改已保存的行为。
