using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.Ranked;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using ToolTip = LOL_GameAssistant.Helper.UiToolTip;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>固定高度的摘要行。选中只是 UI 状态，网络加载由查询页统一管理。</summary>
internal sealed class MatchHistoryListRow : UserControl, IThemeAware
{
    private readonly MatchParticipant? _mine;
    private MatchHonors _honors = new(null, [], false);
    private readonly string _champion;
    private readonly RankedLpStore _lpStore;
    private readonly string _puuid;
    private readonly MatchRowImages _images;
    private readonly ToolTip _tip = new();
    private bool _hover;
    private bool _selected;
    internal MatchHistoryGame Game { get; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Selected
    { get => _selected; set { _selected = value; Invalidate(); } }

    internal event Action<MatchHistoryGame>? Activated;

    internal MatchHistoryListRow(MatchHistoryGame game, string puuid, IGameAssetService assets, IChampionCatalog champions, RankedLpStore? lpStore = null)
    {
        Game = game; _mine = game.GetParticipant(puuid);
        _lpStore = lpStore ?? RankedLpStore.Shared; _puuid = puuid;
        _lpStore.Changed += OnLpChanged;
        _champion = _mine == null ? "英雄未提供" : champions.GetDisplayName(_mine.championId);
        if (string.IsNullOrWhiteSpace(_champion)) _champion = _mine == null ? "英雄未提供" : $"英雄 {_mine.championId}";
        Font = new Font(UiMetrics.FontFamily, 10F);
        _images = new(assets, () => { if (!IsDisposed) Invalidate(); });
        SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Cursor = Cursors.Hand; TabStop = true;
        Margin = Padding.Empty;
        Height = 50; MinimumSize = new Size(260, 0);
        SetHonors(MatchHonorCalculator.ForPlayer(game, _mine));
        ApplyTheme(UiTheme.Palette);
    }

    private string ResultText => !Game.IsCompletedGame() ? "重开" : _mine?.stats is not { HasWinResult: true } ? "未知" : _mine.IsWin() ? "胜利" : "失败";
    private string KdaText => _mine?.stats is { HasKdaResult: true } ? _mine.GetKdaText() : "—";
    internal string? LpText => Game.QueueId is not (420 or 440) ? null : _lpStore.Get(Game.PlatformId, _puuid, Game.GameId) is int delta ? $"{delta:+0;-0;0} LP" : "胜点 —";

    private void OnLpChanged()
    {
        if (IsDisposed || Disposing) return;
        if (!IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { if (!IsDisposed) SetHonors(_honors); })); }
        catch (InvalidOperationException) { }
    }

    internal MatchHonors Honors => _honors;

    internal void ApplyDetailHonors(MatchDetail detail, string puuid)
    {
        if (detail.GameId == Game.GameId && detail.GetParticipant(puuid) is { } player)
            SetHonors(MatchHonorCalculator.ForPlayer(detail, player));
    }

    private void SetHonors(MatchHonors honors)
    {
        _honors = honors;
        AccessibleName = $"{ResultText} · {_champion} · {Game.GetModeText()} · {KdaText} · {honors.Text}" + (LpText == null ? "" : " · " + LpText);
        _tip.SetToolTip(this, $"{AccessibleName}\n{CreatedText}\n{MatchHonorCalculator.Explanation}" +
            (honors.MvpEvaluated ? "" : "\nMVP 暂无法评选，需完整双方数据与明确胜负。") +
            (LpText == "胜点 —" ? "\n该场没有可核对的赛前赛后快照；结算同步后会自动更新，未采集的历史对局无法反推。"
                : LpText != null ? "\n胜负场次已核对仅增加该局；数值为赛前赛后段位积分差（跨小段按100LP折算）。升降段重置、惩罚或补偿也可能影响该差值，不代表服务器单独发放的对局奖励。" : "") + "\n点击加载本局详情，列表位置不变。");
        Invalidate();
    }

    private string CreatedText
    {
        get
        {
            try { return Game.GameCreation > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(Game.GameCreation).ToLocalTime().ToString("MM-dd HH:mm") : "时间未知"; }
            catch (ArgumentOutOfRangeException) { return "时间未知"; }
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetHonors(_honors);
    }

    internal void LoadIcons()
    {
        if (IsDisposed || _mine == null) return;
        _ = _images.LoadAsync("champion", _mine.championId);
        _ = _images.LoadAsync("spell", _mine.Spell1Id); _ = _images.LoadAsync("spell", _mine.Spell2Id);
        if (_mine.stats is { } s)
            foreach (int item in new[] { s.item0, s.item1, s.item2, s.item3, s.item4, s.item5, s.item6 }) _ = _images.LoadAsync("item", item);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    { base.OnDpiChangedAfterParent(e); Height = 50 * DeviceDpi / 96; }

    protected override void OnMouseEnter(EventArgs e)
    { _hover = true; Invalidate(); base.OnMouseEnter(e); }

    protected override void OnMouseLeave(EventArgs e)
    { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    private bool _keyboardFocus;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _keyboardFocus = false;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        _keyboardFocus = MouseButtons == MouseButtons.None;
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
        _keyboardFocus = false;
        Invalidate();
        Activated?.Invoke(Game);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            _keyboardFocus = true;
            Invalidate();
            e.Handled = true;
            e.SuppressKeyPress = true;
            Activated?.Invoke(Game);
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = UiTheme.Palette; int S(int n) => n * DeviceDpi / 96;
        var painter = WallpaperPainter.For(this);
        bool classicDark = p.IsDark && !WallpaperPainter.UsesGlass(this);
        bool backdrop = WallpaperPainter.DrawBackdrop(this, e);
        Color resultColor = ResultText switch
        {
            "胜利" => classicDark ? Color.FromArgb(40, 182, 143) : MatchColors.Win(p),
            "失败" => classicDark ? Color.FromArgb(229, 99, 116) : MatchColors.Loss(p),
            _ => p.TextSecondary
        };
        if (!backdrop || !classicDark)
        {
            Color row = _selected ? (p.IsDark ? Color.FromArgb(22, 49, 80) : Color.FromArgb(224, 238, 255))
                : _hover ? p.SurfaceRaised : p.Surface;
            if (backdrop)
            {
                if (_hover && !_selected) row = UiAnimation.LerpColor(row, p.Accent, .07);
                row = Color.FromArgb(_selected ? 222 : _hover ? 192 : 140, row);
            }
            using var background = new SolidBrush(row);
            e.Graphics.FillRectangle(background, e.ClipRectangle);
        }
        using var stripe = new SolidBrush(_selected || _hover ? p.Accent : resultColor); e.Graphics.FillRectangle(stripe, 0, S(7), S(3), Height - S(14));
        using var line = new Pen(p.Border); e.Graphics.DrawLine(line, S(10), Height - 1, Width, Height - 1);
        using var bold = new Font(Font, FontStyle.Bold);
        using var emptySlot = classicDark && painter != null ? null
            : new SolidBrush(backdrop ? Color.FromArgb(82, p.Border) : p.SurfaceRaised);
        void DrawIcon(string kind, int id, Rectangle rect)
        {
            if (_images.Get(kind, id) is { } image) e.Graphics.DrawImage(image, rect);
            else if (emptySlot != null) e.Graphics.FillRectangle(emptySlot, rect);
        }

        foreach (var column in MatchListColumns.Get(Width, Height, DeviceDpi))
        {
            var rect = column.Bounds;
            switch (column.Title)
            {
                case "结果":
                    MatchListColumns.Text(e.Graphics, UiLanguage.T(ResultText), bold, resultColor, LpText == null ? rect : new(rect.X, S(2), rect.Width, S(24)));
                    if (LpText != null)
                    {
                        using var lpFont = new Font(UiMetrics.FontFamily, 7.5F);
                        MatchListColumns.Text(e.Graphics, LpText, lpFont, _lpStore.Get(Game.PlatformId, _puuid, Game.GameId).HasValue ? resultColor : p.TextSecondary, new(rect.X, S(26), rect.Width, S(20)));
                    }
                    break;

                case "英雄":
                    int icon = S(32), y = (Height - icon) / 2;
                    DrawIcon("champion", _mine?.championId ?? 0, new(rect.X, y, icon, icon));
                    bool spells = rect.Width >= S(190);
                    int heroWidth = Math.Max(0, rect.Width - icon - S(spells ? 38 : 14));
                    MatchListColumns.Text(e.Graphics, _champion, bold, p.TextPrimary,
                        new(rect.X + icon + S(8), _honors.Feats.Count > 0 ? S(2) : 0, heroWidth, _honors.Feats.Count > 0 ? S(24) : Height));
                    if (_honors.Feats.Count > 0)
                    {
                        using var featFont = new Font(UiMetrics.FontFamily, 7.5F, FontStyle.Bold);
                        MatchHonorBadges.Draw(e.Graphics, new(null, _honors.Feats, _honors.MvpEvaluated), featFont,
                            new(rect.X + icon + S(8), S(28), heroWidth, S(19)));
                    }
                    if (spells)
                    {
                        DrawIcon("spell", _mine?.Spell1Id ?? 0, new(rect.Right - S(25), S(7), S(16), S(16)));
                        DrawIcon("spell", _mine?.Spell2Id ?? 0, new(rect.Right - S(25), S(26), S(16), S(16)));
                    }
                    break;

                case "模式": MatchListColumns.Text(e.Graphics, UiLanguage.T(Game.GetModeText()), Font, p.TextSecondary, rect); break;
                case "K / D / A":
                    MatchListColumns.Text(e.Graphics, KdaText.Replace("/", " / "), bold, p.TextPrimary,
                        _honors.Mvp is null ? rect : new(rect.X, S(2), rect.Width, S(24)));
                    if (_honors.Mvp is not null)
                    {
                        using var badgeFont = new Font(UiMetrics.FontFamily, 7.5F, FontStyle.Bold);
                        var kdaHonors = new MatchHonors(_honors.Mvp, [], true);
                        MatchHonorBadges.Draw(e.Graphics, kdaHonors, badgeFont, new(rect.X, S(28), rect.Width - S(4), S(19)));
                    }
                    break;

                case "时长": MatchListColumns.Text(e.Graphics, Game.GameDuration > 0 ? $"{Game.GameDuration / 60}:{Game.GameDuration % 60:D2}" : "—", Font, p.TextSecondary, rect); break;
                case "时间": MatchListColumns.Text(e.Graphics, CreatedText, Font, p.TextSecondary, rect); break;
                case "出装":
                    if (_mine?.stats is { } stats)
                    {
                        int[] ids = [stats.item0, stats.item1, stats.item2, stats.item3, stats.item4, stats.item5, stats.item6];
                        for (int i = 0; i < ids.Length; i++) DrawIcon("item", ids[i], new(rect.X + i * S(27), (Height - S(23)) / 2, S(23), S(23)));
                    }
                    break;
            }
        }
        MatchListColumns.Text(e.Graphics, "›", Font, _selected ? p.Accent : p.TextSecondary, new(Width - S(22), 0, S(20), Height));
        if (Focused && _keyboardFocus && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -2, -2), p.Accent, BackColor);
    }

    public void ApplyTheme(ThemePalette palette)
    { BackColor = palette.Surface; ForeColor = palette.TextPrimary; Invalidate(); }

    protected override void Dispose(bool disposing)
    { if (disposing) { _lpStore.Changed -= OnLpChanged; _images.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }
}
