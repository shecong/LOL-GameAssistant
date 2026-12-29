# 海克斯回归测试

在仓库根目录执行。使用 Node.js 24 和手机项目使用的 Vue 3。脚本从 LOL-Mobile、仓库根目录或 .artifacts/mobile-uni-cli 解析 Vue。使用独立的 uni-app 工具链时，设置环境变量 MAYHEM_VUE_ROOT 指向含有 node_modules 的项目目录。

```powershell
node --test --test-reporter=spec (Get-ChildItem tools/tests/mayhem -Filter '*.test.mjs').FullName
```

- heroes.test.mjs 从桌面英雄索引核对阵容，检查装备配方、限购组、乱斗编号、任务材料与进阶装备。
- planner.test.mjs 遍历英雄、流派和每张强化的试配，逐件模拟购买核心装备。另用独立场景检查合成价、对手装备、候选排序与缓存更新。
- interactions.test.mjs 遍历强化的无序配对并核对两个方向，对每对硬互斥再加入第三张，检查预设三段组合的全部选择顺序。未配置直接关系的组合只检查一致性。
- mobile.test.mjs 使用项目的 Vue 组件、状态仓库和 SignalR 消息处理代码。内存存储和模拟 SocketTask 代替设备与远端服务器。

## H5 交互

先将 uni-app 的 H5 生产资源编译至 LOL-Mobile/unpackage/dist/build/h5。使用已安装的 Playwright 和 Chromium。若使用本机 Chrome 或 Edge，可将 MAYHEM_BROWSER 设置为其可执行文件路径。

```powershell
node --test tools/tests/mayhem/h5.mjs
```

浏览器使用独立上下文，网页资源与 WebSocket 消息均由测试提供。覆盖旧记分板、选人试配、实际候选、优先级、冲突、刷新重连和结算。不会读取玩家绑定或向实际游戏发送操作。

## 桌面和中继

使用 Windows、.NET 11 和项目原有的测试依赖。

```powershell
dotnet test LOL-GameApi.Tests/LOL-GameApi.Tests.csproj -c Release --filter FullyQualifiedName~CompanionMayhem
dotnet test LOL-GameAssistant.UiTests/LOL-GameAssistant.UiTests.csproj -c Release --filter FullyQualifiedName~CompanionMayhem
```

兼容性测试冻结了 3671b20 的旧协议字段，使用回环 WebSocket 连接当前中继，检查新旧数据往返、未识别卡位、拒绝无效快照和解绑。桌面用例覆盖选人换英雄、补齐对局编号、队列识别、过期扫描和异步返回。测试验证本地规则的一致性和协议兼容性，无法衡量游戏内的真实胜率或代替真机实测。
