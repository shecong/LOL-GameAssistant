using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Helper;
using Button = AntdUI.Button;
using Label = AntdUI.Label;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>两种布局共用的标签依据、画像和交手档案。只在用户打开某局时读取详情。</summary>
internal sealed class LivePlayerTagForm : BorderlessAntdWindow, IThemeAware
{
    private sealed record Row(string Time, string Game, string Side, string Result, string Self, string Other, SharedMatch Value);
    private readonly LivePlayerForm _card;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Button _tags = new() { Width = 124, Height = 38 };
    private readonly Button _profileTab = new() { Name = "playerProfileTab", Width = 130, Height = 38 };
    private LivePlayerProfileView? _profileView;
    private readonly Panel _page = new() { Dock = DockStyle.Fill, Padding = new Padding(14, 5, 14, 12) };
    private readonly Button _archive = new() { Width = 130, Height = 38 };
    private readonly Button _open = new() { Dock = DockStyle.Fill, Enabled = false, Type = AntdUI.TTypeMini.Primary };
    private readonly Button _save = new() { Dock = DockStyle.Fill, Enabled = false };
    private readonly Label _overview = new() { Name = "sharedMatchOverview", Dock = DockStyle.Fill, TextMultiLine = true };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextMultiLine = true };
    private readonly AntdUI.Input _text = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true };
    private readonly AntdUI.Input _note = new() { Dock = DockStyle.Fill, MaxLength = 200 };
    private readonly AntdUI.Select _keep = new() { Dock = DockStyle.Fill, List = true, DropDownArrow = true };
    private readonly TableLayoutPanel _history = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
    private readonly AntdUI.Table _table = new()
    {
        Name = "sharedMatchTable", Dock = DockStyle.Fill, MultipleRows = false, LostFocusClearSelection = false,
        EnableFocusNavigation = true, Bordered = true, Radius = 8
    };
    private static readonly int[] Days = [0, 30, 90, 365];
    private bool _openedFile, _loading, _saving;
    private string _selectedTag = "";
    private IReadOnlyList<SharedMatch>? _shown;
    private static string T(string zh, string en) => UiLanguage.IsEnglish ? en : UiLanguage.T(zh);

    internal LivePlayerTagForm(LivePlayerForm card, string tag)
    {
        _card = card;
        Font = new Font(UiMetrics.FontFamily, 10);
        WindowLayout.ConfigureDpi(this);
        ClientSize = new Size(795, 552);
        MinimumSize = new Size(650, 470);
        ShowInTaskbar = false;
        KeyPreview = true;
        RefreshTitles();
        _profileTab.Visible = card.QueryIdentity != null;
        _archive.Enabled = card.CanOpenArchive;
        _open.Text = T("查看对局详情", "Open match");
        _save.Text = T("保存", "Save");
        _note.PlaceholderText = T("私人备注 · 仅保存在本机，清空后保存即可删除", "Private note on this PC. Save blank to delete.");
        _note.AccessibleName = T("个人备注", "Private note");
        _keep.AccessibleName = T("这名玩家的本地交手记录保留时间", "Store this player's encounters locally");
        foreach (int d in Days)
            _keep.Items.Add(d == 0 ? T("仅近期 · 不留存", "Recent only") : T($"本机保留 {d} 天", $"Keep {d} days"));
        _keep.SelectedIndex = 0;
        var nav = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false };
        nav.Controls.AddRange([_tags, _profileTab, _archive]);
        _page.Controls.AddRange([_history, _text, nav]);
        Controls.Add(_page);
        AntdWindowChrome.AddHeader(this, useWallpaper: false);
        _history.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 65, 0, 44, 47, 45 })
            _history.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        _history.Controls.Add(_overview, 0, 0);
        _history.Controls.Add(_table, 0, 1);
        _history.Controls.Add(new Label { Dock = DockStyle.Fill, TextMultiLine = true,
            Text = T("按对局 ID 匹配双方各近 50 场有效非自定义对局。留存不参与评分。\n选择「仅近期」并保存，可清除此玩家的本机交手记录，备注仍保留。",
                "Matches up to 50 valid non-custom games per player. Saved games do not affect ratings.\nSave Recent only to remove this player's saved games and keep the note.") }, 0, 2);
        var edit = Strip(0, 175, 85);
        edit.Controls.Add(_note, 0, 0);
        edit.Controls.Add(_keep, 1, 0);
        edit.Controls.Add(_save, 2, 0);
        _history.Controls.Add(edit, 0, 3);
        var bottom = Strip(0, 148);
        bottom.Controls.Add(_status, 0, 0);
        bottom.Controls.Add(_open, 1, 0);
        _history.Controls.Add(bottom, 0, 4);

        foreach (var (field, name, width) in new[]
        {
            ("Time", T("日期", "Date"), "20%"), ("Game", T("模式 / 时长", "Mode / time"), "17%"),
            ("Side", T("关系", "Side"), "12%"), ("Result", T("我的结果", "Result"), "10%"),
            ("Self", T("我 · K/D/A", "Me · K/D/A"), "20%"), ("Other", T("对方 · K/D/A", "Them · K/D/A"), "20%")
        }) _table.Columns.Add(new AntdUI.Column(field, name) { Width = width, LineBreak = true });
        _tags.Click += (_, _) => ShowTag("更多标签");
        _profileTab.Click += (_, _) => ShowTag("玩家画像");
        _archive.Click += (_, _) => ShowTag("交手档案");
        _save.Click += async (_, _) => await SaveAsync();
        _keep.SelectedIndexChanged += (_, _) =>
        {
            if (_openedFile && _card.LocalMeetings.Games.Length != 0 && _keep.SelectedIndex == 0)
                _status.Text = T("保存将删除本机为该玩家保留的交手记录。", "Saving will remove this player's saved matches.");
        };
        _table.SelectIndexChanged += (_, _) => _open.Enabled = !_loading && Selected() != null;
        _table.CellDoubleClick += async (_, e) => { if (e.Record is Row row) await OpenAsync(row); };
        _open.Click += async (_, _) => { if (Selected() is { } row) await OpenAsync(row); };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && !_keep.Expand) Close(); };
        _card.OverviewChanged += RefreshEvidence;
        UiLanguage.Changed += RefreshLanguage;
        Disposed += ReleaseResources;
        ShowTag(tag);
        UiTheme.Apply(this);
    }

    private void RefreshTitles()
    {
        Text = $"{_card.LayoutName}  ·  {T("对局资料", "Match profile")}";
        _tags.Text = T("标签依据", "Evidence");
        _profileTab.Text = T("玩家画像", "Player profile");
        _archive.Text = T("交手档案", "Encounters");
    }

    private void RefreshLanguage(object? sender, EventArgs args)
    {
        RefreshTitles();
        RefreshEvidence(sender, args);
    }

    private void ReleaseResources(object? sender, EventArgs e)
    {
        // 所属窗口、玩家卡片和手动关闭都可能触发释放。每个档案只取消一次异步读取。
        Disposed -= ReleaseResources;
        _card.OverviewChanged -= RefreshEvidence;
        UiLanguage.Changed -= RefreshLanguage;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static TableLayoutPanel Strip(params int[] widths)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = widths.Length, RowCount = 1, Margin = Padding.Empty };
        foreach (int w in widths)
            panel.ColumnStyles.Add(w == 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, w));
        return panel;
    }

    internal void ShowTag(string tag)
    {
        bool archive = _card.CanOpenArchive && tag is "遇到过" or "交手档案";
        bool profile = tag == "玩家画像" && _card.QueryIdentity != null;
        _selectedTag = archive ? "交手档案" : profile ? "玩家画像" :
            tag is "遇到过" or "交手档案" or "玩家画像" ? "更多标签" : tag;
        _text.Visible = !archive && !profile;
        _history.Visible = archive;
        _tags.Type = archive || profile ? AntdUI.TTypeMini.Default : AntdUI.TTypeMini.Primary;
        _profileTab.Type = profile ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
        _archive.Type = archive ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
        if (profile && _profileView == null)
        {
            _profileView = new LivePlayerProfileView(_card);
            _page.Controls.Add(_profileView);
            _profileView.BringToFront();
            UiTheme.Apply(_profileView);
        }
        if (_profileView != null) _profileView.Visible = profile;
        if (archive) { RefreshMeetings(); return; }
        RefreshEvidence(this, EventArgs.Empty);
    }

    private void RefreshEvidence(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || _card.IsDisposed) return;
        string title = $"{_card.LayoutName}  ·  {T("对局资料", "Match profile")}";
        if (Text != title) Text = title;
        if (_selectedTag == "交手档案") return;
        if (_selectedTag == "玩家画像") { _profileView?.RefreshData(); return; }
        var tags = _card.AllTagNames().Append("综合评分").Distinct().OrderByDescending(t => t == _selectedTag);
        string evidence = string.Join("\n\n", tags.Select(_card.TagExplanation).Where(s => !string.IsNullOrWhiteSpace(s)));
        if (_text.Text != evidence) _text.Text = evidence;
    }

    internal void RefreshMeetings()
    {
        if (IsDisposed || Disposing || !_card.CanOpenArchive) return;
        if (!_openedFile && _card.ArchiveReady)
        {
            _note.Text = _card.LocalMeetings.Note;
            _keep.SelectedIndex = Math.Max(0, Array.IndexOf(Days, _card.LocalMeetings.Days));
            _openedFile = true;
        }
        _note.Enabled = _keep.Enabled = _openedFile && !_saving;
        _save.Enabled = !_saving && (_openedFile || _card.ArchiveFailed);
        _save.Text = !_openedFile && _card.ArchiveFailed ? T("重试", "Retry") : T("保存", "Save");
        var games = _card.Meetings;
        if (games.Count == 0) _overview.Text = _card.EncounterStatus;
        if (_card.ArchiveFailed)
            _status.Text = T("本地档案读写失败，仍可查看近期交手。", "Local archive unavailable. Recent matches remain accessible.");
        if (_shown != null && _shown.SequenceEqual(games)) return;
        _shown = games;
        string Record(bool together)
        {
            var records = games.Where(g => g.Allies == together).ToArray();
            int w = records.Count(g => g.Me.Won == true), l = records.Count(g => g.Me.Won == false);
            return T($"{records.Length} 局（{w} 胜 {l} 负）", $"{records.Length} ({w}W {l}L)");
        }
        _overview.Text = games.Count == 0 ? _card.EncounterStatus :
            T($"共 {games.Count} 局　同队 {Record(true)}　对手 {Record(false)}　待确认 {games.Count(g => g.Allies == null)}",
              $"{games.Count} matches · Allies {Record(true)} · Opponents {Record(false)} · Unknown {games.Count(g => g.Allies == null)}") +
            (games.Count == 1 ? $"\n{LivePlayerForm.When(games[0].Created, true)}" :
                $"\n{LivePlayerForm.When(games[^1].Created, true)}   —   {LivePlayerForm.When(games[0].Created, true)}");
        string Player(EncounterPlayer p) => $"{LivePlayerForm.Hero(p)}\n{p.Kda ?? "—"}";
        _table.DataSource = games.Select(g => new Row(LivePlayerForm.When(g.Created, true),
            $"{LivePlayerForm.ModeText(g)}\n{LivePlayerForm.DurationText(g)}", LivePlayerForm.Relation(g),
            LivePlayerForm.Outcome(g.Me), Player(g.Me), Player(g.Peer), g)).ToArray();
        _table.SelectedIndexs = [];
        _open.Enabled = false;
        if (!_card.ArchiveFailed)
            _status.Text = T("选择一局查看详情。缺失数据以 — 显示。", "Select a match. Missing values are shown as —.");
    }

    private Row? Selected() => _table.SelectedsReal().OfType<Row>().FirstOrDefault();

    private async Task SaveAsync()
    {
        int i = _keep.SelectedIndex;
        if (_saving || (uint)i >= Days.Length || !_card.CanOpenArchive) return;
        _saving = true;
        _note.Enabled = _keep.Enabled = _save.Enabled = false;
        try
        {
            if (!_openedFile)
            {
                await _card.RefreshLocalArchiveAsync();
                if (!IsDisposed && _card.ArchiveReady) _status.Text = T("已重新读取本地档案。", "Local archive reloaded.");
                return;
            }
            await _card.RefreshLocalArchiveAsync(Days[i], _note.Text);
            if (!IsDisposed) _status.Text = T("已保存此玩家的本机偏好。", "Preferences saved on this PC.");
        }
        catch (Exception error)
        {
            RuntimeDiagnostics.WriteException(error);
            if (!IsDisposed) _status.Text = T("未能保存，请重试。", "Could not save. Try again.");
        }
        finally
        {
            _saving = false;
            if (!IsDisposed) RefreshMeetings();
        }
    }

    private async Task OpenAsync(Row row)
    {
        if (_loading || !_card.CanOpenArchive) return;
        _loading = true;
        _open.Enabled = false;
        _status.Text = T("正在读取这场对局…", "Loading match…");
        try
        {
            var detail = await _card.ReadSharedDetailAsync(row.Value, _lifetime.Token);
            if (IsDisposed || _card.IsDisposed) return;
            if (detail == null) { _status.Text = T("无法确认这局的双方资料，可稍后重试。", "Both participants could not be verified. Try again later."); return; }
            _status.Text = T("已核对对局详情", "Match details verified");
            MatchDetailForm.OpenAndHandle(detail, _card.EncounterOwner, this);
        }
        catch (OperationCanceledException) when (IsDisposed) { }
        catch (Exception error)
        {
            RuntimeDiagnostics.WriteException(error);
            if (!IsDisposed) _status.Text = T("读取详情失败，请重试。", "Could not load this match. Try again.");
        }
        finally
        {
            _loading = false;
            if (!IsDisposed) _open.Enabled = Selected() != null;
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        AntdContentTheme.Apply(this, palette);
        _table.BackColor = palette.SurfaceRaised;
        _table.ForeColor = palette.TextPrimary;
        _table.BorderColor = palette.Border;
        _status.ForeColor = palette.TextSecondary;
        _overview.ForeColor = palette.TextPrimary;
        _profileView?.ApplyTheme(palette);
    }
}
