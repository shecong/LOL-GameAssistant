using LOL_GameAssistant.Application.Friends;
using LOL_GameAssistant.Application.Profiles;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Domain.Friends;
using LOL_GameAssistant.Helper;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm
{
    /// <summary>
    /// 好友页：展示好友在线状态，双击好友卡片可查询该好友战绩。
    /// </summary>
    public sealed class FriendsForm : UserControl
    {
        private readonly AntdUI.Label _statusLabel;
        private readonly AntdUI.Panel _header;
        private readonly AntdUI.Label _emptyLabel;
        private readonly FlowLayoutPanel _friendList;
        private readonly AntdUI.Button _refreshButton;
        private readonly IFriendDirectoryService _friendDirectoryService;
        private readonly IFriendSpectateService _friendSpectateService;
        private readonly IProfileIconService _profileIconService;
        private readonly UiRequestScope _lifetime = new();
        private bool _loading;

        /// <summary>初始化 FriendsForm 的实例状态。</summary>
        public FriendsForm() : this(
            AppCompositionRoot.FriendDirectoryService,
            AppCompositionRoot.FriendSpectateService,
            AppCompositionRoot.ProfileIconService)
        {
        }

        /// <summary>表现层仅依赖应用服务，便于替换数据来源或使用测试替身。</summary>
        internal FriendsForm(
            IFriendDirectoryService friendDirectoryService,
            IFriendSpectateService friendSpectateService,
            IProfileIconService profileIconService)
        {
            _friendDirectoryService = friendDirectoryService;
            _friendSpectateService = friendSpectateService;
            _profileIconService = profileIconService;
            BackColor = Color.FromArgb(245, 247, 250);
            AutoScaleMode = AutoScaleMode.Dpi;
            Dock = DockStyle.Fill;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            var header = _header = new AntdUI.Panel
            {
                Dock = DockStyle.Top,
                Height = 72,
                Padding = new Padding(20, 10, 20, 8),
                BackColor = Color.White
            };

            var titleLabel = new AntdUI.Label
            {
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 28,
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                Text = "好友",
                ForeColor = Color.FromArgb(38, 50, 56)
            };
            _statusLabel = new AntdUI.Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                ForeColor = SystemColors.GrayText,
                Text = "正在准备好友列表..."
            };
            _refreshButton = new AntdUI.Button
            {
                Dock = DockStyle.Right,
                Width = 86,
                Height = 32,
                Text = "刷新",
                Type = AntdUI.TTypeMini.Primary,
                BackColor = Color.FromArgb(30, 136, 229),
                ForeColor = Color.White,
                Margin = new Padding(0, 8, 0, 0),
                Cursor = Cursors.Hand
            };
            _refreshButton.Click += async (_, _) => await RefreshAsync();

            header.Controls.Add(_statusLabel);
            header.Controls.Add(titleLabel);
            header.Controls.Add(_refreshButton);

            _friendList = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Padding = new Padding(14),
                BackColor = Color.FromArgb(245, 247, 250)
            };
            _emptyLabel = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 10F),
                ForeColor = SystemColors.GrayText,
                Text = "暂无好友数据"
            };

            Controls.Add(_friendList);
            Controls.Add(_emptyLabel);
            Controls.Add(header);

            WindowLayout.ConfigureDpi(this);
            _friendList.ClientSizeChanged += (_, _) => ResizeFriendCards();
            DpiChangedAfterParent += (_, _) =>
            {
                _header.Height = WindowLayout.Px(this, 72);
                ResizeFriendCards();
            };

            Disposed += (_, _) => _lifetime.Dispose();
            Load += async (_, _) => await RefreshAsync();
        }

        /// <summary>
        /// 刷新好友列表。切换到好友页时可由主窗体调用。
        /// </summary>
        public async Task RefreshAsync()
        {
            if (_loading || IsDisposed) return;
            _loading = true;
            _refreshButton.Enabled = false;
            _statusLabel.Text = "正在刷新好友列表...";

            try
            {
                var friends = await _friendDirectoryService.GetFriendsAsync(_lifetime.Token);
                UpdateUi(() => RenderFriends(friends));
            }
            catch (Exception ex)
            {
                if (IsDisposed || _lifetime.Token.IsCancellationRequested) return;
                UpdateUi(() =>
                {
                    ClearFriendCards();
                    _emptyLabel.Visible = true;
                    _emptyLabel.Text = "好友列表加载失败，请确认 LOL 客户端已启动并登录";
                    _statusLabel.Text = $"加载失败：{ex.Message}";
                });
            }
            finally
            {
                UpdateUi(() => _refreshButton.Enabled = true);
                _loading = false;
            }
        }

        private void UpdateUi(Action update)
        {
            if (IsDisposed || _lifetime.Token.IsCancellationRequested) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try { BeginInvoke(() => { if (!IsDisposed && !_lifetime.Token.IsCancellationRequested) update(); }); }
                catch (InvalidOperationException) { /* 页面已关闭。 */ }
            }
            else update();
        }

        /// <summary>将好友数据转换为可交互的好友卡片。</summary>
        private void RenderFriends(IReadOnlyList<FriendProfile> friends)
        {
            _friendList.SuspendLayout();
            try
            {
                ClearFriendCards();

                var ordered = friends
                    .OrderByDescending(friend => friend.IsOnline)
                    .ThenBy(friend => friend.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                _emptyLabel.Visible = ordered.Count == 0;
                if (ordered.Count == 0)
                {
                    _emptyLabel.Text = "暂无好友数据，或 LOL 客户端暂未返回好友列表";
                    _statusLabel.Text = "共 0 位好友";
                    return;
                }

                int onlineCount = ordered.Count(friend => friend.IsOnline);
                _statusLabel.Text =
                    $"共 {ordered.Count} 位好友 · 在线 {onlineCount} 位 · 更新时间 {DateTime.Now:HH:mm:ss} · 双击好友查看战绩";

                foreach (var friend in ordered)
                {
                    _friendList.Controls.Add(new FriendCard(friend, _friendSpectateService, _profileIconService));
                }
                ResizeFriendCards(refresh: true);
            }
            finally
            {
                _friendList.ResumeLayout(true);
            }
        }

        /// <summary>清空好友卡片并释放其资源。</summary>
        private void ClearFriendCards()
        {
            foreach (Control card in _friendList.Controls.Cast<Control>().ToArray())
            {
                _friendList.Controls.Remove(card);
                card.Dispose();
            }
        }

        /// <summary>根据列表实际可用宽度均分各列，避免逐张更新时反复触发流式布局。</summary>
        private void ResizeFriendCards(bool refresh = false)
        {
            int available = _friendList.ClientSize.Width - _friendList.Padding.Horizontal;
            var cards = _friendList.Controls;
            if (available <= 0 || cards.Count == 0 || Disposing || IsDisposed) return;

            int margin = cards[0].Margin.Horizontal;
            int columns = Math.Clamp(available / (WindowLayout.Px(this, 344) + margin), 1, cards.Count);
            int width = Math.Max(1, available / columns - margin);
            if (!refresh && cards[0].Width == width) return;
            _friendList.SuspendLayout();
            try
            {
                foreach (Control card in cards)
                    if (card.Width != width) card.Width = width;
            }
            finally { _friendList.ResumeLayout(true); }
        }

        /// <summary>好友卡片：显示在线状态并提供查询和观战操作。</summary>
        private sealed class FriendCard : System.Windows.Forms.Panel, IThemeAware
        {
            private readonly FriendProfile _friend;
            private readonly IFriendSpectateService _spectateService;
            private readonly IProfileIconService _profileIconService;
            private readonly UiRequestScope _lifetime = new();
            private bool _querying;
            private bool _spectating;
            private bool _hovered;

            /// <summary>初始化 FriendCard 的实例状态，并保存传入的依赖或数据。</summary>
            public FriendCard(
                FriendProfile friend,
                IFriendSpectateService spectateService,
                IProfileIconService profileIconService)
            {
                _friend = friend;
                _spectateService = spectateService;
                _profileIconService = profileIconService;
                Height = 78;
                Margin = new Padding(6);
                Padding = new Padding(8);
                BackColor = Color.White;
                BorderStyle = BorderStyle.FixedSingle;
                Cursor = string.IsNullOrWhiteSpace(friend.Puuid) ? Cursors.Default : Cursors.Hand;

                var avatar = new RoundPictureBox
                {
                    Size = new Size(54, 54),
                    Location = new Point(8, 10),
                    BorderWidth = 2,
                    BorderColor = GetStatusColor(friend.Presence),
                    Cursor = Cursor
                };
                Controls.Add(avatar);
                Disposed += (_, _) => { _lifetime.Dispose(); avatar.Image?.Dispose(); };
                _ = LoadAvatarAsync(avatar, friend.ProfileIconId, _profileIconService);

                string displayName = friend.DisplayName;
                var nameLabel = new AntdUI.Label
                {
                    AutoEllipsis = true,
                    Location = new Point(74, 9),
                    Size = new Size(260, 24),
                    Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                    Text = displayName,
                    BackColor = Color.Transparent,
                    Cursor = Cursor
                };
                Controls.Add(nameLabel);

                var statusLabel = new AntdUI.Label
                {
                    AutoEllipsis = true,
                    Location = new Point(74, 36),
                    Size = new Size(300, 21),
                    Font = new Font("Microsoft YaHei UI", 8.5F),
                    ForeColor = GetStatusColor(friend.Presence),
                    Text = GetStatusText(friend),
                    BackColor = Color.Transparent,
                    Cursor = Cursor
                };
                Controls.Add(statusLabel);

                bool canQuery = !string.IsNullOrWhiteSpace(friend.Puuid);
                bool canSpectate = friend.CanSpectate;
                var actionLabel = new AntdUI.Label
                {
                    AutoSize = false,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Location = new Point(330, 52),
                    Size = new Size(140, 18),
                    Font = new Font("Microsoft YaHei UI", 8F),
                    ForeColor = Color.FromArgb(117, 117, 117),
                    Text = canSpectate ? "对局中 · 可发起观战" : canQuery ? "暂未开局 · 双击头像查看战绩" : "暂无可用操作",
                    TextAlign = ContentAlignment.MiddleRight,
                    BackColor = Color.Transparent,
                    Cursor = Cursor
                };
                Controls.Add(actionLabel);

                var spectateButton = CreateActionButton(canSpectate ? "观战" : "无对局", canSpectate ? Color.FromArgb(123, 31, 162) : Color.FromArgb(144, 164, 174));
                spectateButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                spectateButton.Location = new Point(Width - 92, 14);
                spectateButton.Enabled = canSpectate;
                spectateButton.Click += async (_, _) => await StartSpectateAsync(spectateButton, actionLabel);
                Controls.Add(spectateButton);

                void LayoutCard()
                {
                    int Scale(int value) => value * DeviceDpi / 96;
                    Height = Scale(96);
                    avatar.Bounds = new Rectangle(Scale(8), Scale(10), Scale(54), Scale(54));
                    int textLeft = Scale(74), right = Math.Max(textLeft, ClientSize.Width - Scale(12));
                    spectateButton.Bounds = new Rectangle(Math.Max(textLeft, right - Scale(70)), Scale(14), Scale(70), Scale(28));
                    int textWidth = Math.Max(1, spectateButton.Left - textLeft - Scale(8));
                    nameLabel.Bounds = new Rectangle(textLeft, Scale(9), textWidth, Scale(24));
                    statusLabel.Bounds = new Rectangle(textLeft, Scale(36), textWidth, Scale(21));
                    actionLabel.Bounds = new Rectangle(textLeft, Scale(66), Math.Max(1, right - textLeft), Scale(20));
                }
                SizeChanged += (_, _) => LayoutCard();
                DpiChangedAfterParent += (_, _) => LayoutCard();
                LayoutCard();

                string? note = friend.StatusMessage;
                var toolTip = new ToolTip();
                Disposed += (_, _) => toolTip.Dispose();
                toolTip.SetToolTip(this, BuildToolTip(displayName, note));
                toolTip.SetToolTip(avatar, BuildToolTip(displayName, note));
                toolTip.SetToolTip(nameLabel, BuildToolTip(displayName, note));
                toolTip.SetToolTip(statusLabel, BuildToolTip(displayName, note));

                AttachDoubleClick(avatar);
                MouseEnter += (_, _) => { _hovered = true; ApplyTheme(UiTheme.Palette); };
                MouseLeave += (_, _) => { _hovered = false; ApplyTheme(UiTheme.Palette); };
            }

            /// <summary>将语义主题颜色应用到当前控件或窗口。</summary>
            public void ApplyTheme(ThemePalette palette)
            {
                BackColor = _hovered
                    ? palette.IsDark ? palette.SurfaceMuted : Color.FromArgb(235, 242, 252)
                    : palette.SurfaceRaised;
                Invalidate();
            }

            /// <summary>绘制当前控件的自定义外观。</summary>
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using var pen = new Pen(UiTheme.Palette.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }

            /// <summary>为指定控件绑定双击查询操作。</summary>
            private void AttachDoubleClick(Control control)
            {
                control.DoubleClick += (_, _) => OpenBattleQuery();
                foreach (Control child in control.Controls)
                {
                    AttachDoubleClick(child);
                }
            }

            /// <summary>打开目标玩家的战绩查询。</summary>
            private async void OpenBattleQuery()
            {
                if (_querying || string.IsNullOrWhiteSpace(_friend.Puuid)) return;
                _querying = true;
                try { await BattleQueryForm.QueryPlayerAsync(_friend.Puuid); }
                finally { _querying = false; }
            }

            /// <summary>用户点击观战按钮后才调用 LCU，不会自动观战任何好友。</summary>
            private async Task StartSpectateAsync(AntdUI.Button button, AntdUI.Label actionLabel)
            {
                if (_spectating || string.IsNullOrWhiteSpace(_friend.Puuid)) return;
                if (!_friend.CanSpectate)
                {
                    actionLabel.Text = "好友当前没有可观战对局";
                    LOL_GameAssistant.Helper.UiMessage.info(FindForm() ?? Program.GameMain, "好友当前没有正在进行的可观战对局。");
                    return;
                }
                _spectating = true;
                button.Enabled = false;
                actionLabel.Text = "正在向客户端发起观战...";
                try
                {
                    SpectateResult result = await _spectateService.LaunchAsync(new SpectateRequest(_friend.Puuid), _lifetime.Token);
                    if (IsDisposed) return;
                    actionLabel.Text = result.Message;
                    if (result.Succeeded) LOL_GameAssistant.Helper.UiMessage.success(Program.GameMain, result.Message);
                    else LOL_GameAssistant.Helper.UiMessage.error(Program.GameMain, result.Message);
                }
                catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested) { }
                catch (Exception ex) { if (!IsDisposed) actionLabel.Text = ex.Message; }
                finally
                {
                    _spectating = false;
                    if (!IsDisposed) button.Enabled = _friend.CanSpectate;
                }
            }

            /// <summary>创建好友卡片上的操作按钮。</summary>
            private static AntdUI.Button CreateActionButton(string text, Color color)
            {
                var button = new AntdUI.Button
                {
                    AutoSize = false,
                    Type = AntdUI.TTypeMini.Primary,
                    BackColor = color,
                    Cursor = Cursors.Hand,
                    ForeColor = Color.White,
                    Size = new Size(70, 28),
                    Text = text
                };
                return button;
            }

            /// <summary>组织好友卡片的完整状态提示文本。</summary>
            private static string BuildToolTip(string name, string? note)
            {
                return string.IsNullOrWhiteSpace(note)
                    ? $"{name}\n双击查看该好友战绩"
                    : $"{name}\n{note}\n双击查看该好友战绩";
            }

            /// <summary>将当前状态转换为显示文本。</summary>
            private static string GetStatusText(FriendProfile friend)
            {
                string status = friend.Presence switch
                {
                    FriendPresence.Online => "在线",
                    FriendPresence.Away => "离开",
                    FriendPresence.DoNotDisturb => "请勿打扰",
                    FriendPresence.Mobile => "手机在线",
                    FriendPresence.InGame => "游戏中",
                    FriendPresence.Spectating => "观战中",
                    FriendPresence.Offline => "离线",
                    _ => "状态未知"
                };

                if (!string.IsNullOrWhiteSpace(friend.GameQueueType) && friend.Presence == FriendPresence.InGame)
                {
                    status += $" · {friend.GameQueueType}";
                }
                return status;
            }

            /// <summary>取得当前状态对应的显示颜色。</summary>
            private static Color GetStatusColor(FriendPresence presence)
            {
                return presence switch
                {
                    FriendPresence.Online or FriendPresence.Mobile => Color.FromArgb(46, 125, 50),
                    FriendPresence.Away or FriendPresence.DoNotDisturb => Color.FromArgb(245, 124, 0),
                    FriendPresence.InGame or FriendPresence.Spectating => Color.FromArgb(30, 136, 229),
                    _ => Color.FromArgb(158, 158, 158)
                };
            }

            /// <summary>异步加载英雄或玩家头像并更新控件。</summary>
            private async Task LoadAvatarAsync(RoundPictureBox box, int iconId, IProfileIconService profileIconService)
            {
                if (iconId <= 0) return;
                try
                {
                    byte[]? bytes = await profileIconService.GetProfileIconAsync(iconId, _lifetime.Token);
                    if (bytes == null || bytes.Length == 0) return;
                    using var memory = new MemoryStream(bytes);
                    using var temp = Image.FromStream(memory);
                    var image = new Bitmap(temp);
                    if (box.IsDisposed)
                    {
                        image.Dispose();
                        return;
                    }
                    box.Image = image;
                }
                catch
                {
                    // 好友头像加载失败不影响好友状态和查询功能。
                }
            }
        }
    }
}
