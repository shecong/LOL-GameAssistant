using LOL_GameAssistant.Domain.TeamUp;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>人才市场里的房间卡片。整卡只响应右下角「进房」按钮，避免误触。</summary>
public sealed class TeamUpCard : GradientPanel
{
    private readonly AntdUI.Label _mode;
    private readonly AntdUI.Label _state;
    private readonly AntdUI.Label _title;
    private readonly AntdUI.Label _rank;
    private readonly AntdUI.Label _meta;
    private readonly AntdUI.Button _join;
    private readonly AntdUI.Label _joinedBadge;
    private readonly bool _joined;

    public TeamUpCard(TeamUpRoom room, bool joined = false, bool isOwn = false)
    {
        Room = room;
        _joined = joined;
        Size = new Size(340, 156);
        Margin = new Padding(6, 6, 6, 0);
        CornerRadius = 10;
        DrawBorder = true;
        Angle = 90F;

        _mode = MakeLabel(room.ModeName, new Rectangle(14, 12, joined ? 104 : 170, 20), 9F, bold: true);
        _state = MakeLabel(room.StateName, new Rectangle(214, 12, 112, 20), 9F);
        _state.TextAlign = ContentAlignment.MiddleRight;
        _joinedBadge = new AntdUI.Label
        {
            Name = "TeamUpJoinedBadge",
            Text = isOwn ? "我的房间" : "已加入",
            Bounds = new Rectangle(122, 10, 72, 22),
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = false,
            Visible = joined,
            BackColor = Color.FromArgb(38, 148, 86),
            ForeColor = Color.White,
            Font = new Font(UiMetrics.FontFamily, 8F, FontStyle.Bold),
        };

        _title = MakeLabel(room.Title, new Rectangle(14, 36, 312, 24), 11.5F, bold: true);
        _title.AutoEllipsis = true;

        _rank = MakeLabel("段位：" + room.RankRange, new Rectangle(14, 66, 312, 20), 9F);

        string owner = string.IsNullOrWhiteSpace(room.OwnerName) ? "未知" : room.OwnerName;
        _meta = MakeLabel($"{room.MemberSummary} · 房主 {owner}", new Rectangle(14, 92, 312, 20), 9F);

        _join = new AntdUI.Button
        {
            Text = joined ? "已加入" : room.IsJoinable ? "进房" : "不可加入",
            Bounds = new Rectangle(250, 118, 76, 30),
            Type = AntdUI.TTypeMini.Primary,
            Enabled = !joined && room.IsJoinable,
        };
        _join.Click += (_, _) => JoinRequested?.Invoke(this, Room);

        AntdUI.Label hint = MakeLabel(
            "#" + room.RoomId[..Math.Min(8, room.RoomId.Length)],
            new Rectangle(14, 122, 200, 22), 8.5F);
        hint.ForeColor = Color.Gray;

        Controls.AddRange([_joinedBadge, _mode, _state, _title, _rank, _meta, hint, _join]);
    }

    public TeamUpRoom Room { get; }

    public bool IsJoined => _joined;

    public event EventHandler<TeamUpRoom>? JoinRequested;

    private static AntdUI.Label MakeLabel(string text, Rectangle bounds, float size, bool bold = false)
        => new()
        {
            Text = text,
            Bounds = bounds,
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = new Font(UiMetrics.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
        };

    public void ApplyTheme(ThemePalette palette)
    {
        if (_joined)
        {
            StartColor = palette.IsDark ? Color.FromArgb(34, 56, 46) : Color.FromArgb(232, 247, 238);
            EndColor = palette.IsDark ? Color.FromArgb(24, 40, 32) : Color.FromArgb(244, 252, 247);
            BorderColor = palette.IsDark ? Color.FromArgb(93, 191, 134) : Color.FromArgb(46, 160, 95);
            _joinedBadge.BackColor = palette.IsDark ? Color.FromArgb(52, 160, 98) : Color.FromArgb(38, 148, 86);
            _joinedBadge.ForeColor = Color.White;
        }
        else
        {
            StartColor = palette.IsDark ? palette.SurfaceRaised : Color.FromArgb(252, 253, 255);
            EndColor = palette.IsDark ? palette.Surface : Color.White;
            BorderColor = palette.Border;
        }
        Invalidate();

        _mode.ForeColor = palette.Accent;
        _title.ForeColor = palette.TextPrimary;
        _rank.ForeColor = palette.TextSecondary;
        _meta.ForeColor = palette.TextSecondary;
        _state.ForeColor = Room.IsJoinable
            ? (palette.IsDark ? Color.FromArgb(145, 220, 164) : Color.FromArgb(46, 125, 50))
            : palette.TextSecondary;
    }
}
