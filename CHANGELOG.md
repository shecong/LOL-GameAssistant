# 更新说明

## 2026-12-26 · 26.1226.1 · 手机伴侣上线

打开[手机伴侣](https://159.75.148.241/companion/)，用手机查看对局、接受匹配或选择皮肤。使用时请保持电脑端助手运行并开启同步。

### 首次绑定

1. 在电脑端「首页 → 手机伴侣」启用同步，生成 8 位配对码。
2. 在手机网页输入配对码。确认两端显示的 4 位数字一致，在电脑上核对手机名称。
3. 按需打开「对局控制」和「换肤控制」，点击「数字一致，绑定并保存权限」。两个权限默认关闭，只看对局时可保持关闭。

一台电脑同时绑定一台手机。同一浏览器保留绑定后，重新打开网页会自动连接。可以随时在电脑上撤销权限，换手机前请先解绑。

### 对局与换肤

- **实时对局**　同步游戏阶段、双方击杀数和匿名记分板，可查看英雄、等级、击杀、死亡、助攻与补刀。
- **匹配控制**　在电脑建好大厅并选好队列后，可从手机开始或取消匹配，找到对局后可接受或拒绝。
- **三种换肤方式**　游戏内换肤支持预选、应用和恢复基础皮肤。游戏外换肤支持选择皮肤或预设、准备资源和停止运行。外服换肤支持选人时应用并在对局结束后检查和还原文件。三种方式互斥。
- **操作反馈**　授权后由电脑直接执行，重要操作在手机确认。手机会显示预选、准备、应用结果或无法操作的原因。断线后不会自动重发，结果未知时请先核对当前状态。

换肤仍受系统兼容性、游戏阶段和资源状态限制，第三方换肤存在账号处罚风险。手机端符文、奖励、魄罗商店和历史战绩目前仅供演示。

### 部署与开发

- 新增 [HBuilderX 手机工程](LOL-Mobile/README.md)、[设备中转服务](LOL-GameApi/COMPANION.md)和共享通信协议。
- [Windows 独立部署](tools/companion-https/README.md)使用 HTTPS 和 WSS，支持公网 IP 证书自动续期，保留原有 HTTP 官网与 API。

## 2026-12-24 · 26.1224.1 · 皮肤与炫彩新增「已拥有」标识

- 国服和外服均支持「已拥有」标识。开启换肤和选人阶段皮肤解锁后，选人页和助手内的换肤列表会标出当前账号已拥有的皮肤与炫彩。
- 皮肤和每款炫彩分别核对。原皮、体验皮肤和归属无法确认的物品不显示标识。换号、退出或断线时清除旧标识，重新核对库存。
- 选人页内嵌角标需要更新视觉插件至 0.6.39 并重启客户端。仅使用内置选人页或插件无法显示角标时，助手会在客户端旁列出当前英雄已拥有的皮肤和炫彩。

### 换肤稳定性

- 针对网吧无盘环境中进程已启动、进游戏仍显示原皮的问题，加强游戏目录、本地镜像和缓存校验。手动选择与选人阶段自动应用都将复核目标英雄的资源是否实际发生变化。
- 修复外服切换英雄、断线重连和连续进入选人阶段时，旧请求可能干扰新选择的问题。改进对局结束后的文件还原与异常恢复。
- 移除随机皮肤、历史换肤及对应快捷键。

### 增幅识别与开发维护

- 复用相同图片的 OCR 文字结果，减少图像预处理和名称匹配的重复工作。更新词库或纠错记录后仍会重新匹配。
- 修复主窗口资源重复生成及抽象基类导致 VS 设计器无法打开窗体的问题，保留运行时无边框效果。
- 按功能整理窗体与控件，程序入口和唯一主窗口保留在项目根目录。

### Windows 兼容性

- Windows 10 及更低版本会禁用「游戏内换肤」，并提示改用「游戏外换肤」。
- 升级时会关闭旧配置中残留的游戏内换肤开关。换肤总开关、视距与边框等入口也会遵循系统版本限制。

## 2026-12-18 · 人才市场支持创建房间，已加入的房间置顶并高亮

- 「人才市场」工具栏新增「创建房间」按钮，弹窗可填写房间名、选择游戏模式与最低/最高段位；
- 按 Pallas 的建房链路实现：`CheckRoom` 校验 → LCU `POST /lol-lobby/v2/lobby` 创建大厅 →
  用当前召唤师 `summonerId`（房主 roleid）和 `partyId` 生成加密 `room_id` →
  `TeamUp/CreateRoom` 登记房间，随后刷新列表并标记为「我的房间」；
- 点击「进房」成功后，将该房间卡片置顶到列表第一位，按钮变为「已加入」并显示绿色「已加入」徽标，
  卡片使用高亮边框和浅绿渐变背景与其他卡片区分；再次加入其他房间时置顶和标识随之切换。

## 2026-12-18 · 外服换肤页增加卸载 Riot Vanguard 功能

- 外服换肤页「游戏目录」卡片新增「卸载 Vanguard」按钮，检测
  `C:\Program Files\Riot Vanguard\uninstall.exe`（含注册表卸载项兜底）；
- 点击后先还原当前落盘补丁，再调用官方 `uninstall.exe`（管理员/UAC）并等待退出；
- 使用说明补充 Vanguard 会拦截落盘换肤修改游戏文件、卸载后需重启电脑的提示。

## 2026-12-18 · 人才市场大区筛选补齐并修正区服 ID

- 现场：「人才市场」页签的大区筛选下拉只有 8 个区服，缺少德玛西亚、班德尔城、
  弗雷尔卓德等大部分大区；且原有「黑色玫瑰 11 / 战争学院 12 / 男爵领域 19 /
  峡谷之巅 21」与 WeGame `LOLAreaList` 的区服 ID 不一致（实际分别为 14 / 8 / 30 / 31）。
- 修复：`LoungeForm.TeamUp` 的 `TeamUpAreas` 改为完整的 WeGame `LOLAreaList`
  30 个大区（含德玛西亚=6、班德尔城=5、雷瑟守备=11、暗影岛=15 等，并包含
  海斗之巅=66），筛选和切换房间列表时使用正确的大区 ID。

## 2026-12-15 · 魄罗商店令牌登录下无法读取与兑换

- 现场：打开「魄罗商店 · 多选兑换」窗口，顶部提示
  `商店读取失败：魄罗商店目录只接受 skey 登录态，当前客户端已切换为令牌`，
  商品和余额为空，兑换按钮不可用。
- 根因：16.24 起客户端 `/lol-tencent-cookie-relay/v1/tft-cookies` 只下发
  `https://lol.qq.com` 的 `access_token / openid / appid / acctype`，不再给
  `https://apps.game.qq.com` 的 `uin / skey`。官方好运魄罗页面在目录、钱包、购买
  请求里都带 `_need_trans_gopenid=1`，网关才会用 `access_token/openid` 换取账号态；
  原代码在无 skey 时直接报错，且请求未带 `_need_trans_gopenid=1`，导致钱包返回全 0、
  目录返回 `-5801 请您登录后再试`。
- 修复：`ReadPoroShopAsync` 去掉 `HasSkey` 硬阻断；`PoroShopRequestAsync` 给钱包、
  目录、购买请求统一附加 `_need_trans_gopenid=1`；`p_tk` 继续按官方页面用
  `access_token` 做 DJB 散列。
- 验证：令牌登录现场调用 `GetPoroShopAsync` 成功读到 270 赏银、0 赏金和 20 条商品；
  用余额不足商品调用购买接口，服务器已进入业务校验并返回余额不足（不再报登录失败），
  未实际消费任何赏银。

## 2026-12-15 · 游戏外换肤切换提莫皮肤导致进游戏崩溃（WadFile mount Inconsistent）

- 现场：提莫皮肤切换后进入对局，游戏日志（`GameLogs/..._r3dlog.txt`）报
  `ALE-18967994 FATAL ERROR - Installation is corrupt. WadFile mount failed.`
  `- WadFile: DATA/FINAL/Champions/Teemo.wad.client` `- Problem: Inconsistent`，
  游戏卡在加载/直接退；同一局重开（不挂 overlay）再进就正常。
- 根因：`ApplyFileAsync` 在客户端回退 skin0 时走“英雄基座 + 增量 WadPatcher”快路径，
  只改 `champions/<英雄>/overlay-*/DATA/FINAL/Champions/<英雄>.wad.client`。
  提莫的 `data/characters/teemomushroom/skins/skin0.bin`（hash `0fc7d0d0b983e22d`）
  同时存在于 `Teemo.wad.client` 和 `Map12.wad.client`（海克斯大乱斗地图）；
  首次 mkoverlay 基座会把该 chunk 按当时皮肤同时写进两个 overlay WAD，
  之后切换提莫皮肤时增量路径只更新 Teemo overlay，Map12 overlay 仍留旧皮肤字节，
  两个已挂载 WAD 同 hash、不同压缩校验和，触发游戏的跨 WAD 一致性检查，
  挂载 Teemo.wad.client 时报 Inconsistent。
  同时增量路径不会清理上一个皮肤独有的 chunk（当前 Teemo overlay 混有 Firecracker/Beemo 的 chunk）。
- 修复：`SkinIntentAutoApply.ApplyFileAsync` 不再调用 `ApplyChampionBaseAsync` 增量快路径，
  统一走 `ApplyFromIntentAsync` → mod-tools 完整 `mkoverlay`（`overlay-cache` 按皮肤复用）。
  完整 mkoverlay 会把同一 hash 的覆盖 chunk 同步写进所有持有它的 WAD（Teemo + Map12），
  且按目标皮肤重建，不残留上一个皮肤的 chunk。
- 影响：游戏外换肤自动应用每次走完整覆盖层（有缓存复用），速度略慢于旧的增量快路径，
  但不会再出现跨 WAD 校验失败/提莫卡加载。

## 2026-12-15 · 换肤核心加载阶段不再因 game_window_not_ready 停读

- 现场：用户截图「经典模式（原有核心）」页面，选人阶段显示 `Rumble · 英雄已锁定 · 32 个皮肤`，
  进入游戏后日志报 `换肤核心 | 请求失败 / 游戏窗口仍在加载（尺寸未就绪）/ 错误码：game_window_not_ready`。
  窗口识别为 `selected_by_process` + `RiotWindowClass`，但 `client_width=120, client_height=0, visible=false`，
  即仍在加载界面，3 秒等待超时后返回。
- 根因：classic skin core 的 `game_window_not_ready` 是在 26.1211.1 加入的加载门（3 秒等待），
  `SkinToolsForm.RefreshAsync` 的自动重读名单和 `NativeSkinCoreTransport` 的加载态判定仍只有
  `game_window_not_found`/超时等旧错误码，catalog 第一次失败后 `_retryCatalogRead=false`，不再重试，
  于是面板直接报错、不会等到游戏窗口就绪后再读目录和应用上次皮肤。
- 修复：把 `game_window_not_ready` 加入 `SkinToolsForm` 的 catalog 重试与加载中文案、
  `NativeSkinCoreTransport` 的加载态瞬态判定、`RankBorderLoadingCoordinator` 的加载等待、
  相机轮询的加载态判定，并补充 `ShowError` 映射。
- 编译通过（0 警告 0 错误）。

## 2026-12-14 · 大外壳走 Global 借位（修复「换第二个皮肤失效」）

- 现场：同一局选人里先点 110060/110069 正常，再点 110053 时日志报
  `外壳 BIN 压缩后放不进槽位（csz=3729，usz=15325，budget=3584）`，最终没写盘、游戏里还是基础皮肤。
- 原因：Varus skin0 槽位只有 3729 字节压缩预算；官方 Skin53.bin 重键成外壳后压缩到 3911 字节，
  英雄自己的槽位放不下。Rose 对此的处理是：外壳放进 `Global.wad.client` 的空闲槽位，
  英雄 skin0 槽位只写一个 PROP stub（依赖 = 借用的 Global 路径）。
- 实现：`SkinBinSource` 增加 Global 借位；`PropBin` 增加 `BuildSkinShell`/`PadExact`/`Split`/`BuildStub`
  （对应 Rose 的 `build_skin_payload` 拆件与 stub）；`GameWad` 增加只读打开；
  journal 改为多槽位记录（可同时记录英雄 WAD 和 Global.wad.client 的原始字节），
  写入中途失败会逐槽回滚，还原时按记录逐个写回。
- 验证：Varus 53（借位路径）在真实 WAD 副本上 apply/restore 成功，Varus.wad.client 与
  Global.wad.client 还原后都与原版逐字节相同；Varus 60（直塞路径）回归通过。

## 2026-12-14 · 落盘写盘改为 Rose 式原地槽位（修复 WadFileMountError 崩溃）

- 现场：补丁写进去、游戏也起了，但几秒后掉线、换肤无效。客户端日志（LeagueClient.log）两次都报
  `WadFileMountError / corruption_wadfile=DATA/FINAL/Champions/Varus.wad.client / reason=Corrupted`，
  随后 `Install failed to verify due to 0 missing files, 1 inconsistent files`；游戏在 GameStart 后约 3.5 秒崩溃
  （`Logs/GameCrashes` 转储 16:58:44、17:13:35），客户端重连后读的是官方文件。没打补丁的两局没有 Reconnect。
- 根因：以前的写法是追加 chunk + 改 TOC 条目 + 重算头校验，头部那 256 字节 ECDSA 签名覆盖 TOC，改了就失效，
  游戏/客户端判为损坏。Rose 的整套 wadalign 就是为了不改 TOC。
- 移植 Rose 的写法：新增 `Wad/Xxh3Align.cs`（xxh3_align.py 的闭式解，把槽位最后 32 字节解到原 XXH3-64）、
  `Wad/PropBin.cs`（PROP v3 读写 + `build_skin_payload`：SkinN 路径哈希改 Skin0、依赖官方 SkinN.bin、
  只留 root/Resources 对象、description 空格填到槽位 usz）；C# 输出与 Rose Python 逐字节一致。
- `SkinBinSource` 改为生成外壳 BIN + zstd 帧 + skippable 帧对齐到槽位 csz/usz/xxh3；
  `GameWad` 增加 `WriteStoredAt/ReadStoredAt` 原地写，不追加、不改 TOC、不重算头校验；
  `SkinPatchEngine` 写入前后校验槽位与 TOC 未变，journal 记录 `AppliedChunkSha256`，还原按原 chunk 写回；
  旧版追加式 journal 仍按旧逻辑还原。
- 验证：在 Varus.wad.client 的副本上应用 → 槽位 3729/15325、TOC/头部不变、解压内容含 Skins/Skin60 路径；
  还原后整文件与原版逐字节相同。

## 2026-12-14 · 修复「选人正常、进游戏没有皮肤」

- 追加：**重连时补丁被还原**。`WatchTick` 见到游戏进程消失就立刻还原，但重连会换一个游戏进程
  （日志实测：GameStart → InProgress → 4 秒后 Reconnect → 进程空档 9 秒 → 新 GameStart），
  补丁在重连回来之前就被写回官方文件。现在进程消失后要连续 20 秒都没有新进程才还原
  （Rose 的 `_restore_after_exit` 重新枚举进程、对 None 给 180 秒宽限）。
- 追加：**插件意图目录定位**。区域 Loader 没有 `session.json` 时 `ActivePluginsDirectory()` 返回 null，
  助手回退到全局插件目录，读不到区域插件写的 `runtime.json`。新增 `PluginBridgeLocator`，按 `runtime.json`
  最新时间在 插件目录候选（primary / session / 国际区 / 国服）里选；日志 `皮肤意图 | 插件目录` 可确认。
- 追加：**倒计时跳变**。客户端会把 FINALIZATION 剩余几秒直接跳成 `GAME_STARTING / left=0`
  （实测从 4.2s 跳走）。距阈值 4 秒内唤醒和轮询加密到 100ms；从 FINALIZATION 跳到 GAME_STARTING / left<=0
  时视为到点、立刻放行一次写盘。采样日志补 `projected` / `rawLeft`。

- 现场：日志里补丁确实写了，但游戏里看不到。三条时间线指向三个独立缺陷。
- **根因 1：客户端瞬时相位把补丁还原了。** 16:36 那局 `GameStart → InProgress → Reconnect → None`，
  原来的 `SetPhase(None)` 立刻还原，补丁在游戏加载途中被写回官方文件，重连后自然是基础皮肤。
  现在 `None` / `TerminatedInError` 不再触发还原（Rose 对 `None` 要连续 3 次才认，对局中还有 180 秒宽限）；
  只在 `Lobby` / `WaitingForStats` / `EndOfGame` 还原，且游戏进程还在跑时一律不动文件。
- **根因 2：倒计时只读一次，deadline 会漂。** 16:14 那局补丁写于 `GameStart` 之后 17ms；16:32 那局一直等到
  `GameStart` 才发现游戏已经跑起来。现在每 0.2s 重新用 `adjustedTimeLeftInPhase` 校准，且 deadline 只许提前不许延后，
  对齐 Rose 的 `loadout_ticker`；离开选人时还会 `Reset()`，不会把上一局的过期 deadline 带进新一局
  （16:33:11、16:36:05 那种「选人刚开始就写盘」也不会再出现）。
- **根因 3：写盘预算。** 我们的链路比 Rose 长（基础皮肤回写 150ms + 写盘 ~100ms），默认阈值从 500ms 提到 750ms
  （仍可在 0.35–2.0s 之间调）；另加一条 `写盘时机` 诊断日志，下次直接能看到 remaining / phase / threshold。

## 2026-12-14 · 外服选人页解锁并入「外服换肤」开关

- 外服不再单独替换客户端插件包：解锁改由国际区 Pengu Loader 的插件层完成（改写 `skin-carousel-skins` 响应 +
  拦截锁定皮肤按钮 + 上报选肤意图），`unlockLockedSkins` 默认即为开。
- 打开「外服换肤」时自动执行 `EnsurePrepared` → `TryActivate`（IFEO）→ `SetUnlock(true)`；
  客户端在跑且相位为 `None` / `Lobby` / `EndOfGame` 时请求一次安全重启，选人 / 对局中一律延后。
- 下载中心「选人页解锁」删掉外服卡片，换成说明；打开页面时后台把历史上替换过的外服插件包还原成官方原版。
- 国服保持原样：下载中心的同尺寸 WAD 替换通道仍然可用，与外服互不影响。

## 2026-12-14 · 外服换肤对齐 Rose：阈值写盘、基础皮肤回写、先记录后写盘

- 写盘时机：改成 FINALIZATION 后、倒计时剩 `SkinWriteThresholdMs`（默认 500ms，可配 350–2000ms；外服页新增「写盘阈值」下拉）才写。
  之前是英雄一锁定就写，游戏文件处于「已修改」状态的窗口被拉到 20–35 秒。阈值之后本次选人的后续改选一律忽略。
- 基础皮肤回写：写盘前先把 `selectedSkinId` 写回 `championId*1000`（pick action 优先、`my-selection` 兜底、150ms 后回读校验）。
  补丁写的是 `skin0.bin`，玩家当前挂着已拥有的非 0 皮肤时，不回写基础皮肤就等于白改。
- 写盘顺序：`journal.json` 先落盘再改 WAD；`Commit` 失败自动把文件截回原长度，写入自检失败立即回滚并清记录。
  启动恢复时若当前条目还是原始字节，按「补丁没落盘」静默清记录，不再误报「游戏文件被修改」。
- 写入自检：新增 `GameWad.VerifyEntry`，写完立刻复读条目、校验和并解压比对。
- 启动恢复：游戏进程还在跑时不改正在被游戏读的 WAD，改为登记「已应用」并用 2 秒轮询等进程退出后还原。
- 客户端重启：只在 `None` / `Lobby` / `EndOfGame` 相位、且游戏未运行、客户端确实在跑时才 `kill-and-restart-ux`。
- 设置持久化：随机 / 历史皮肤开关补进 `settings.json`（之前只存在内存里，重启即丢），新增 `SkinWriteThresholdMs`。

## 2026-12-14 · 选人页解锁改为 Pengu 插件方案（不再改客户端文件）

- 放弃同尺寸替换客户端插件包的做法：客户端会校验 WAD 头部，重建包被 `Could not mount WadFile` 拒绝，导致客户端卡在「载入中」。
- 打开解锁页时会自动把历史遗留的补丁包还原成官方原版（国服、外服各自判断），不再让旧补丁继续卡客户端。
- 开关现在改为：注册 Pengu Loader 全局加载入口（`Image File Execution Options\LeagueClientUx.exe` 的 `Debugger`），并把插件设置里的 `unlockLockedSkins` 打开/关闭。
- 插件在运行时改写 `skin-carousel-skins` 数据，选人页的锁定皮肤不再显示锁；国服/外服分离只影响目录检测和旧补丁还原。
- 启用 Pengu 需要管理员权限；失败时页面会明确提示以管理员身份运行助手。

## 2026-12-14 · 外服换肤改用落盘 WAD 引擎

- 外服换肤不再走内存内核 / 内核中继注入：与国服共用 `SkinPatchEngine`，把客户端自带皮肤重键成基础皮肤，
  写进外服 `Game/DATA/FINAL/Champions/<英雄>.wad.client`，对局结束、关闭开关或助手重启时按 journal 还原。
- 新增 `ForeignSkinPatchService` 取代旧 `ForeignSkinService`：保留外服目录检测（`ForeignSkinGamePath`），
  去掉注入通道、驱动预检和 Vanguard 判定；目录、状态、皮肤目录全部来自 LCU 与客户端自带皮肤。
- 外服页重写：目录选择 / 自动检测、启用开关、读取当前选人英雄与皮肤、应用与还原；不再有通道下拉框。
- 选人意图链路：`SkinEngineMode.Foreign` 直接写外服补丁；国服 `Patch` / 旧 `File` 仍走国服落盘引擎。
- 删除 `ForeignSkinService`、`ForeignSkinGuard`、`ForeignSkinRelayPolicy` 及相关测试；外服页测试改为目录/目录读取/应用路径。
- 外服补丁有独立的 journal 目录（`SkinPatchForeign`），与国服互不影响。
- 国服「游戏外换肤」（CSLOL overlay）保持原样：`File` 模式、皮肤资源包、下载中心分类和 `Tools/Cslol` 都不动；
  落盘引擎是新增的独立 `Patch` 模式，目前没有界面入口。

## 2026-12-13 · 领取奖励：商城精粹与好运魄罗不再依赖 RPCS 拿账号

- 现场：`商城每日精粹箱` 与 `好运魄罗` 两个来源会一起"扫描未完成"、页面里没有可领取条目。
  两者共同的前置是 `GetMallSession` 用 RPCS 身份取 QQ 号；RPCS 握手在选人、对局期间偶发超时
  （原来每个候选端口 650 ms），失败后商城来源直接报错、魄罗退化成无账号的月表预览。
- 改法：新增 `TryReadLcuIdentityAsync`，直接解 LCU `/lol-login/v1/session` 的 idToken
  （`lol[0].ptrid` = QQ 号、`lol[0].cpid` 推 zone，本机实测 `1|2395547393|257`），
  商城会话与魄罗扫描都优先用它；idToken 拿不到时才回退 RPCS，领取签名仍然强制走 RPCS。
- RPCS 连接：记住的端口给 1500 ms 握手预算，其余候选 700 ms（原全部 650 ms）。
- 诊断：奖励扫描的每个来源、每次领取结果写进 `diagnostics.log`（`客户端奖励` / `领取奖励`），
  以后"无效"能直接看到是哪个来源、什么原因。
- 待选奖励标题补 `rewardGroup.localizations.title` 回退，不再显示"未命名奖励"。
- 实测（本机 16.24）：走服务链领取商城每日免费箱 1 次（10 蓝色精萃，`userLeft` 1→0）；
  好运魄罗 12 天礼包领取成功并核对完成；扫描结果 `IDENTITY lcu=1|2395547393|257`。

## 2026-12-13 · 选人页解锁：开关内自动适配新版客户端

- 开关不再依赖手工更新常量：客户端更新后 `ClientPluginUnlock` 会自动完成
  「解包 → 按锚点打补丁 → 重新压缩 → 同尺寸重建」。
- 目标条目按 asset hash 定位（`0x3e2f7f1cfed3f682` / `0x63b1c7e55bed3614`，跨版本稳定），
  用 ZstdSharp 解出原版 JS，按 7 组 champ-select 锚点 + 1 组 jade 锚点替换（每个锚点必须恰好命中一次），
  再压回 zstd，重复区块去重后补零到官方长度。
- 已知版本仍走内嵌 `.zst` 快路径，输出字节确定（现有安装的 `DBE362DC…` / `E83D1EBC…` 不变）；
  自动构建的结果哈希写进 `%LOCALAPPDATA%\LOL-GameAssistant\ClientUnlock\state.json`，
  `Inspect` / `Restore` 靠它识别，关闭开关后条目自动清除。
- 兜底：锚点找不到或命中多次、目标条目不是 zstd、重建后比官方包大，都会明确拒绝写入并保留原包。
- 验证：运行时锚点重打官方 JS，结果与 `Assets/ClientUnlock/*.js` 逐字节一致（1,723,384 / 1,040,016）；
  把官方包改 1 字节模拟新版本后跑 apply，自动生成 71,533,306 字节的补丁包，376 条 chunk 校验全过，
  目标 chunk 解出同样的补丁 JS。
- 只有锚点漂移（客户端重写了这几段代码）时才需要人工更新锚点字符串，其余步骤保持自动。

## 2026-12-13 · 选人页解锁：同尺寸补丁包绕过启动器校验

- 现场：旧补丁包比官方大 1,345,041 字节，TinyDL 的 depot 快检先比 size，直接判破损、拒绝拉起客户端
  （1400015），补丁在位期间一份客户端日志都没有。
- 反推 TinyDL 的三段校验：`DepotSync::FastCheckFile`（size + mtime）、`DepotSync::CheckFile`（md5）、
  `FileSync::VerifyFile`（分块 xxhash/md5）。快检命中时不会算 md5，所以只要**字节数与官方完全一致、
  mtime 保持官方值**，启动器就放行。
- 重建方式：目标条目改存 zstd（type 3，与官方一致），重复区块只写一次，其余条目逐字节拷贝，
  末尾补零到官方文件长度；写入后把 mtime 回填成替换前的官方时间。补丁载荷以
  `Assets/ClientUnlock/*.zst` 内嵌，`Apply` 不再在运行时压缩。
- 实测：同尺寸 champ-select 在位时，13:07:38 TinyDL 跑完校验、13:07:54 `LeagueClient` 正常启动；
  客户端日志 `Mounted all WadFiles in 19.010 milliseconds`、`rcp-fe-lol-champ-select` 初始化完成，
  没有 `WadFile chunk verification failed`。安装后的两个包：champ-select `DBE362DC…`（71,533,306 字节）、
  jade `E83D1EBC…`（104,030,506 字节），与 `Targets` 里的新 `PatchedSha256` 逐字节一致。
- `Inspect` 按新哈希识别补丁版；开关仍然开=写入、关=还原。`.gitattributes` 给 `*.zst` 标 `-text`。
- 注意：WeGame 的“游戏修复”仍会下载官方包覆盖，别在补丁在位时点修复。

## 2026-12-13 · 选人页解锁：开=替换补丁包，关=还原官方原版

- 开关语义保持不变：打开写入两个插件包（`rcp-fe-lol-champ-select`、`rcp-fe-lol-jade`）的补丁版，
  关闭写回官方原版；不做启动时自动还原——文件只由用户开关决定。去掉了额外的“还原官方插件包”按钮，
  避免出现“开关还开着、文件已经变回官方”的状态。
- 页面状态写成磁盘实况：每个包是「补丁版（已替换）」还是「官方原版」，并提示客户端运行中不能切换。
- 12-12 现场记录补进代码注释和文档：启动器会在拉起客户端前校验客户端目录（TinyDL 的 depot 校验：
  先比文件大小，再比分块 xxhash/md5 和 depot infohash，清单本身还带签名），补丁版可能报 1400015；
  遇到时把开关关掉即可写回官方文件，或使用 WeGame 的游戏修复。补丁包与原版只差目标条目，
  重建后 `assets.wad` 比官方包大 1,345,041 字节。
- 视觉插件的插件层解锁（设置 → 客户端视觉插件，`unlockLockedSkins`）仍是独立通道，两者可分别开关。
- 文档：`docs/选人页解锁.md` 记录两条通道、开关语义和启动器校验机制；`docs/玩家使用指南.md`
  的 1400015 条目改为“把开关关掉”。

## 2026-12-12 · 客户端奖励：按 16.24 令牌登录重新抓取

- 现场：`/lol-rewards/v1/grants`、`/lol-event-hub/v1/events`、`/help` 都正常返回，但「商城每日精粹箱」扫描失败，紧接着「掌盟活动目录」「好运魄罗」一起报未完成。根因在 `lol-tencent-cookie-relay/v1/tft-cookies`：16.24 把 `https://apps.game.qq.com` 的 `uin/skey` 换成 `https://lol.qq.com` 的 `access_token/openid/appid/acctype`，`GetMallSession` 取不到 skey 就整体抛「登录态未确认」。
- 抓取复核：`apps.game.qq.com/daoju/igw/main` 用令牌 Cookie 正常接受 `goods.hs.items`、`goods.hs.res`、`buy.plug.svr.sysc_ext`；`roleid` 必须是 QQ 号，改成 `/lol-login/v1/session` 的 accountId 会回 `-61378 未找到匹配角色`。QQ 号从本机 RPCS 身份命令（`wss://127.0.0.1:30135`，命令 4）读取。
- 改法：`MallSession` 增加令牌模式，Cookie 用 `access_token/openid/appid/acctype`，`roleid` 取 RPCS 的 QQ 号；旧版 `uin/skey` relay 保留为优先分支，老客户端不受影响。`g_tk`/`p_tk` 统一由 `MallCsrf` 计算。
- AMS 侧（掌盟活动领取、好运魄罗签到、魄罗商店目录）复测仍只认 skey：令牌 Cookie 打 `amesvr` 直接回 `{"ret":"-3","msg":"no g_tk"}`，`goods.lol.judou.limit` 回 `-5801`。这三处改为令牌登录时直接给明确状态，不再重复报「接口或登录态暂不可用」。
- 三个已适配掌盟活动在抓取时点都不在有效期：1064772 截止 11-15、1065770 截止 11-22、1058041 的 `act.desc.js` 为 `iShutdown=1`（账号系统后台升级）。
- 实测：令牌链路完成一次商城每日免费箱领取（20 蓝色精粹，`userLeft` 1→0）；扫描侧「待选奖励 0 组」、五个战令 `rewardsCount=0`，与客户端显示一致。抓取记录见 `docs/客户端奖励抓取-2026-12-12.md`。

## 2026-12-11 · 客户端视觉插件：插件层解锁可单独关闭

- 「设置 → 客户端视觉插件」新增「解锁未拥有皮肤」：写入插件 `settings.json` 的 `unlockLockedSkins`，控制皮肤列表响应改写（`/lol-champ-select/v1/skin-carousel-skins` 标 `unlocked`）与锁按钮点击拦截。关闭后不再改写列表，换肤意图改由会话 / 日志通道提供。
- 插件 `patchCarouselJson` 与 fetch 分支先读开关，关闭时原样返回响应；已经渲染的列表在下次进入选人页时恢复官方状态，点击拦截立即停止。
- 与下载中心「客户端解锁」（WAD 补丁）是两条独立通道：一条改客户端 bundle，一条在插件层，可分别开关；同时开启时响应改写幂等，不冲突。

## 2026-12-11 · 客户端解锁：适配 16.24 新版插件包

- 16.24（Tencent patchline，12-09 构建、12-10 推送）换掉了 `rcp-fe-lol-champ-select`（374→376 条目）和 `rcp-fe-lol-jade` 的插件包，面板上两个包一起报“版本不匹配”。把新版原版 JS 抽出来重跑同一组替换点，重新生成两个载荷并重算 `assets.wad`：
  - 选人页：原版 `C706025F4AE63030…` → 补丁 `238F3E84C18BE017…`
  - Jade：原版 `3441DA6E4B25FAE3…` → 补丁 `E7AAA31AFB5D722C…`
- 补丁包逐条复核 TOC 的 xxh3_64：376 / 348 条全部通过，客户端不会再报 `WadFile chunk verification failed`；除目标条目外其余条目与官方包逐字节一致。
- 修客户端更新后“还原原版”卡死：写入前若备份哈希与当前版本原版不一致，按当前包刷新备份（旧版备份会让还原校验永远失败）；还原提示改为“原版备份对应旧客户端版本”。
- `Assets/ClientUnlock/*.js` 在 `.gitattributes` 里标成 `-text`：载荷按字节内嵌并参与 SHA-256 校验，不能被换行转换改写。

## 2026-12-10 · 换肤核心：被保护目标的真实拒绝码

- 现场：外服（Riot Vanguard）对局里核心始终 `standard_windows_hook_rejected` 且 `win32=0`，看起来像参数问题。实机测量游戏进程：`ReadProcessMemory`、`VirtualAllocEx`、模块枚举全部 `win32=5`，`SetWindowsHookEx` 返回 `NULL` 但不回填 last error；同一宿主对无保护目标 29 ms 跑完并回包，说明钩子链路本身正常，差别只在目标有没有反作弊保护。
- 核心宿主在钩子失败后做一次远端 1 字节预留探测，把真实拒绝码写进 `win32`，并输出 `"target_protected":true`；新增 `target-access` 预检命令，不装钩子、不发消息，只回答“现在能不能往游戏里写”。
- 读取就绪门（1×1 加载窗口）从 self-driven 专属改为 classic / hybrid 共用：加载界面不再被当作注入目标，窗口 3 秒内没就绪返回 `game_window_not_ready`。
- 助手解析 `target_protected`：换肤面板提示“客户端反作弊（Vanguard/ACE）拦截用户态窗口钩子，请改用内核中继或文件换肤”，不再显示含糊的“Windows 拒绝核心连接”。
- 未变：外服客户端的内存换肤仍需已签名的 `SkinCoreRelay.sys`；本轮只修正判定与提示，证据与用法见 `docs/换肤核心-进程保护诊断.md`。

## 2026-12-09 · 其他设置：视距兜底与攻击范围

- 「其他设置」新增「视距代码兜底（实验性）」：相机数据写入不可用时，用 AOB 签名翻转视距条件分支（`75→74`），关闭时恢复原字节；数据面写入仍是主路径。
- 新增「防御塔攻击范围」：AOB 签名定位塔范围显示分支，单字节 `75→EB`（条件跳转改无条件跳转），关闭恢复。
- 新增「英雄攻击范围」：扫描 enable branch（`74 05`），注册 `evtToggleShowOverlayAttackRange` 窗口消息，在游戏窗口线程临时改写为 `EB 05/EB 00` 后发送原生事件，再恢复原字节；不写相机字段。
- 三个开关持久化到设置，进对局自动同步；核心新增 `visibility-status`、`vision-fallback`、`tower-range`、`attack-range` 命令，签名找不到或写入未核验时返回错误。
- 无限视距、视距代码兜底、防御塔攻击范围、英雄攻击范围已接入「设置 → 通用管理」的“高级功能”分组，支持搜索、状态筛选和全部开启/关闭。

## 2026-12-03 · 选人页皮肤解锁

- 16.23 客户端给皮肤按钮加了 `skin.unlocked` 判断：未购买皮肤点下去只会弹购买窗。Pengu 视觉组件 0.4.9 拦截锁按钮的点击，按当前预览皮肤的 ID 直接写 `my-selection`，客户端立即把它显示为已选中；同时去掉缩略图上的锁标和暗罩。
- 预览皮肤 ID 优先按 `.champion-skin-name` 的名字匹配 `/lol-champ-select/v1/skin-carousel-skins`，匹配不到时退回海报 URL 里的 5–6 位数字；结果写入 `runtime.json.unlock`，失败会在客户端内弹提示。

## 2026-12-03 · 选人皮肤意图修复

- 修复客户端更新后「选人页皮肤解锁」失效：助手改为直接读取 LCU 选人会话的 `selectedSkinId`，事件到达即判定，不再依赖 Pengu 插件能否抓到客户端的 PATCH 请求。
- 未拥有皮肤被服务器回退时不再误判为第二次点击；槽位复核观察窗延长到 1.1 s，确保覆盖层挂在回退后的真实槽位上。
- Pengu 视觉组件升到 0.4.8：每 2 秒校验 `fetch`/`XMLHttpRequest` 钩子是否被客户端替换并自动重装，递归处理 2 层同源 frame，同皮肤重复点击冷却从 1 秒收紧到 800 ms，`runtime.json` 新增钩子命中/拒绝计数。
- 助手侧两条意图通道按「待应用 + 已应用 2.5 秒」去重，换英雄时客户端自动回填的皮肤不再被误判为点击。

## 2026-12-01 · 26.1201.2

### 下载与更新

- 新增「下载中心」，集中管理助手更新、游戏外换肤资源、Pengu 视觉组件和对局回放。助手更新可以先下载并校验，再按需重启安装。
- 助手启动时自动检查一次 Pengu 更新。检测到新版时，顶部「下载中心」出现感叹号，Pengu 分类显示「有更新」，详情列出当前安装包和 Gitee 版本。安装新版后清除标识。
- Pengu 页面提供 Gitee 发布页、安装包地址和本地目录，可手动检查、安装、更新或卸载视觉插件。组件设置和加载激活入口在「设置 → 客户端工具 → 资料与外观」。
- 游戏外换肤资源可检查版本、断点续传、导入本地 ZIP 或卸载。回放管理支持从战绩打开并自动填入对局 ID，也可查看保存目录、请求下载、观看或删除对应的本地回放。

### 界面与客户端工具

- 「设置 → 外观与窗口」支持用 LOL 海报或本地图片作为助手背景。可预览海报、开关背景和调整强度。
- 游戏外换肤浏览支持按英雄位置筛选，皮肤卡片显示品质。游戏内换肤及视距相关入口归入主导航「高级功能」。
- 休息室成员列表可显示成员公开分享的游戏模式。显示新字段需要休息室服务端同步更新。
- 更新「关于 → 功能说明」的中英文文案，补充下载中心、Pengu 更新、局内面板、回放和魄罗商店后台兑换等入口。
- 当前 Windows 打包和更新流程支持 x64 与 x86。

## 2026-11-21

- 战绩查询聚焦对局记录，保留筛选、跨区查询、收藏、导出与单场详情。列表按可见范围加载图标，展开记录时再请求详情。
- 移除独立的数据统计、英雄池档案、个人复盘、练习目标和主练英雄版本提醒，并更新玩家使用指南。个人符文方案仍可从「智能建议」进入。
- 多个窗口统一使用无边框样式，调整战绩列表、设置页和皮肤资源界面的布局。局内悬浮层合并同一帧内的更新，Pengu 插件按帧处理界面变化。
- 优化玩家资料、排位和对局数据缓存。休息室服务端改进 SQLite 读写并发，查询可在写入等待提交时继续。设置保存按字段合并并发修改。
- 无限视距开启时保留当前画面和缩放上限，关闭时恢复本次开启前的状态。滚轮中键可恢复游戏默认视距并保持无限视距开启。
- 改进 TCLS 登录时的账号识别和键盘输入焦点检查。快捷喊话提供独立的游戏聊天宽度校准操作。
- 将战绩布局设计稿和诊断工具移到正式目录，移除 Git 中跟踪的 `tmp/` 临时构建、预览和诊断产物。

## 2026-11-17

- 游戏外换肤资源下载显示已下载/总 MB、百分比和进度条，下载按钮切换为“取消下载”；取消后保留断点，再次下载可以续传。
- 皮肤浏览改为更小的横向卡片，原画按比例完整缩放，名称、收藏和选择按钮移出图片区，避免裁切画面。

- 游戏外换肤资源补充服务器下载选项，默认优先检查服务器根目录资源清单，更新内置资源配置到 26.1116.1；旧缓存不再覆盖程序配置中的较新资源版本。

## 2026-11-16

- 修复对局队伍列表省略隐藏玩家时只显示 5 对 2 的问题：使用本局完整 playerChampionSelections 和队列人数补齐缺失队友，再正常获取战绩。

- 选人聊天播报调整为我方战绩全部返回后再等待 4 秒发送；阵容变更重新等待，退出选人取消，同一次选人成功后不重复发送。

- 修复首次点击休息室后整条导航变窄的问题，保留原有固定宽度；在线人数改用休息室旁的绿色数字徽标显示，仍每 10 秒校准并响应成员实时变动。

## 2026-11-15

- 战绩详情支持在所选记录下方展开，可切换“双队五行对照”“双行紧凑记分板”“全员字段矩阵”，并记住上次选择。
- 三种视图共用对局数据，展示双方玩家统计、装备、符文、强化、荣誉和回放入口；切换布局不重复请求详情。
- 修复符文末尾属性碎片显示 5008 等编号的问题，补齐图标、中文说明和加载失败时的中文简称。
- 客户端选人玩家卡片与聊天播报使用一致的近期 KDA、胜率统计数据。
- 选人聊天播报改为进入选人阶段后固定等待 3 秒尝试发送；不再等待战绩和开黑查询完成，缺失统计显示“战绩暂未获取”。名单刷新不重置计时，同一次选人成功后不重复发送，退出选人取消待发送任务。
- 休息室在线成员显示程序版本；程序运行并连接服务器时，即使未登录 LOL、未打开休息室，也会在后台心跳中上报版本。
- 首次打开休息室后，顶部页签显示全部服务器的在线成员人数，实时响应成员变动并每 10 秒校准；切换页面后继续更新，连接未就绪时显示“连接中”。
- 未上报版本的旧客户端显示“版本未上报”。查看其他成员版本需同步更新 LOL-GameApi 服务端；已关闭的程序不会继续上报。

### 游戏外换肤资源更新

- 支持独立在线资源清单、页面自动检查和手动检查更新，显示资源版本、游戏版本与更新说明；已有相同资源不重复下载。
- 移除默认下载源中返回 404 的服务器地址，保留 GitHub 可用包；服务器镜像可在恢复部署并验证后添加。
- 下载支持断点续传、超时重连、自动换源、完整包与逐文件哈希校验，取消后可继续。
- 资源安装失败保留旧版，成功后保留当前版与前一版，清理受管旧版本和过期断点；防止旧镜像导致降级。
- 更新资源打包脚本，生成独立资源版本、游戏版本、大小和说明；后续更新 ZIP 和固定清单即可，无需重发主程序。
- 详细发布流程见 [游戏外换肤资源独立更新](build/FILE-SKIN-RESOURCES.md)。

### 部署与兼容

- 休息室版本字段为可选字段，兼容未提供该字段的旧客户端。客户端与服务端都更新后，才能完整显示成员上报的版本。
- 版本取自程序编译版本，与“关于”页一致；心跳使用程序后台连接，与休息室页面和 LOL 登录状态分离。
- 本次未更换皮肤库内容，也未发布新的资源 ZIP；独立清单先指向现有可用包。休息室服务端部署与主程序发行包发布需分别完成。

### 验证

- 客户端休息室相关测试：54 项通过。
- 选人播报、阶段切换、阵容与开黑相关回归测试：86 项通过。
- 服务端休息室相关测试：20 项通过。
- 战绩布局、荣誉与滚动相关测试：41 项通过；属性碎片资源说明测试已通过。
- 全量 UI 测试另有聊天、换肤等模块失败，本次未宣称全量测试通过。
- 游戏外换肤资源、下载、浏览与换肤工具相关测试：60 项通过；深浅色页面已渲染检查，资源打包脚本的版本、大小及所有哈希已验证。现有正式资源 ZIP 的 SHA256、大小和游戏版本也已核对。
