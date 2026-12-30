using LOL_GameAssistant.Domain.Settings;
using LOL_GameAssistant.Helper;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>Panoramic view of the existing roster. Player cards remain owned by their team panels.</summary>
internal sealed partial class LiveGameWorkspace : UserControl, IThemeAware
{
    private static readonly string[] Roles = ["上路", "打野", "中路", "下路", "辅助"];
    private readonly System.Windows.Forms.Panel _canvas = new() { Dock = DockStyle.Fill, AutoScroll = false, Name = "layoutCanvas" };
    private readonly Dictionary<LivePlayerForm, string> _manualRoles = new();
    private LivePlayerForm[] _blue = [], _red = [];
    private LiveGameLayout _layout;
    private TableLayoutPanel? _table;
    private string? _self;
    private bool _sidesKnown = true;
    private bool _building;
    private string _language = UiLanguage.Mode;
    private readonly Font _bodyFont = new(UiMetrics.FontFamily, 9);

    private readonly Action<string> _queryPlayer;

    private readonly bool _ownerBatchesUpdates;

    internal LiveGameWorkspace(Action<string>? queryPlayer = null, bool ownerBatchesUpdates = false)
    {
        _ownerBatchesUpdates = ownerBatchesUpdates;
        _queryPlayer = queryPlayer ?? (id => { _ = BattleQueryForm.QueryPlayerAsync(id); });
        DoubleBuffered = true;
        Font = _bodyFont;
        Controls.Add(_canvas);
        HandleCreated += RefreshLanguage;
        UiLanguage.Changed += RefreshLanguage;
        Disposed += (_, _) =>
        {
            UiLanguage.Changed -= RefreshLanguage;
            foreach (var player in _blue.Concat(_red)) Unsubscribe(player);
            _bodyFont.Dispose();
        };
    }

    internal LiveGameLayout LayoutMode => _layout;

    private void RefreshLanguage(object? sender, EventArgs e)
    {
        // 全景使用的原始卡片可能尚未创建句柄，不能依赖其语言事件来刷新悬停缓存。
        if (_language == UiLanguage.Mode) return;
        _language = UiLanguage.Mode;
        RefreshData();
    }

    internal void SetLayout(LiveGameLayout layout)
    {
        if (_layout == layout) return;
        _layout = layout;
        Build();
    }

    internal void SetPlayers(LivePlayerForm[] blue, LivePlayerForm[] red, string? self = null,
        HashSet<LivePlayerForm>? dirty = null, bool sidesKnown = true)
    {
        self = string.IsNullOrWhiteSpace(self) ? null : self;
        bool changed = !_blue.SequenceEqual(blue) || !_red.SequenceEqual(red) || _self != self || _sidesKnown != sidesKnown;
        _sidesKnown = sidesKnown;
        _self = self;
        if (changed)
        {
            foreach (var player in _blue.Concat(_red)) Unsubscribe(player);
            _blue = blue; _red = red;
            if (!_ownerBatchesUpdates)
                foreach (var player in _blue.Concat(_red)) player.OverviewChanged += PlayerChanged;
            foreach (var removed in _manualRoles.Keys.Except(_blue.Concat(_red)).ToArray()) _manualRoles.Remove(removed);
            Build();
        }
        // 客户端补齐或修正位置时可能沿用原卡片实例，需要同步对位列和分路提示。
        else if (_table != null && _table.Controls.OfType<PlayerTile>()
            .Any(t => (dirty == null || dirty.Contains(t.Player)) && t.Role != PositionFor(t.Player))) Build();
        else RefreshData(dirty);
    }

    private void Unsubscribe(LivePlayerForm player) => player.OverviewChanged -= PlayerChanged;

    private void PlayerChanged(object? sender, EventArgs e)
    {
        if (_building || IsDisposed || _table == null || sender is not LivePlayerForm player) return;
        var tile = _table.Controls.OfType<PlayerTile>().FirstOrDefault(t => t.Player == player);
        if (tile == null) return;
        if (tile.Role != PositionFor(player)) Build();
        else tile.RefreshData();
    }

    private void Build()
    {
        if (_building || IsDisposed) return;
        _building = true;
        SuspendLayout();
        try
        {
            ControlLifetime.ClearAndDispose(_canvas);
            int columns = Math.Max(5, Math.Max(_blue.Length, _red.Length));
            _table = new TableLayoutPanel
            {
                Name = "layoutGrid", Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(3), ColumnCount = columns, RowCount = 2
            };
            for (int i = 0; i < columns; i++) _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < 2; i++) _table.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            if (_blue.Length + _red.Length == 0)
            {
                var empty = new Label { Text = "等待进入大厅、选人或对局", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
                _table.Controls.Add(empty, 0, 0);
                _table.SetColumnSpan(empty, columns);
                _table.SetRowSpan(empty, 2);
            }
            else
            {
                // 固定阵营行，身份补齐后只改变本人的视觉标记。
                AddTeam(_blue, false, 0);
                AddTeam(_red, true, 1);
            }
            _canvas.Controls.Add(_table);
            ApplyTheme(UiTheme.Palette);
        }
        finally { _building = false; ResumeLayout(true); }
        RefreshData();
    }

    internal string PositionFor(LivePlayerForm player) => _manualRoles.GetValueOrDefault(player, player.LayoutPosition);

    private void AddTeam(LivePlayerForm[] players, bool red, int row)
    {
        // Reserve recognized lanes before filling gaps with duplicates or unknowns.
        var slots = new LivePlayerForm?[_table!.ColumnCount];
        foreach (var player in players.OrderByDescending(_manualRoles.ContainsKey))
        {
            int lane = Array.IndexOf(Roles, PositionFor(player));
            if (lane >= 0) slots[lane] ??= player;
        }
        var remaining = new Queue<LivePlayerForm>(players.Where(p => !slots.Contains(p)));
        for (int column = 0; column < slots.Length; column++)
        {
            var player = slots[column] ?? (remaining.TryDequeue(out var extra) ? extra : null);
            if (player == null) continue;
            bool self = _self != null && player.Puuid == _self;
            var tile = new PlayerTile(player, red, self, PositionFor(player), _manualRoles.ContainsKey(player), _sidesKnown)
            {
                Dock = DockStyle.Fill, Margin = new Padding(3, 4, 3, 4), TabStop = true,
                HighlightRelated = HighlightRelated
            };
            void Query()
            {
                if (!tile.IsDisposed && !player.IsDisposed && player.QueryIdentity is { } id)
                    _queryPlayer(id);
            }
            tile.QueryPlayer = Query;
            var actions = Roles.Select(role => (role, (Action)(() =>
            {
                // 同队同一分路只能有一名手动指定的玩家。后选者优先，原占位者恢复客户端分路。
                foreach (var teammate in players)
                    if (_manualRoles.GetValueOrDefault(teammate) == role) _manualRoles.Remove(teammate);
                _manualRoles[player] = role;
                Build();
            }), true)).ToList();
            actions.Insert(0, ("手动指定位置", () => { }, false));
            actions.Add(("恢复识别位置", () => { _manualRoles.Remove(player); Build(); }, true));
            if (!self && player.QueryIdentity != null && _self != null)
                actions.Insert(0, ("交手档案", () =>
                {
                    if (!tile.IsDisposed && !player.IsDisposed && player.CanOpenArchive)
                        player.OpenTagDetails(tile, tile.ClientRectangle, "交手档案");
                }, true));
            if (player.QueryIdentity != null)
                actions.Insert(0, ("玩家画像", () =>
                {
                    if (!tile.IsDisposed && !player.IsDisposed && player.QueryIdentity != null)
                        player.OpenTagDetails(tile, tile.ClientRectangle, "玩家画像");
                }, true));
            actions.Insert(0, ("查询玩家战绩", Query, player.QueryIdentity != null));
            var menu = actions.ToArray();
            UiContextMenu.Bind(tile, menu);
            tile.ShowMenu = point => UiContextMenu.Open(tile, point, menu);
            _table.Controls.Add(tile, column, row);
        }
    }

    private void HighlightRelated(PlayerTile? source, bool group)
    {
        if (_building || IsDisposed || _table == null) return;
        foreach (var tile in _table.Controls.OfType<PlayerTile>())
        {
            // 未识别分路或同路有多人时，不把补位到同列的玩家误当作对位。
            bool match = source != null && tile != source && (group
                ? source.RedTeam == tile.RedTeam && source.Player.LayoutGroup.Length > 0 &&
                    source.Player.LayoutGroup == tile.Player.LayoutGroup
                : source.RedTeam != tile.RedTeam && Roles.Contains(source.Role) && source.Role == tile.Role &&
                    _table.GetColumn(tile) == _table.GetColumn(source));
            tile.SetHighlight(match, group);
        }
    }

    private void RefreshData(HashSet<LivePlayerForm>? dirty = null)
    {
        if (_building || IsDisposed) return;
        if (_table != null)
        {
            foreach (var tile in _table.Controls.OfType<PlayerTile>())
                if (dirty == null || dirty.Contains(tile.Player)) tile.RefreshData();
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        BackColor = _canvas.BackColor = palette.Surface;
        foreach (var label in Descendants(this).OfType<Label>())
        {
            label.BackColor = palette.SurfaceRaised;
            label.ForeColor = palette.TextPrimary;
        }
        foreach (var visual in Descendants(this).OfType<PaintedPanel>()) visual.ApplyTheme(palette);
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
