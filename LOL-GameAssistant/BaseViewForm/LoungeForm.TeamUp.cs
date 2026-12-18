using LOL_GameAssistant.Application.TeamUp;
using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>
/// 「人才市场」页签：WeGame 组队大厅的房间列表。
/// 数据链路 = TeamUp HTTP 取列表 → 房主 roleid 派生 key 解 room_id → LCU 进房。
/// </summary>
public sealed partial class LoungeForm
{
    private static readonly (string Name, int Area)[] TeamUpAreas =
    [
        // 与 WeGame 人才市场页面使用的 LOLAreaList 大区 ID 保持一致。
        ("艾欧尼亚", 1), ("比尔吉沃特", 2), ("祖安", 3), ("诺克萨斯", 4),
        ("班德尔城", 5), ("德玛西亚", 6), ("皮尔特沃夫", 7), ("战争学院", 8),
        ("弗雷尔卓德", 9), ("巨神峰", 10), ("雷瑟守备", 11), ("无畏先锋", 12),
        ("裁决之地", 13), ("黑色玫瑰", 14), ("暗影岛", 15), ("恕瑞玛", 16),
        ("钢铁烈阳", 17), ("水晶之痕", 18), ("均衡教派", 19), ("扭曲丛林", 20),
        ("教育网专区", 21), ("影流", 22), ("守望之海", 23), ("征服之海", 24),
        ("卡拉曼达", 25), ("巨龙之巢", 26), ("皮城警备", 27), ("男爵领域", 30),
        ("峡谷之巅", 31), ("海斗之巅", 66),
    ];
    private static readonly KeyValuePair<int, string>[] TeamUpModes = TeamUpMode.All.ToArray();

    private readonly ITeamUpService _teamUp;
    private readonly Func<Task<bool>> _closeWeGame;
    private readonly AntdUI.Input _teamUpCookie = new()
    {
        Dock = DockStyle.Fill,
        PlaceholderText = "粘贴 tgp_id=...; tgp_biz_ticket=...（留空 = 自动读缓存 / 扫 WeGame 内存）",
    };
    private readonly AntdUI.Button _teamUpConnect = new()
    {
        Name = "teamUpConnect",
        Text = "连接",
        Dock = DockStyle.Fill,
        Type = AntdUI.TTypeMini.Primary,
    };
    private readonly AntdUI.Select _teamUpArea = new()
    {
        Dock = DockStyle.Fill,
        List = true,
        DropDownArrow = true,
    };
    private readonly AntdUI.Select _teamUpMode = new()
    {
        Name = "teamUpMode",
        Dock = DockStyle.Fill,
        List = true,
        DropDownArrow = true,
    };
    private readonly AntdUI.Input _teamUpSearch = new()
    {
        Name = "teamUpSearch",
        Dock = DockStyle.Fill,
        AllowClear = true,
        PlaceholderText = "关键词：房名或房主",
    };
    private readonly AntdUI.Button _teamUpRefresh = new()
    {
        Name = "teamUpRefresh",
        Text = "刷新",
        Dock = DockStyle.Fill,
    };
    private readonly AntdUI.Button _teamUpCreate = new()
    {
        Name = "teamUpCreateRoom",
        Text = "创建房间",
        Dock = DockStyle.Fill,
        Type = AntdUI.TTypeMini.Primary,
    };
    private readonly AntdUI.Label _teamUpStatus = new()
    {
        Name = "teamUpStatus",
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "未连接：点「连接」自动读缓存或扫 WeGame 内存",
    };
    private readonly AntdUI.Label _teamUpFilterStatus = new()
    {
        Name = "teamUpFilterStatus",
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight,
    };
    private readonly FlowLayoutPanel _teamUpFlow = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        WrapContents = true,
        Padding = new Padding(2, 6, 2, 2),
    };
    private readonly List<TeamUpCard> _teamUpCards = [];
    private readonly List<TeamUpRoom> _teamUpRooms = [];
    private string? _teamUpPinnedRoomId;
    private bool _teamUpPinnedIsOwn;
    private bool _teamUpBusy;
    private bool _teamUpLoaded;
    private bool _teamUpHasRoomList;
    private Control? _teamUpRoot;

    private Control BuildTeamUpPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));

        var cookieRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        cookieRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cookieRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        cookieRow.Controls.Add(_teamUpCookie, 0, 0);
        cookieRow.Controls.Add(_teamUpConnect, 1, 0);
        root.Controls.Add(cookieRow, 0, 0);

        foreach ((string name, _) in TeamUpAreas) _teamUpArea.Items.Add(name);
        _teamUpArea.SelectedIndex = 0;

        _teamUpMode.Items.Add("全部模式");
        foreach (KeyValuePair<int, string> mode in TeamUpModes) _teamUpMode.Items.Add(mode.Value);
        _teamUpMode.SelectedIndex = 0;

        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        bar.Controls.Add(_teamUpArea, 0, 0);
        bar.Controls.Add(_teamUpMode, 1, 0);
        bar.Controls.Add(_teamUpSearch, 2, 0);
        bar.Controls.Add(_teamUpCreate, 3, 0);
        bar.Controls.Add(_teamUpRefresh, 4, 0);
        root.Controls.Add(bar, 0, 1);

        root.Controls.Add(_teamUpFlow, 0, 2);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        footer.Controls.Add(_teamUpStatus, 0, 0);
        footer.Controls.Add(_teamUpFilterStatus, 1, 0);
        root.Controls.Add(footer, 0, 3);

        _teamUpConnect.Click += async (_, _) => await ConnectTeamUpAsync(manual: true);
        _teamUpRefresh.Click += async (_, _) => await ReloadTeamUpAsync();
        _teamUpCreate.Click += async (_, _) => await CreateTeamUpRoomAsync();
        _teamUpMode.SelectedIndexChanged += (_, _) => ApplyTeamUpFilters();
        _teamUpSearch.TextChanged += (_, _) => ApplyTeamUpFilters();
        _teamUpArea.SelectedIndexChanged += async (_, _) =>
        {
            _teamUpHasRoomList = false;
            _teamUpFilterStatus.Text = "";
            RenderTeamUpRooms([]);
            if (!_teamUp.IsConnected) return;
            await ConnectTeamUpAsync(manual: false);
        };

        // 页签第一次显示时才去拿凭据，避免拖慢休息室的启动速度
        root.VisibleChanged += async (_, _) =>
        {
            if (!root.Visible || _teamUpLoaded) return;
            _teamUpLoaded = true;
            await ConnectTeamUpAsync(manual: false);
        };

        _teamUpRoot = root;
        return root;
    }

    private int SelectedTeamUpArea()
    {
        int index = _teamUpArea.SelectedIndex;
        return index >= 0 && index < TeamUpAreas.Length ? TeamUpAreas[index].Area : 1;
    }

    private async Task ConnectTeamUpAsync(bool manual)
    {
        if (_teamUpBusy) return;
        SetTeamUpBusy(true);
        _teamUpStatus.Text = manual ? "正在验证粘贴的凭据…" : "正在获取凭据（缓存 → 内存扫描）…";
        try
        {
            string? pasted = manual ? _teamUpCookie.Text : null;
            bool ok = await _teamUp.ConnectAsync(pasted, allowScan: true, SelectedTeamUpArea());
            _teamUpStatus.Text = _teamUp.LastStatus;
            if (!ok) return;
            _teamUpCookie.Text = "";
            // 只有用户主动点击「连接」且验证成功才退出；切换大区或打开页签不会退出。
            bool weGameClosed = !manual || await _closeWeGame();
            await LoadTeamUpRoomsAsync();
            if (!weGameClosed) _teamUpStatus.Text += " · WeGame 未能自动退出";
        }
        catch (Exception ex)
        {
            _teamUpStatus.Text = "连接失败：" + ex.Message;
        }
        finally
        {
            SetTeamUpBusy(false);
        }
    }

    private async Task ReloadTeamUpAsync()
    {
        if (_teamUpBusy) return;
        SetTeamUpBusy(true);
        _teamUpStatus.Text = "正在拉取房间列表…";
        try
        {
            await LoadTeamUpRoomsAsync();
        }
        catch (Exception ex)
        {
            _teamUpStatus.Text = "刷新失败：" + ex.Message;
        }
        finally
        {
            SetTeamUpBusy(false);
        }
    }

    private void SetTeamUpBusy(bool busy)
    {
        _teamUpBusy = busy;
        if (IsDisposed) return;
        _teamUpConnect.Enabled = !busy;
        _teamUpArea.Enabled = !busy;
        _teamUpCreate.Enabled = !busy;
        _teamUpRefresh.Enabled = !busy;
    }

    private async Task LoadTeamUpRoomsAsync()
    {
        // 刷新始终获取当前大区列表；清空或改动筛选项无需重新请求。
        IReadOnlyList<TeamUpRoom> rooms = await _teamUp.GetRoomsAsync(null);
        _teamUpHasRoomList = true;
        RenderTeamUpRooms(rooms);
        _teamUpStatus.Text = _teamUp.LastStatus;
    }

    private void RenderTeamUpRooms(IReadOnlyList<TeamUpRoom> rooms)
    {
        TeamUpRoom[] snapshot = rooms.ToArray();
        _teamUpRooms.Clear();
        _teamUpRooms.AddRange(snapshot);
        _teamUpFlow.SuspendLayout();
        foreach (Control control in _teamUpFlow.Controls.Cast<Control>().ToArray()) control.Dispose();
        _teamUpFlow.Controls.Clear();
        _teamUpCards.Clear();

        IEnumerable<TeamUpRoom> ordered = snapshot;
        if (!string.IsNullOrEmpty(_teamUpPinnedRoomId))
        {
            TeamUpRoom? pinned = snapshot.FirstOrDefault(room =>
                string.Equals(room.RoomId, _teamUpPinnedRoomId, StringComparison.Ordinal));
            if (pinned is not null)
            {
                ordered = new[] { pinned }.Concat(snapshot.Where(room =>
                    !ReferenceEquals(room, pinned) &&
                    !string.Equals(room.RoomId, _teamUpPinnedRoomId, StringComparison.Ordinal)));
            }
        }
        foreach (TeamUpRoom room in ordered)
        {
            bool joined = !string.IsNullOrEmpty(_teamUpPinnedRoomId) &&
                string.Equals(room.RoomId, _teamUpPinnedRoomId, StringComparison.Ordinal);
            var card = new TeamUpCard(room, joined, joined && _teamUpPinnedIsOwn);
            card.JoinRequested += async (_, r) => await JoinTeamUpRoomAsync(r);
            card.ApplyTheme(UiTheme.Palette);
            _teamUpCards.Add(card);
            _teamUpFlow.Controls.Add(card);
        }

        ApplyTeamUpFilters();
        _teamUpFlow.ResumeLayout();
    }

    private void ApplyTeamUpFilters()
    {
        if (!_teamUpHasRoomList) return;
        int modeIndex = _teamUpMode.SelectedIndex - 1;
        int? selectedMode = modeIndex >= 0 && modeIndex < TeamUpModes.Length
            ? TeamUpModes[modeIndex].Key : null;
        string keyword = _teamUpSearch.Text.Trim();
        int shown = 0;
        _teamUpFlow.SuspendLayout();
        foreach (TeamUpCard card in _teamUpCards)
        {
            TeamUpRoom room = card.Room;
            bool matches = (selectedMode is null || room.Mode == selectedMode)
                && (keyword.Length == 0 || room.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                    || room.OwnerName.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            card.Visible = matches;
            if (matches) shown++;
        }
        _teamUpFlow.ResumeLayout();
        _teamUpFilterStatus.Text = shown == 0 && (selectedMode is not null || keyword.Length > 0)
            ? "没有符合筛选条件的房间"
            : $"显示 {shown} / {_teamUpCards.Count} 个房间";
    }

    private async Task JoinTeamUpRoomAsync(TeamUpRoom room)
    {
        if (_teamUpBusy) return;
        SetTeamUpBusy(true);
        _teamUpStatus.Text = $"正在进入「{room.Title}」…";
        try
        {
            TeamUpJoinResult result = await _teamUp.JoinAsync(room);
            if (result.Ok)
            {
                _teamUpPinnedRoomId = room.RoomId;
                _teamUpPinnedIsOwn = false;
                RenderTeamUpRooms(_teamUpRooms);
                TeamUpCard? pinnedCard = _teamUpCards.FirstOrDefault(card =>
                    string.Equals(card.Room.RoomId, room.RoomId, StringComparison.Ordinal));
                if (pinnedCard is { Visible: true }) _teamUpFlow.ScrollControlIntoView(pinnedCard);
                _teamUpStatus.Text = result.PartyId.Length >= 8
                    ? $"{result.Message} · party {result.PartyId[..8]}…"
                    : result.Message;
            }
            else
            {
                _teamUpStatus.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            _teamUpStatus.Text = "进房异常：" + ex.Message;
        }
        finally
        {
            SetTeamUpBusy(false);
        }
    }

    private async Task CreateTeamUpRoomAsync()
    {
        if (_teamUpBusy) return;
        if (!_teamUp.IsConnected)
        {
            _teamUpStatus.Text = "请先连接 WeGame 凭据再创建房间";
            return;
        }
        using var dialog = new TeamUpCreateRoomDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.SelectedRequest is null) return;
        TeamUpCreateRoomRequest request = dialog.SelectedRequest;
        SetTeamUpBusy(true);
        _teamUpStatus.Text = $"正在创建房间「{request.RoomName}」…";
        try
        {
            TeamUpCreateRoomResult result = await _teamUp.CreateRoomAsync(request);
            if (!result.Ok)
            {
                _teamUpStatus.Text = result.Message;
                return;
            }
            if (result.Room is not null)
            {
                _teamUpPinnedRoomId = result.Room.RoomId;
                _teamUpPinnedIsOwn = true;
            }
            await LoadTeamUpRoomsAsync();
            if (_teamUpPinnedRoomId is not null &&
                !_teamUpRooms.Any(room => string.Equals(room.RoomId, _teamUpPinnedRoomId, StringComparison.Ordinal)) &&
                result.Room is not null)
            {
                var rooms = new List<TeamUpRoom>(_teamUpRooms.Count + 1) { result.Room };
                rooms.AddRange(_teamUpRooms);
                RenderTeamUpRooms(rooms);
            }
            TeamUpCard? pinnedCard = _teamUpCards.FirstOrDefault(card =>
                string.Equals(card.Room.RoomId, _teamUpPinnedRoomId, StringComparison.Ordinal));
            if (pinnedCard is { Visible: true }) _teamUpFlow.ScrollControlIntoView(pinnedCard);
            _teamUpStatus.Text = result.Message;
        }
        catch (Exception ex)
        {
            _teamUpStatus.Text = "创建房间异常：" + ex.Message;
        }
        finally
        {
            SetTeamUpBusy(false);
        }
    }

    private void ApplyTeamUpTheme(ThemePalette palette)
    {
        if (_teamUpRoot is not null) _teamUpRoot.BackColor = palette.Surface;
        _teamUpFlow.BackColor = palette.Surface;
        _teamUpStatus.ForeColor = palette.TextSecondary;
        _teamUpFilterStatus.ForeColor = palette.TextSecondary;
        foreach (TeamUpCard card in _teamUpCards) card.ApplyTheme(palette);
    }
}
