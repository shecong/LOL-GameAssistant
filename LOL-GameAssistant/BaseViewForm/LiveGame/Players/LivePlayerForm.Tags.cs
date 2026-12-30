using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

public partial class LivePlayerForm
{
    private readonly Label[] _traitBadges = [TraitBadge(0), TraitBadge(1)];
    private readonly Label _selfBadge = TraitBadge(2);
    private bool _isSelfCard;
    private Color _groupColor = Color.MediumPurple;
    private string _partyExplanation = "", _partyMembers = "";
    private bool _partyInferred;
    private PremadeGroup? _partyGroup;
    private LivePlayerTagForm? _tagWindow;

    private static Label TraitBadge(int index) => new()
    {
        Name = index == 2 ? "liveSelf" : $"liveTrait{index}", AutoSize = false, Visible = false,
        Font = new Font(UiMetrics.FontFamily, 8F), TextAlign = ContentAlignment.MiddleCenter,
        AutoEllipsis = true, TextMultiLine = false, Cursor = index == 2 ? Cursors.Default : Cursors.Hand
    };

    private static string TrTag(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    internal void SetClassicSide(bool? red, string? self)
    {
        bool mine = !string.IsNullOrWhiteSpace(self) && self == Puuid;
        var color = mine ? Color.FromArgb(210, 151, 40)
            : red is null ? Color.SlateGray : red.Value ? Color.FromArgb(201, 69, 91) : Color.FromArgb(49, 124, 205);
        if (_isSelfCard == mine && _teamColor == color) return;
        _teamColor = color;
        _isSelfCard = mine;
        _selfBadge.Visible = mine;
        RecalcHeaderLayout();
        Invalidate();
    }

    private void ConfigureTagActions()
    {
        void Link(Control control, Func<string> tag)
        {
            control.Cursor = Cursors.Hand;
            control.Click += (_, _) =>
            {
                _performanceTip.Hide(control);
                OpenTagDetails(control, control.ClientRectangle, tag());
            };
        }
        Link(_encounterLabel, () => "遇到过");
        if (QueryIdentity != null)
        {
            headerPanel.Controls.Add(_profileLink);
            Link(_profileLink, () => "玩家画像");
            RefreshProfilePreview();
        }
        else _profileLink.Dispose();
        Link(lblPremadeTag, () => LayoutGroup);
        foreach (Control rating in new Control[] { lblSummary, _ratingScoreLabel, _kdaLabel })
            Link(rating, () => "综合评分");
        foreach (var badge in _traitBadges)
        {
            headerPanel.Controls.Add(badge);
            Link(badge, () => badge.Tag as string ?? "更多标签");
        }
        headerPanel.Controls.Add(_selfBadge);
        _selfBadge.BringToFront();
        _identityActions?.Attach(_selfBadge);
        _copyTip?.SetToolTip(_selfBadge, TrTag("当前登录账号。单击复制 ID，双击查战绩。", "Signed-in account. Click to copy ID. Double-click for history."));
        foreach (Control target in headerPanel.Controls.Cast<Control>().Append(headerPanel))
        {
            target.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right && CanOpenArchive)
                    OpenTagDetails(target, new Rectangle(e.Location, Size.Empty), "交手档案");
            };
        }
    }

    private void StyleTags(ThemePalette palette)
    {
        void Accent(Label label, Color color)
        {
            label.ForeColor = color;
            label.BackColor = UiAnimation.LerpColor(palette.SurfaceMuted, color, palette.IsDark ? .13 : .08);
        }
        Accent(_selfBadge, palette.IsDark ? Color.FromArgb(255, 215, 132) : Color.FromArgb(137, 86, 7));
        if (!_profileLink.IsDisposed) Accent(_profileLink, palette.IsDark ? Color.FromArgb(108, 211, 196) : Color.FromArgb(12, 112, 100));
        Accent(_encounterLabel, palette.IsDark ? Color.FromArgb(204, 175, 244) : Color.FromArgb(110, 64, 166));
        Accent(lblPremadeTag, UiAnimation.LerpColor(_groupColor, palette.TextPrimary, palette.IsDark ? .45 : .34));
        foreach (var badge in _traitBadges) Accent(badge, palette.IsDark ? Color.FromArgb(136, 203, 247) : Color.FromArgb(29, 99, 143));
    }

    private void LayoutClassicTraits(int right)
    {
        int Px(int n) => WindowLayout.Px(headerPanel, n);
        _selfBadge.Text = TrTag("我", "Me");
        if (_kdaLabel.Text != _kdaText) _kdaLabel.Text = _kdaText;
        int left = Px(8);
        if (!_profileLink.IsDisposed)
        {
            int width = Px(UiLanguage.IsEnglish ? 48 : 36);
            bool fits = right - left >= width + Px(120);
            _profileLink.Visible = fits;
            if (fits)
            {
                _profileLink.SetBounds(right - width, Px(45), width, Px(18));
                right -= width + Px(3);
            }
        }
        int desired = TextRenderer.MeasureText(_kdaText, _kdaLabel.Font).Width;
        int available = Math.Max(0, right - left);
        int space = available - Math.Min(desired, Math.Max(Px(80), available - Px(34)));
        int start = right;
        int count = LayoutTraits.Count == 0 && Math.Abs(LayoutStreak) >= 3 ? 1 : LayoutTraits.Count;
        for (int i = 0; i < _traitBadges.Length; i++)
        {
            var badge = _traitBadges[i];
            if (i >= count || space < Px(25))
            {
                badge.Visible = false;
                badge.Tag = null;
                badge.Text = "";
                continue;
            }
            string label = LayoutTraits.Count == 0 ? UiLanguage.T(StreakName()) : LayoutTraits[i];
            int width = TextRenderer.MeasureText(label, badge.Font).Width + Px(6);
            bool overflow = width + Px(i + 1 < count ? 28 : 3) > space;
            if (overflow) width = Px(22);
            string tag = overflow ? "更多标签" : LayoutTraits.Count == 0 ? StreakName() : label;
            badge.Tag = tag;
            badge.Text = overflow ? $"+{count - i}" : label;
            start -= width + Px(3);
            badge.SetBounds(start, Px(45), width, Px(18));
            badge.Visible = true;
            _performanceTip.SetToolTip(badge, TagExplanation(tag));
            space = overflow ? 0 : space - width - Px(3);
        }
        _kdaLabel.SetBounds(left, Px(44), Math.Max(1, start - left), Px(20));
    }

    internal void SetPartyEvidence(PremadeGroup? group) =>
        ApplyPremadeGroup(group?.Index, group?.Names, group?.IsInferred ?? false, group);

    private void RefreshPartyTip()
    {
        if (LayoutGroup.Length == 0) return;
        lblPremadeTag.Text = UiLanguage.T(LayoutGroup);
        string? evidence = _partyGroup?.GetHistoryExplanation(UiLanguage.IsEnglish);
        string reason = !_partyInferred
            ? TrTag("本局客户端提供了相同的房间标识。", "The client reported the same party ID for this match.")
            : !string.IsNullOrWhiteSpace(evidence) ? UiLanguage.T(evidence)
            : TrTag("近 20 场至少 2 次整组同队，不能确认本局组队。", "Same team at least twice in 20 games. Current party unconfirmed.");
        _partyExplanation = $"{lblPremadeTag.Text}  {_partyMembers}\n{reason}";
        _performanceTip.SetToolTip(lblPremadeTag, _partyExplanation);
    }

    internal string TagExplanation(string tag)
    {
        if (tag is "遇到过" or "交手档案") return EncounterPreview();
        if (tag == "综合评分") return string.IsNullOrEmpty(LayoutRatingTip) ?
            TrTag("暂无可用评分样本", "No rating sample available") : LayoutRatingTip;
        if (tag == "更多标签") return string.Join("\n\n", AllTagNames().Select(TagExplanation));
        if (LayoutGroup.Length > 0 && tag == LayoutGroup) return _partyExplanation;
        var assessment = _cachedAssessment;
        string? source = assessment?.Tags.FirstOrDefault(t => t == tag || UiLanguage.T(t) == tag);
        if (source != null && assessment != null)
        {
            string explanation = assessment.GetTagExplanation(source, UiLanguage.IsEnglish);
            if (string.IsNullOrWhiteSpace(explanation)) explanation = LayoutRatingTip;
            return $"{UiLanguage.T(source)}\n{UiLanguage.T(explanation)}";
        }
        if (Math.Abs(LayoutStreak) >= 3 && tag == StreakName())
        {
            var sample = RecentEncounterHistory?.Where(g => HistoryFilter != LiveHistoryFilter.CurrentMode ||
                MatchModeComparer.IsSameMode(_currentQueueId, _currentGameMode, g)).Take(Math.Abs(LayoutStreak)) ?? [];
            var sourceText = HistoryFilter == LiveHistoryFilter.CurrentMode ? TrTag("当前模式", "Current mode") : TrTag("全部模式", "All modes");
            return $"{UiLanguage.T(tag)} · {sourceText}\n" +
                TrTag("从最近有效对局起连续同一结果，缺失成绩时中断。", "Consecutive results from the newest match. Missing data ends the streak.") +
                "\n" + string.Join("\n", sample.Take(5).Select(game =>
                {
                    var p = EncounterPlayer.Read(game.GetParticipant(Puuid));
                    return $"{When(game.GameCreation)}  {Hero(p)}  {p.Kda ?? "—"}  {Outcome(p)}";
                }));
        }
        return UiLanguage.T(tag);
    }

    private string StreakName() => LayoutStreak > 0 ? $"{LayoutStreak}连胜" : $"{-LayoutStreak}连败";

    internal IEnumerable<string> AllTagNames()
    {
        if (LayoutGroup.Length > 0) yield return LayoutGroup;
        if (LayoutEncounter) yield return "遇到过";
        foreach (var trait in LayoutTraits) yield return trait;
        if (LayoutTraits.Count == 0 && Math.Abs(LayoutStreak) >= 3) yield return StreakName();
    }

    internal void OpenTagDetails(Control anchor, Rectangle bounds, string text)
    {
        if (IsDisposed || Disposing || anchor.IsDisposed) return;
        if (_tagWindow is { IsDisposed: false })
        {
            _tagWindow.ShowTag(text);
            _tagWindow.Activate();
            return;
        }
        var window = _tagWindow = new LivePlayerTagForm(this, text);
        window.Disposed += (_, _) => { if (_tagWindow == window) _tagWindow = null; };
        var source = anchor.RectangleToScreen(bounds);
        var work = Screen.FromRectangle(source).WorkingArea;
        int x = source.Left + source.Width / 2 - window.Width / 2;
        int y = source.Bottom + 6;
        if (y + window.Height > work.Bottom) y = source.Top - window.Height - 6;
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - window.Width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - window.Height)));
        if (anchor.FindForm() is { } owner) window.Show(owner);
        else window.Show();
    }
}
