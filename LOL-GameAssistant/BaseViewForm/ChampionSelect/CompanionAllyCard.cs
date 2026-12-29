using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.MatchAnalysis;
using LOL_GameAssistant.Domain.Ranked;
using LOL_GameAssistant.Helper;
using System.Drawing.Drawing2D;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>选人侧栏的一名队友。英雄选择、资料和战绩可以独立到达。</summary>
internal sealed class CompanionAllyCard : Control
{
    private readonly ToolTip _tip;
    private readonly MatchRowImages? _portraits;
    private readonly string _slot;
    private bool _highlighted;
    private string _name, _rank = "", _fullRank = "", _role = "", _pick = "", _status;
    private string _grade = "", _kda = "", _rate = "", _scope = "", _detail = "";
    private RecentPerformanceLabel _rating;
    private int _portraitId;
    private bool _intent;
    internal int CellId { get; }
    internal string Puuid { get; }
    internal bool IsSelf { get; }
    internal bool HasPuuid => !string.IsNullOrWhiteSpace(Puuid) && Puuid is not ("0" or "00000000-0000-0000-0000-000000000000");
    internal int ChampionId => _intent ? 0 : _portraitId;

    internal CompanionAllyCard(ChampionSelectionMember member, int index, ToolTip tip, MatchRowImages? portraits,
        bool isSelf = false)
    {
        DoubleBuffered = ResizeRedraw = true;
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
        _tip = tip;
        _portraits = portraits;
        _slot = index.ToString("00");
        CellId = member.CellId;
        Puuid = member.Puuid;
        IsSelf = isSelf;
        _name = isSelf ? Local("自己", "You") : !HasPuuid ? Local("匿名队友", "Anonymous ally") : Local($"队友 {index}", $"Ally {index}");
        _status = !isSelf && !HasPuuid ? Local("客户端未公开队友资料", "Profile hidden by client")
            : Local("正在加载近期战绩…", "Loading recent matches…");
    }

    private static string Local(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    internal void UpdatePick(ChampionSelectionMember member, IChampionCatalog champions)
    {
        int id = member.ChampionId > 0 ? member.ChampionId : member.ChampionPickIntent;
        bool intent = member.ChampionId <= 0 && id > 0;
        string role = member.AssignedPosition.ToUpperInvariant() switch
        {
            "TOP" => Local("上单", "Top"), "JUNGLE" => Local("打野", "JG"),
            "MIDDLE" or "MID" => Local("中单", "Mid"), "BOTTOM" or "BOT" => Local("下路", "Bot"),
            "UTILITY" or "SUPPORT" => Local("辅助", "Sup"), _ => ""
        };
        if (id == _portraitId && intent == _intent && role == _role && _pick.Length > 0) return;
        _portraitId = id;
        _intent = intent;
        _role = role;
        _pick = id > 0 ? champions.GetDisplayName(id) : Local("待选", "Picking");
        if (string.IsNullOrWhiteSpace(_pick)) _pick = $"#{id}";
        if (intent) _pick = Local("预选 ", "Hover ") + _pick;
        if (id > 0 && _portraits != null) _ = _portraits.LoadAsync("champion", id);
        Publish();
    }

    internal void SetName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        _name = IsSelf ? Local("我 · ", "You · ") + name : name;
        Publish();
    }

    internal void SetHighlighted(bool highlighted)
    {
        if (_highlighted == highlighted) return;
        _highlighted = highlighted;
        Invalidate();
    }

    internal void SetRank(RankedQueue? queue)
    {
        _fullRank = UiLanguage.T(RankedDisplayFormatter.FormatSoloQueue(queue, UiLanguage.IsEnglish));
        _rank = RankedDisplayRules.HasRank(queue)
            ? UiLanguage.T(RankedDisplayFormatter.FormatCompact(queue, UiLanguage.IsEnglish)) + $" · {queue!.LeaguePoints} LP"
            : _fullRank;
        Publish();
    }

    internal void SetStatus(string text)
    {
        _status = text;
        Publish();
    }

    internal void SetRating(RecentModePerformanceAssessment assessment)
    {
        _status = "";
        _rating = assessment.IsReferenceOnly ? RecentPerformanceLabel.InsufficientData : assessment.Label;
        _grade = Local(RecentPerformanceLabelFormatter.GetText(assessment), _rating switch
        {
            RecentPerformanceLabel.Upper => "Strong", RecentPerformanceLabel.Medium => "Fair",
            RecentPerformanceLabel.Lower => "Weak", RecentPerformanceLabel.Human => "Poor",
            _ => assessment.IsReferenceOnly ? "Reference" : "Limited"
        });
        if (assessment.HasEnoughSample) _grade += $" {assessment.Score}";
        _kda = assessment.SampleSize > 0 ? ChampSelectKdaAnnouncementBuilder.FormatKda(assessment.Kda) : "—";
        _rate = assessment.HasWinRate ? $"{assessment.WinRate:0.#}%" : "—";
        _scope = assessment.UsesAllModes ? Local("全模式参考", "All modes")
            : Local($"同模式 {assessment.SampleSize} 场", $"{assessment.SampleSize} games");
        _detail = UiLanguage.IsEnglish ? assessment.EnglishDetail : UiLanguage.T(assessment.Detail);
        if (assessment.Tags.Count > 0) _detail = string.Join(" · ", assessment.Tags.Select(UiLanguage.T)) + "\n" + _detail;
        Publish();
    }

    private void Publish()
    {
        string summary = _status.Length > 0 ? _status : $"KDA {_kda}   {Local("胜率", "WR")} {_rate}   {_scope}";
        AccessibleName = string.Join("\n", new[] { _name, $"{_role} {_pick}".Trim(), _fullRank, summary, _grade }
            .Where(s => s.Length > 0));
        _tip.SetToolTip(this, _detail.Length > 0 ? AccessibleName + "\n" + _detail : AccessibleName);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        if (Width < Px(140) || Height < Px(50)) return;
        var g = e.Graphics;
        var p = UiTheme.Palette;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var title = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, 8.25f);
        using var value = new Font(small, FontStyle.Bold);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        int Measure(string s, Font font) => TextRenderer.MeasureText(g, s, font, Size.Empty, flags).Width;
        void Draw(string s, Font font, Color color, Rectangle box, TextFormatFlags align = TextFormatFlags.Left)
        {
            if (box.Width > 0) TextRenderer.DrawText(g, s, font, box, color, flags | align);
        }
        void Fill(Rectangle box, int radius, Color color)
        {
            using var path = GradientPanel.RoundedRect(box, Px(radius));
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        var surface = new Rectangle(0, 0, Width - 1, Height - 1);
        Fill(surface, 8, p.SurfaceRaised);
        if (_highlighted)
        {
            Fill(surface, 8, Color.FromArgb(p.IsDark ? 32 : 18, p.Accent));
            using var outline = GradientPanel.RoundedRect(surface, Px(8));
            using var accent = new Pen(p.Accent, Px(2)) { Alignment = PenAlignment.Inset };
            g.DrawPath(accent, outline);
        }
        int left = Px(9), right = Width - left;
        int bottom = Height - Px(22) - Math.Max(0, (Height - Px(66)) / 6);
        int side = Math.Min(Px(38), bottom - Px(7));
        var icon = new Rectangle(left, (bottom - side + Px(2)) / 2, side, side);
        if (_portraits?.Get("champion", _portraitId) is Image portrait)
        {
            using var clip = GradientPanel.RoundedRect(icon, Px(7));
            var state = g.Save();
            g.SetClip(clip);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(portrait, icon);
            g.Restore(state);
        }
        else
        {
            Fill(icon, 7, Color.FromArgb(32, p.Accent));
            Draw(_role.Length == 0 ? _slot : _role, value, p.Accent, icon, TextFormatFlags.HorizontalCenter);
        }

        int x = icon.Right + Px(8), mid = icon.Top + icon.Height / 2;
        int titleRight = right;
        if (_grade.Length > 0)
        {
            Color ink = _rating switch
            {
                RecentPerformanceLabel.Upper => p.IsDark ? Color.FromArgb(95, 222, 181) : Color.FromArgb(0, 117, 85),
                RecentPerformanceLabel.Medium => p.Accent,
                RecentPerformanceLabel.Lower or RecentPerformanceLabel.Human =>
                    p.IsDark ? Color.FromArgb(255, 178, 122) : Color.FromArgb(166, 73, 15),
                _ => p.TextSecondary
            };
            int w = Math.Min(Measure(_grade, value) + Px(12), (right - x) / 2);
            var badge = new Rectangle(right - w, mid - Px(18), w, Px(18));
            Fill(badge, 5, Color.FromArgb(p.IsDark ? 40 : 24, ink));
            Draw(_grade, value, ink, badge, TextFormatFlags.HorizontalCenter);
            titleRight = badge.Left - Px(5);
        }
        Draw(_name, title, p.TextPrimary, new Rectangle(x, mid - Px(18), titleRight - x, Px(18)));
        string rank = _rank.Length == 0 ? _role : _rank;
        int pickWidth = Math.Min(Measure(_pick, small) + Px(2), (right - x) / 2);
        Draw(rank, small, p.TextSecondary, new Rectangle(x, mid, right - x - pickWidth - Px(4), Px(18)));
        Draw(_pick, small, _intent || _portraitId <= 0 ? p.TextSecondary : p.Accent,
            new Rectangle(right - pickWidth, mid, pickWidth, Px(18)), TextFormatFlags.Right);

        if (Height >= Px(76))
        {
            using var rule = new Pen(p.Border);
            g.DrawLine(rule, left, bottom - Px(4), right, bottom - Px(4));
        }
        var stats = new Rectangle(left, bottom, right - left, Px(18));
        if (_status.Length > 0)
        {
            Draw(_status, small, p.TextSecondary, stats);
            return;
        }
        string kda = $"KDA {_kda}", rate = $"{Local("胜率", "WR")} {_rate}";
        int first = Math.Min(Measure(kda, value) + Px(2), stats.Width / 3);
        int last = Math.Min(Measure(_scope, small) + Px(2), stats.Width / 3);
        Draw(kda, value, p.TextPrimary, stats with { Width = first });
        Draw(rate, value, p.TextPrimary, stats with { X = left + first, Width = stats.Width - first - last }, TextFormatFlags.HorizontalCenter);
        Draw(_scope, small, p.TextSecondary, stats with { X = right - last, Width = last }, TextFormatFlags.Right);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _tip.SetToolTip(this, null);
            Tag = null;
        }
        base.Dispose(disposing);
    }
}
