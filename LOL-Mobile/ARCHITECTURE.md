# 手机伴侣前端架构

手机、电脑和服务器独立编译。真实连接为默认入口，切入演示模式时释放真实连接。部署步骤见 [服务器说明](../LOL-GameApi/COMPANION.md)。

## 真实连接

```text
Windows 助手 ── WSS ──▶ LOL-GameApi ◀── WSS ── H5 / App
桌面服务及控件             /hubs/companion          状态与控制面板
```

- 共享 DTO 在 `Shared/CompanionProtocol.cs`。服务端的 `CompanionHub` 只开放配对、设备状态和白名单控制。桌面通过 SignalR.Client 直连，手机通过 `uni.connectSocket` 使用 SignalR JSON 文本协议及分隔符。两端均跳过 negotiate。
- `services/companionSocket.js` 负责地址检查、握手、消息分帧、调用完成、心跳和超时。`stores/relay.js` 管理绑定、连接生命周期、重连与对局快照。`stores/controls.js` 管理授权、命令提交与回执。`features/relay` 展示真实设备、记分板和控制入口。
- `HelloDesktop` 绑定本次电脑连接。未绑定的电脑可用 `CreateCode` 生成 120 秒有效的一次性配对码。手机 `RequestPair` 后双方收到 `PairPending`，电脑核对申请后调用 `Decide`。批准时手机收到 `Paired`，凭据与服务器地址保存在 `sc.companion.binding.v1`。后续手机重连使用 `HelloMobile`。
- 服务端只按已确认的绑定推送 `PeerChanged` 和 `Snapshot`。断开连接、替换窗口或撤销绑定均清空原设备的旧数据。重连时恢复完整快照，手机不会重播旧操作。对局按约 2 秒一个周期采样，缺少的数据以空值表示，12 秒未更新时清空。
- 电脑核对绑定时分别选择对局和换肤权限。EXE 使用当前 Windows 用户的 DPAPI 保护本机授权，关联到服务器地址、电脑凭据及本次配对的 `BindingId`。服务器给已有绑定补齐独立标识，旧设备默认只读，可在电脑上授权一次。同一绑定重连会恢复权限，旧票据和未完成的操作不会复用。解绑、切换身份或重新配对后原授权不再匹配。
- 桌面向 `ReportControls` 提交当前操作、每项阻断原因、本页选项、方式状态及短期票据。服务端核对绑定标识后再转发，不向手机公开标识。账号、队伍、英雄与资源上下文保留在电脑端。手机按 `SkinStatuses` 展示各方式的当前状态和提示。
- 手机调用 `RunControl`。服务端校验双方身份、最近快照、权限、阶段、10 秒有效期和选项，转发 `ExecuteControl`。同一票据只能提交一次，同时只允许一个待处理请求。EXE 复核最新状态后直接使用已有的客户端与界面入口，回传 `CompleteControl`，由服务端以 `ControlFinished` 通知手机。超过 30 秒没有回执按结果未知处理。电脑在内存中短暂保留最近一次操作的结果，90 秒内可随 `LastResult` 同步给同一绑定、仍有相应权限的手机，由请求编号匹配，不自动重试。
- 真实连接不读取演示数据。后文的收藏、图鉴、奖励、常规符文、商店、战绩、手动切换阶段及演示配对都归演示模式使用。

## 海克斯大乱斗

- `CompanionMayhemReader` 用 LCU 队列和本机游戏会话区分普通大乱斗与海克斯，异步复用 ARAMKit 的英雄出装缓存。共享协议只扩展可选的 `Snapshot.mayhem` 和 `players[].itemIds`。原有身份、配对、控制票据和消息方法不变。
- `features/mayhem/session.js` 检查扩展结构。真实连接页按 `matchKey` 和 `championId` 挂载面板。只保留一局的手动记录，重连时要求随机局标识和英雄同时匹配，超过两小时不恢复。结算或解绑清除记录。按英雄及玩法保存的预选独立于本局记录。
- `useMayhem.js` 将候选、临时预览及用户已确认的强化分开。重抽和过期都会取消关联的候选预览。整份快照超过 10 秒不能确认，12 秒后由原有逻辑清空。搜索补录可在没有 OCR 时独立使用。
- `heroes.js` 按英雄 ID 维护 173 位英雄的原生能力、五项强化参考和两至三套本地路线。新英雄需同步更新桌面英雄表和此处配置。未知英雄可使用电脑提供的路线，缺少资料时不猜英雄定位。
- `planner.js` 合并本地与电脑路线，优先比较下一件不同的两条路径。只有后续分支不同时也可展示两套。每个面板独立缓存候选排序，计时、比分和金币更新时继续计算装备费用。规则不包含组合胜率，也不调用在线 AI。
- `interactions.js` 用无向强化对和三项组合描述作用机制，冲突优先，已失效的触发源不再用于正向联动。`affinity.js` 核对英雄能力、额外触发来源和随机替换。`gearRules.js` 汇总任务材料、装备限购组、特殊豁免及属性转换。效果冲突降低候选顺序，仍保留真实卡位和记录入口。
- `useMayhem.js` 在内存里叠加临时试配，阶段或真实卡片变化时清除。随机替换仍沿用原有本局存储键，盒子记录的可选 `before` 字段只用于补录前撤销。旧版连续记录会在读取时拆分，之前的强化不再占用补录位置。
- 根据 [26.12 模式更新](https://www.leagueoflegends.com/en-sg/news/game-updates/league-of-legends-patch-26-12-notes/)，指定技能强化需核对英雄适用性，已取消的旧版套装不计入联动收益。维护装备和强化时需结合本地资源与对应版本的机制说明。
- 从仓库根目录执行 `pwsh -File tools/resources/generate-mobile-mayhem.ps1`，用桌面资源重新生成海克斯离线表。可加 `-Items <本地中文版 item.json 路径>` 更新物品名称、配方及价格，更新版本时同步核对界面标注和搭配规则。

## 目录与依赖

```text
LOL-Mobile/
├── App.vue / main.js             应用入口与全局样式
├── manifest.json / pages.json    平台配置与页面路由
├── pages/
│   ├── index/index.vue           主容器、底部导航、跨栏目跳转
│   ├── queue/index.vue           匹配大厅、分路、排队和选人准备
│   ├── runes/index.vue           方案库、编辑、对比和临时应用
│   ├── shop/index.vue            商店、核对兑换、订单记录
│   ├── history/index.vue         战绩入口页
│   ├── device/index.vue          演示配对、阶段切换与解绑
│   ├── skin/index.vue            单款皮肤及本机首选
│   ├── wardrobe/index.vue        当前英雄的皮肤预览、应用及恢复
│   ├── rewards/index.vue         奖励列表、自选项、领取确认及记录
│   └── match/index.vue           单局表现与参团率
├── features/
│   ├── relay/                    真实绑定、记分板、对局与换肤控制
│   ├── mayhem/                   真实连接的海克斯预选、局内记录与装备联动
│   ├── home/                     首页卡片
│   ├── live/                     记分板与装备
│   ├── skins/                    图鉴、搜索和筛选
│   ├── tools/                    工具箱及状态摘要
│   ├── runes/                    符文、技能和装备编辑器
│   ├── history/                  战绩筛选与汇总
│   └── account/                  我的、设备入口与隐私说明
├── components/                   页头、匹配确认弹窗、图标、战绩行、离线提示
├── stores/
│   ├── relay.js / controls.js     真实会话、控制面板与回执
│   ├── companion.js              会话、回放计时、对局快照、本机偏好
│   ├── queue.js                  匹配阶段转换、确认截止时间
│   ├── runes.js                  本机方案库、本局已应用副本
│   ├── shop.js                   余额、限购、订单校验和保存
│   └── rewards.js                奖励扫描、领取校验、领取记录
├── services/
│   ├── companionSocket.js        真实 WebSocket 连接与 SignalR JSON
│   ├── demoGateway.js            演示设备状态转换和快照来源
│   ├── demoMatch.js              从演示事件和经过时间计算当前记分板
│   └── navigation.js             详情页与返回操作
├── data/
│   ├── catalog.js                英雄、皮肤和静态资源映射
│   ├── metrics.js                统计计算
│   ├── queues.js                 模式、分路和偏好校验
│   ├── runes.js                  主副系、槽位规则、方案和差异计算
│   ├── shop.js                   货币、商品、单价和限购数
│   ├── rewards.js                示例奖励与自选内容
│   └── demo.js                   虚构账号、库存、记分板和战绩
├── styles/base.css               颜色、排版、布局与安全区
└── static/                       本地图片
```

演示模式的首页、对局、换肤、工具箱、我的共用一个根页面和自定义底部导航。栏目切换不会增加系统返回栈深度。栏目内部筛选在打开详情再返回时保留，切换至另一栏目再进入时重建。匹配、符文、商店和战绩各自注册为独立页面，`toolPage` 优先返回已有页面，避免循环压栈。选人完成后通过 `?tab=battle` 打开实时对局。路由只传栏目键或记录 ID。

## 演示数据流

```text
演示数据 → frameAt(elapsed) → demoGateway.snapshot(session, frame, skinId, selection, lastMode) → current → 页面
设备页 → simulate(action, value) → demoGateway.transition → session
匹配控制 → startSearch → searching → ready → answerReady(true) → draft → enterMatch → playing → results
符文编辑 → saveRunePlan → personalRunes 或 reviewRuneChange → 用户确认 → appliedRune
皮肤页 → toggleFavorite / togglePreferred → 本机偏好 → 首页、我的、图鉴
换肤页 → equipSkin → 当前会话的 skinId → 首页、对局、换肤中心
奖励页 → beginReview → 用户确认 → claimRewards → 领取记录 → pendingCount
签到领取记录 + 兑换订单 → wallet / stock → 工具箱与商店
商店勾选 → quote → reviewShop → 用户确认 → commitShop → 本机订单
```

- 页面读取 `current` 获取账号、战绩、库存和当前阶段。仅 `playing` 提供 `game`，仅 `draft` 提供 `draftHero`，仅 `results` 提供 `result`。未绑定或离线时整个快照为 `null`。
- 公开图鉴由 `catalog.js` 提供。账号拥有信息来自当前快照的 `owned`，不通过图片或展示位置推断。示例皮肤 ID 是图鉴资源键，真实接入要独立映射游戏的皮肤 ID。
- `sc.companion.demo.v1` 保存演示连接状态、匹配偏好、上次结算模式、当前皮肤、收藏与首选。最近一局的模式在结算时写入，修改下一局的偏好不影响上一局战绩。
- 匹配计时由 `stores/queue.js` 统一管理，所有页面通过 `PageHeader` 引用 `ReadyPrompt`。开始后 8 秒进入确认阶段，确认窗口 15 秒。回到前台或点击接受时按绝对截止时间校准。取消、拒绝和超时回到大厅，重载页面也不恢复排队和确认。
- `sc.companion.demo.runes.v1` 保存个人方案。编辑、保存和应用分别使用独立副本。只有当前选人的英雄和分路匹配时才能模拟应用。选人进入对局时保留临时符文，切局、断线或刷新页面后清除。本机个人方案保留。
- `setLiveVisible` 仅在首页和对局页可见时按秒刷新。切去其他工具时保留到期结算计时，应用退到后台时停止计时，回到前台按经过时间校准。暂停时冻结演示时间，手动刷新不推进事件。
- `sc.companion.demo.rewards.v1` 按奖励 ID 保存领取记录。`sc.companion.demo.shop.v1` 保存兑换时间、商品 ID 和数量。余额由初始值、签到奖励和订单合计计算，库存从限购数减去已兑换量。确认兑换时复核会话、订单、签到状态、价格、余额和限购。确认 60 秒后过期。重置商店只清除订单。
- 奖励确认仅有效 60 秒。断线、解绑、切换阶段、重新扫描或领取记录变化后必须重新确认。批量领取只包含无需选择的项目。重置操作只清空本机的演示领取记录。
