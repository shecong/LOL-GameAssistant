using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using System.Diagnostics;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        private const string DraftAssistantTip = "Pengu 可用时，在选人界面提供符文、战绩和备战席功能。关闭总开关会保留下方偏好。";
        private const string DraftRunesTip = "点击客户端中的“推荐符文”，打开当前英雄的符文装备方案。";
        private const string DraftTeamTip = "在客户端旁显示我方全队近期战绩，包括自己。身份未公开的队友显示为匿名。";
        private const string DraftBenchTip = "在普通和海克斯大乱斗的备战席上显示英雄标记，保留原有交换操作和冷却时间。";
        private const string DraftPriorityTip = "按“对局自动化”中的大乱斗备战席优先级标记英雄，无需开启自动交换。";
        private const string DraftFallbackTip = "Pengu 不可用时，保留原伴随窗的符文装备、队友战绩和备战席功能。上方的客户端选项只对 Pengu 生效。";
        private const string DraftDockTip = "默认在兼容伴随窗内换人。选择客户端的一边后，普通和海克斯大乱斗选人时会显示独立换人栏。拖动后松开即可吸附并记住相对位置。";
        private static readonly string[] BattleLayoutCaptions = ["标准", "速览", "经典"];
        private static readonly (string Side, string Caption)[] BenchDockOptions =
        [
            (BenchDock.Embedded, "伴随窗内"),
            (BenchDock.Top, "上方"),
            (BenchDock.Bottom, "下方"),
            (BenchDock.Left, "左侧"),
            (BenchDock.Right, "右侧")
        ];

        /// <summary>创建 AI 服务、模型及推荐显示设置区域。</summary>
        private Control CreateAiSegment()
        {
            var panel = CreateAiDashboard(out var content);
            _battleOverlayHotkey.KeyDown += (_, e) =>
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!WindowHoldController.TryParseGameHotkey(WindowHoldController.FormatGameHotkey(e.KeyData), out Keys key)) return;
                _battleOverlayHotkey.Tag = key;
                _battleOverlayHotkey.Text = key == Keys.Oem3 ? "·" : WindowHoldController.FormatGameHotkey(key);
                PersistValue(s => s.BattleOverlayHotkey = WindowHoldController.FormatGameHotkey(key));
            };
            _battleOverlayHotkey.Click += (_, _) => _battleOverlayHotkey.Focus();
            _battleOverlayHotkey.Enter += (_, _) => Program.GameMain.SetWindowHotkeyCapturePaused(true);
            _battleOverlayHotkey.Leave += (_, _) => Program.GameMain.SetWindowHotkeyCapturePaused(false);

            _enemyJungleRouteHotkey.KeyDown += (_, e) =>
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!WindowHoldController.TryParseGameHotkey(WindowHoldController.FormatGameHotkey(e.KeyData), out Keys key)) return;
                string previous = _enemyJungleRouteHotkey.Text ?? "F10";
                _enemyJungleRouteHotkey.Text = WindowHoldController.FormatGameHotkey(key);
                if (!PersistValue(s => s.EnemyJungleRouteHotkey = WindowHoldController.FormatGameHotkey(key)))
                    _enemyJungleRouteHotkey.Text = previous;
            };
            _enemyJungleRouteHotkey.Click += (_, _) => _enemyJungleRouteHotkey.Focus();
            _enemyJungleRouteHotkey.Enter += (_, _) => Program.GameMain?.SetWindowHotkeyCapturePaused(true);
            _enemyJungleRouteHotkey.Leave += (_, _) => Program.GameMain?.SetWindowHotkeyCapturePaused(false);

            _gameKdaAnnouncementEnabled.CheckedChanged += (_, _) =>
            {
                _gameKdaOnePlayerPerLine.Enabled = true;
            };
            _provider.SelectedIndexChanged += (_, _) => ApplyProviderDefaults();
            _apiKey.TextChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(_apiKey.Text)) _clearAiKey = false;
            };

            var providerPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            providerPanel.Controls.Add(_provider);
            var keyPortal = new AntdUI.Button { Text = "获取 API Key", AutoSize = true };
            keyPortal.Click += (_, _) => OpenKeyPortal();
            providerPanel.Controls.Add(keyPortal);
            _testAi.Click += async (_, _) => await TestAiConnectionAsync();
            providerPanel.Controls.Add(_testAi);
            _fetchModels.Click += async (_, _) => await FetchAiModelsAsync();
            providerPanel.Controls.Add(_fetchModels);

            var clearApiKeyButton = new AntdUI.Button { Text = "清除已保存密钥", AutoSize = true, Dock = DockStyle.Right };
            clearApiKeyButton.Click += (_, _) =>
            {
                _clearAiKey = true;
                _apiKey.Clear();
                _apiKeyStatus.Text = "将在保存后清除";
            };
            var keyPanel = InputWithAction(_apiKey, clearApiKeyButton);

            var refreshPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            refreshPanel.Controls.Add(_dynamicRefresh);
            refreshPanel.Controls.Add(new AntdUI.Label { Text = "兜底分析秒数", AutoSize = true, Padding = new Padding(10, 5, 0, 0) });
            refreshPanel.Controls.Add(_dynamicSeconds);
            var budgetPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            budgetPanel.Controls.Add(new AntdUI.Label { Text = "请求最短间隔（秒）", AutoSize = true });
            budgetPanel.Controls.Add(_aiMinimumSeconds);
            budgetPanel.Controls.Add(new AntdUI.Label { Text = "本局请求上限", AutoSize = true });
            budgetPanel.Controls.Add(_aiBudget);

            _showPopup.Text = "生成 AI 建议后显示提醒";
            var overlayOffsetPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            overlayOffsetPanel.Controls.Add(new AntdUI.Label { Text = "横向", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
            overlayOffsetPanel.Controls.Add(_overlayOffsetX);
            overlayOffsetPanel.Controls.Add(new AntdUI.Label { Text = "纵向", AutoSize = true, Padding = new Padding(8, 5, 0, 0) });
            overlayOffsetPanel.Controls.Add(_overlayOffsetY);
            overlayOffsetPanel.Controls.Add(new AntdUI.Label { Text = "停留秒数", AutoSize = true, Padding = new Padding(8, 5, 0, 0) });
            overlayOffsetPanel.Controls.Add(_overlayDuration);

            var ratingPolicyPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            ratingPolicyPanel.Controls.Add(_ratingMinimumGames);
            var selection = CreateAiSettingsCard(content, "aiSelectionCard", "选人辅助与符文");
            AddSegmentRow(selection, 1, "OP.GG 推荐：", _opggBuildAssistantEnabled,
                "选人阶段检测到已选英雄后后台加载 OP.GG 推荐；点击“一键配置”查看方案，不自动弹窗。");
            AddSegmentRow(selection, 2, "符文装备自动配置：", _autoApplyRuneBuild,
                "预选、选择或更换英雄时，按英雄、模式和分路自动应用个人方案或 OP.GG 推荐；个人方案未保存装备时补充推荐出装。同一英雄不重复写入，手动调整方案后保留选择。");
            AddSegmentRow(selection, 3, "客户端集成：", _champSelectCompanionEnabled, DraftAssistantTip);
            AddSegmentRow(selection, 4, "符文按钮：", _champSelectRuneButtonEnabled, DraftRunesTip);
            AddSegmentRow(selection, 5, "全队战绩：", _champSelectTeamHoverEnabled, DraftTeamTip);
            AddSegmentRow(selection, 6, "大乱斗：", _champSelectBenchEnhanced, DraftBenchTip);
            AddSegmentRow(selection, 7, "备战席标记：", _champSelectBenchPriorityHighlight, DraftPriorityTip);
            AddSegmentRow(selection, 8, "兼容模式：", _champSelectCompanionFallbackEnabled, DraftFallbackTip);
            AddSegmentRow(selection, 9, "大乱斗快捷换人位置：", _champSelectBenchDock, DraftDockTip);
            selection.ResumeLayout(false);

            var battle = CreateAiSettingsCard(content, "aiBattleCard", "局内对局信息面板");
            AddSegmentRow(battle, 1, "对局信息：", _battleOverlayEnabled);
            AddSegmentRow(battle, 2, "面板快捷键：", _battleOverlayHotkey,
                "默认 · 键，可设置单键或 Ctrl / Alt / Shift 组合键。按住显示，松开或切出游戏后隐藏。");
            AddSegmentRow(battle, 3, "显示样式：", _battleOverlayLayout,
                "标准显示英雄战绩、标签、六维能力和开黑队伍。速览减少遮挡。经典保留原版计分板。");
            _battleOverlayLayout.Anchor = AnchorStyles.Left;
            battle.ResumeLayout(false);

            var jungle = CreateAiSettingsCard(content, "aiJungleRouteCard", "敌方打野路线分析");
            AddSegmentRow(jungle, 1, "路线预测：", _enemyJungleRouteEnabled,
                "仅在游戏中按快捷键时识别敌方打野并分析历史路线，不自动分析或重试；无需配置 AI 密钥。");
            var openJungle = new AntdUI.Button { Name = "openJungleRoute", Text = "查看峡谷路线图", AutoSize = true };
            openJungle.Click += (_, _) => Program.GameMain?.ShowEnemyJungleRoute();
            AddSegmentRow(jungle, 2, "分析快捷键：", _enemyJungleRouteHotkey,
                "默认 F10，可录入单键或组合键。游戏前台按一次分析并显示路线图，再按一次收起；切出游戏后隐藏。下次打开重新分析。");
            AddSegmentRow(jungle, 3, "峡谷地图：", openJungle);
            jungle.ResumeLayout(false);

            var mayhem = CreateAiSettingsCard(content, "aiMayhemCard", "海克斯增幅助手");
            AddSegmentRow(mayhem, 1, "海克斯侧边栏：", _mayhemOverlayEnabled,
                "仅海克斯大乱斗显示。点击扫描按钮识别当前增幅卡片。");
            AddSegmentRow(mayhem, 2, "自动识别：", _mayhemAutoScan, "默认关闭。仅在游戏前台且侧边栏展开时定期扫描，收起即暂停。");
            mayhem.ResumeLayout(false);

            var performance = CreateAiSettingsCard(content, "aiPerformanceCard", "战绩评估与 KDA 发送");
            var rating = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            rating.Controls.Add(_ratingMode);
            rating.Controls.Add(_ratingNote);
            AddSegmentRow(performance, 1, "评级方式：", rating,
                "综合评分考虑 KDA、胜率、参团、位置贡献、稳定性和近 10 场趋势。传统 KDA 仅按累计 KDA 分档。首页、对局、伴随窗、浮窗和聊天播报共用此设置。");
            AddSegmentRow(performance, 2, "评级样本下限：", ratingPolicyPanel,
                "统计同模式最近 50 场，默认至少 10 场有效样本才评级。若下限调到 10 场以下，综合评分对不足 10 场的玩家只给中等马或下等马。");
            AddSegmentRow(performance, 3, "选人 KDA 发送：", _champSelectKdaAnnouncementEnabled,
                "选人阶段我方战绩全部返回后，再等待 4 秒，通过客户端聊天发送一次我方 KDA。");
            AddSegmentRow(performance, 4, "发送文案：", _champSelectKdaAnnouncementTemplate,
                "支持 {players} 与 {allies}：按选人顺序每人一行，显示玩家名、评级评分、KDA 和胜率；长昵称缩写，全模式参考和样本不足另行标注。");
            AddSegmentRow(performance, 5, "对局 KDA 发送：", _gameKdaAnnouncementEnabled,
                "游戏进行中双方玩家的近期 KDA 评估加载完成后，按喊话页设置发送到游戏聊天，一局一次；会包含敌方玩家。也可在“一键喊话”设置中配置手动 KDA 快捷键（默认 F9），关闭自动发送后仍能手动发送。");
            AddSegmentRow(performance, 6, "双方开黑提示：", _gameKdaPremadeAnnouncementEnabled,
                "选人阶段及游戏内发送 KDA 前，先列出检测到的我方和敌方开黑玩家，并标明阵营；没有开黑组的阵营不显示。关闭后只发送 KDA。");
            var widthTest = new AntdUI.Button { Name = "TestKdaChatWidth", Text = "测试每行字数", AutoSize = true };
            var widthTestStatus = new AntdUI.Label
            {
                AutoSize = true,
                AutoSizeMode = AntdUI.TAutoSize.Height,
                TextMultiLine = true,
                TextAlign = ContentAlignment.TopLeft,
                Dock = DockStyle.Top,
                ForeColor = Color.DimGray
            };
            widthTest.Click += async (_, _) =>
            {
                widthTest.Enabled = false;
                widthTestStatus.Text = "正在发送标尺并自动进行 OCR 校准，请保持游戏前台……";
                try
                {
                    var result = await _calibrateGameChatWidth();
                    if (!widthTestStatus.IsDisposed) widthTestStatus.Text = result.Message;
                }
                catch (Exception error) { if (!widthTestStatus.IsDisposed) widthTestStatus.Text = "字数测试失败：" + error.Message; }
                finally { if (!widthTest.IsDisposed) widthTest.Enabled = true; }
            };
            AddSegmentRow(performance, 7, "行宽校准：", widthTest);
            AddSegmentRow(performance, 8, "测试结果：", widthTestStatus);
            performance.ResumeLayout(false);

            var connection = CreateAiSettingsCard(content, "aiConnectionCard", "AI 服务连接");
            AddSegmentRow(connection, 1, "服务商：", providerPanel,
                "这一行有三个按钮：“获取 API Key”打开服务商密钥页；“获取可用模型”用当前密钥读取服务端支持的模型名；“测试连接”用当前填写的服务商、模型与密钥发一次最小请求。");
            AddSegmentRow(connection, 2, "模型名称：", _model,
                "要调用的模型名，建议先点“获取可用模型”再从这里选。模型名由服务商决定，写错时只会得到 400。");
            AddSegmentRow(connection, 3, "接口地址：", _baseUrl,
                "API 基础地址；远端必须使用 HTTPS。仅 localhost 或 127.0.0.1 可使用未加密 HTTP，请只连接可信本机服务。");
            AddSegmentRow(connection, 4, "API Key：", keyPanel,
                "填写后保存即可。已保存的密钥不会回显，留空保存表示保留原密钥；“清除已保存密钥”会在下次保存时删除它。");
            AddSegmentRow(connection, 5, "密钥状态：", _apiKeyStatus,
                "当前密钥的保存状态；密钥使用 Windows 用户级加密存放。");
            AddSegmentRow(connection, 6, "连通性：", _aiTestStatus,
                "“测试连接”的结果，会显示服务端返回的真实原因，例如模型名称不存在、Key 无效或余额不足。");
            AddSaveRow(connection, 7, "保存 AI 连接与密钥");
            connection.ResumeLayout(false);

            var analysis = CreateAiSettingsCard(content, "aiAnalysisCard", "AI 时间线与分析策略");
            AddSegmentRow(analysis, 1, "AI 时间线：", _recommendationEnabled,
                "开启后采集本机对局事实，提供即时状态提醒与 AI 行动计划；关闭则停止采集和请求。");
            AddSegmentRow(analysis, 2, "动态建议：", refreshPanel,
                "装备、阵容等变化触发分析；无明显变化时按此间隔兜底。关闭后仅阶段切换和手动操作发起分析，仍同步本机数据并撤下失效建议。");
            AddSegmentRow(analysis, 3, "请求预算：", budgetPanel, "选人与局内共享预算，失败请求也计入；手动分析至少间隔8秒。新一局自动重置。");
            analysis.ResumeLayout(false);

            var display = CreateAiSettingsCard(content, "aiDisplayCard", "AI 提醒与浮窗");
            AddSegmentRow(display, 1, "建议提醒：", _showPopup,
                "生成新建议后弹出提醒。与“游戏内浮窗”共用同一个显示，两者任一开启就会弹出浮窗。");
            AddSegmentRow(display, 2, "游戏内浮窗：", _overlayEnabled,
                "在游戏内显示建议浮窗，背景透明只显示文字，不抢键盘焦点；关闭后建议只会更新到“智能建议”页。");
            AddSegmentRow(display, 3, "浮窗位置：", _overlayPosition,
                "浮窗停靠的屏幕角落。");
            AddSegmentRow(display, 4, "位置与时长：", overlayOffsetPanel,
                "横向/纵向偏移以所选角落为基准；停留秒数是浮窗自动隐藏前的显示时长。");
            display.ResumeLayout(false);

            CreateCooldownPreviewCard(content);

            content.ResumeLayout(false);
            return AddAiSectionNavigation((AntdUI.Panel)panel, content);
        }

        private void RefreshRatingText()
        {
            _ratingMode.Items[0].Text = UiLanguage.T("综合评分");
            _ratingMode.Items[1].Text = UiLanguage.T("传统 KDA");
            _ratingNote.Text = _config.UseTraditionalKdaRating
                ? UiLanguage.T("按累计 KDA 分档，达到 4.50 评为上等马")
                : UiLanguage.T("综合评估同模式表现，跨模式数据仅供参考");
        }

        /// <summary>只提交填写完成的 AI 连接与密钥，其他设置通过各自的自动保存路径处理。</summary>
        private void SaveExtendedSettings()
        {
            if (_isLoading) return;

            try
            {
                _config = _settingsStore.Update(settings =>
                {
                    var ai = settings.Ai;
                    ai.Provider = _provider.SelectedValue is AiProvider provider ? provider : AiProvider.OpenAI;
                    ai.Model = _model.Text.Trim();
                    ai.BaseUrl = _baseUrl.Text.Trim().TrimEnd('/');
                    if (!ai.TryGetSafeBaseUri(out _, out string addressError))
                        throw new InvalidOperationException(addressError);
                    if (_clearAiKey) ai.EncryptedApiKey = "";
                    else if (!string.IsNullOrWhiteSpace(_apiKey.Text))
                        ai.EncryptedApiKey = _settingsSecretProtector.Protect(_apiKey.Text);
                });
            }
            catch (Exception ex)
            {
                LOL_GameAssistant.Helper.UiMessage.error(Program.GameMain, $"设置保存失败：{ex.Message}");
                return;
            }
            ApplySideEffects(_config, applyStartup: false);
            label_cache_status.Text = $"已缓存: {_settingsStore.GetStoragePath()}";
            _apiKey.Clear();
            _clearAiKey = false;
            _apiKeyStatus.Text = string.IsNullOrWhiteSpace(_config.Ai.EncryptedApiKey) ? "未保存" : "已加密保存在当前 Windows 用户下";
            if (Program.GameMain is { } mainWindow) LOL_GameAssistant.Helper.UiMessage.success(mainWindow,
                _config.Ai.TryGetSafeBaseUri(out var aiUri, out _) && aiUri!.Scheme == Uri.UriSchemeHttp
                    ? "设置已保存。本机 HTTP 连接未加密，请只连接可信服务。"
                    : "设置已保存");
        }

        private void RefreshBenchDockOptions()
        {
            bool loading = _isLoading;
            _isLoading = true;
            try
            {
                _champSelectBenchDock.AccessibleName = UiLanguage.T("大乱斗快捷换人位置：");
                _champSelectBenchDock.SelectedIndex = -1;
                _champSelectBenchDock.Items.Clear();
                foreach (var option in BenchDockOptions)
                    _champSelectBenchDock.Items.Add(UiLanguage.T(option.Caption));
                SyncBenchDock(_config);
            }
            finally { _isLoading = loading; }
        }

        /// <summary>换人栏拖动后同步已打开的设置页，先更新配置以免触发重新居中。</summary>
        internal void SyncBenchDock(AssistantSettings settings)
        {
            if (IsDisposed || _champSelectBenchDock.IsDisposed) return;
            _config.ChampSelectBenchDock = BenchDock.Normalize(settings.ChampSelectBenchDock);
            _config.ChampSelectBenchDockOffset = BenchDock.NormalizeOffset(settings.ChampSelectBenchDockOffset);
            _champSelectBenchDock.SelectedIndex = Array.FindIndex(BenchDockOptions, o => o.Side == _config.ChampSelectBenchDock);
        }

        private void SaveBenchDockSelection()
        {
            int index = _champSelectBenchDock.SelectedIndex;
            if (_isLoading || index < 0 || index >= BenchDockOptions.Length) return;
            string side = BenchDockOptions[index].Side;
            if (_config.ChampSelectBenchDock == side) return;
            // 位置与快捷键无关，旧配置中的热键冲突不应阻止换人栏换边。
            if (!PersistValue(settings =>
                {
                    settings.ChampSelectBenchDock = side;
                    settings.ChampSelectBenchDockOffset = BenchDock.Center;
                }, validateHotkeys: false))
                SyncBenchDock(_config);
        }

        /// <summary>将浮窗位置配置转换为界面选项索引。</summary>
        private static int OverlayPositionToIndex(string? value) => value switch
        {
            "TopLeft" => 1,
            "BottomRight" => 2,
            "TopRight" => 3,
            "Center" => 4,
            _ => 0
        };

        /// <summary>将界面选择索引转换为浮窗位置配置。</summary>
        private static string IndexToOverlayPosition(int index) => index switch
        {
            1 => "TopLeft",
            2 => "BottomRight",
            3 => "TopRight",
            4 => "Center",
            _ => "BottomLeft"
        };

        /// <summary>服务提供商变化后填入其默认地址和模型配置。</summary>
        private void ApplyProviderDefaults()
        {
            if (_isLoading || _provider.SelectedValue is not LOL_GameAssistant.Domain.Settings.AiProvider provider) return;
            _baseUrl.Text = new CloudAiSettings { Provider = provider }.GetBaseUrl();
            // 下拉里的模型是上一个服务商读回来的，换服务商后不再适用；
            // 已填的模型名保留，用户按“获取可用模型”重新读一次即可。
            string keepModel = _model.Text;
            _model.Items.Clear();
            _model.Text = keepModel;
        }

        /// <summary>
        /// 用界面上当前填写的服务商、模型与密钥发一次最小请求。
        /// 未保存也能先验证，避免“先保存再发现填错”的来回。
        /// </summary>
        private async Task TestAiConnectionAsync()
        {
            _testAi.Enabled = false;
            SetAiTestStatus("正在测试连接…", Color.DimGray);
            try
            {
                string reply = await AppCompositionRoot.AiRecommendationProvider.TestAsync(BuildAiSettingsFromUi(), _lifetime.Token);
                SetAiTestStatus($"连接正常，模型回复：{reply}", Color.ForestGreen);
            }
            catch (Exception ex)
            {
                SetAiTestStatus(ex.Message, Color.Firebrick);
            }
            finally
            {
                if (!IsDisposed) _testAi.Enabled = true;
            }
        }

        /// <summary>
        /// 读取服务商当前可用的模型列表并填进下拉。
        /// 不在代码里内置模型名：模型阵容会变，写死的候选值反而会把用户带偏
        /// （DeepSeek 端点上就已经不再认 deepseek-chat）。
        /// </summary>
        private async Task FetchAiModelsAsync()
        {
            _fetchModels.Enabled = false;
            SetAiTestStatus("正在读取可用模型…", Color.DimGray);
            try
            {
                IReadOnlyList<string> models = await AppCompositionRoot.AiRecommendationProvider.ListModelsAsync(BuildAiSettingsFromUi(), _lifetime.Token);
                if (IsDisposed) return;
                if (models.Count == 0)
                {
                    SetAiTestStatus("服务没有返回任何模型。", Color.DarkGoldenrod);
                    return;
                }

                string current = _model.Text.Trim();
                _model.Items.Clear();
                foreach (string model in models) _model.Items.Add(model);
                _model.Update();

                // 当前填的模型不在服务端列表里（写错或已下线）时，直接换成列表里的第一个。
                bool currentIsValid = models.Any(item => string.Equals(item, current, StringComparison.OrdinalIgnoreCase));
                _model.Text = currentIsValid ? current : models[0];
                SetAiTestStatus($"已读取 {models.Count} 个可用模型，当前选择：{_model.Text}", Color.ForestGreen);
            }
            catch (Exception ex)
            {
                SetAiTestStatus(ex.Message, Color.Firebrick);
            }
            finally
            {
                if (!IsDisposed) _fetchModels.Enabled = true;
            }
        }

        /// <summary>更新 AI 服务测试的状态提示。</summary>
        private void SetAiTestStatus(string text, Color color)
        {
            if (IsDisposed) return;
            _aiTestStatus.ForeColor = color;
            _aiTestStatus.Text = text;
        }

        /// <summary>按界面上当前填写的值组装一份设置，供“测试连接”和“获取可用模型”共用。</summary>
        private CloudAiSettings BuildAiSettingsFromUi() => new()
        {
            Provider = _provider.SelectedValue is LOL_GameAssistant.Domain.Settings.AiProvider provider
                ? provider
                : LOL_GameAssistant.Domain.Settings.AiProvider.OpenAI,
            Model = _model.Text.Trim(),
            BaseUrl = _baseUrl.Text.Trim().TrimEnd('/'),
            // 点了“清除已保存密钥”之后按清除后的状态测，否则测的还是旧密钥。
            EncryptedApiKey = _clearAiKey
                ? ""
                : !string.IsNullOrWhiteSpace(_apiKey.Text)
                    ? _settingsSecretProtector.Protect(_apiKey.Text)
                    : _config.Ai.EncryptedApiKey
        };

        /// <summary>打开当前 AI 服务提供商的密钥管理页面。</summary>
        private void OpenKeyPortal()
        {
            if (_provider.SelectedValue is not LOL_GameAssistant.Domain.Settings.AiProvider provider) return;
            string url = new CloudAiSettings { Provider = provider }.GetKeyPortalUrl();
            if (string.IsNullOrWhiteSpace(url))
            {
                UiMessage.info(FindForm()!, "自定义兼容服务请使用该服务商提供的控制台。");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                UiMessage.warn(FindForm()!, $"无法打开浏览器：{ex.Message}");
            }
        }
    }
}
