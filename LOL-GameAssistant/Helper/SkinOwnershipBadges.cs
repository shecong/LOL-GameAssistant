using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Application.Settings;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.Infrastructure.Skins;
using static LOL_GameAssistant.Infrastructure.Skins.SkinOwnershipReader;

namespace LOL_GameAssistant.Helper;

/// <summary>仅供界面展示。页面共享同一份有时限、绑定连接与账号的只读库存。</summary>
internal sealed class SkinOwnershipBadges : IDisposable
{
    private sealed record Snapshot(string Key, long Generation, Inventory Inventory, long Loaded,
        Draft? Selection, Item[] Items, bool Inline, long Verified);

    private static readonly Dictionary<Control, Action> Pages = new();
    private static SkinOwnershipBadges? _active;
    private readonly GameMain _main;
    private readonly IApplicationSettingsStore _settings;
    private readonly ISkinEngineCoordinator _engines;
    private readonly ILeagueClientEventStream _events;
    private readonly SkinOwnershipReader _reader;
    private readonly SkinOwnershipBridge _bridge;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 400 };
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _request;
    private SkinOwnershipPanel? _panel;
    private Snapshot? _view;
    private Draft? _observed;
    private long _generation, _next;
    private bool _watching, _draft, _disposed;
    private volatile bool _signedOut;

    internal SkinOwnershipBadges(GameMain main, IApplicationSettingsStore settings, ISkinEngineCoordinator engines,
        ILeagueClientEventStream events, SkinOwnershipReader reader, SkinOwnershipBridge bridge)
    {
        _main = main;
        _settings = settings;
        _engines = engines;
        _events = events;
        _reader = reader;
        _bridge = bridge;
        _active = this;
        _timer.Tick += Tick;
        main.Shown += Start;
        engines.Changed += Invalidate;
        events.ConnectionChanged += ConnectionChanged;
        events.EventReceived += OnEvent;
        ChampionSelectSessionCache.Shared.Changed += SelectionChanged;
    }

    internal static void Observe(Control owner, Action refresh)
    {
        Pages.Add(owner, refresh);
        owner.Disposed += (_, _) => Pages.Remove(owner);
        owner.VisibleChanged += (_, _) =>
        {
            if (_active == null || !owner.Visible || owner.IsDisposed) return;
            _active._next = 0;
            refresh();
        };
    }

    internal static bool IsOwned(int skinId) => skinId >= 1000 && skinId % 1000 != 0 &&
        _active?.VerifiedInventory()?.Ids.Contains(skinId) == true;

    internal static bool IsOwned(string? model, int skinNum)
    {
        var inventory = _active?.VerifiedInventory();
        return inventory != null && skinNum is > 0 and < 1000 && !string.IsNullOrWhiteSpace(model) &&
            inventory.Models.TryGetValue(model, out int id) && inventory.Ids.Contains(id * 1000 + skinNum);
    }

    private Inventory? VerifiedInventory()
    {
        var view = _view;
        if (view == null || view.Generation != Volatile.Read(ref _generation) ||
            Environment.TickCount64 - view.Verified > 6000) return null;
        var session = PlayerHistorySession.Current.Capture();
        return view.Key == session.Key && Matches(session, view.Inventory.Owner) ? view.Inventory : null;
    }

    private static bool Matches(ClientSessionLease session, Account owner) => !session.Token.IsCancellationRequested &&
        (string.IsNullOrWhiteSpace(session.Account) || string.Equals(session.Account, owner.Puuid, StringComparison.OrdinalIgnoreCase));

    private void Start(object? sender, EventArgs args) => _timer.Start();
    private void ConnectionChanged(bool connected)
    {
        _signedOut = !connected;
        Invalidate();
    }

    private Task OnEvent(LeagueClientEvent change, CancellationToken token)
    {
        // 退出时旧的 current-summoner 可能仍可读，等新会话或新召唤师创建后再查库存。
        if (change.Uri == "/lol-login/v1/session")
        {
            try
            {
                _signedOut = change.EventType == "Delete" ||
                    Newtonsoft.Json.Linq.JObject.Parse(change.Data)["state"]?.ToString() != "SUCCEEDED";
            }
            catch (Newtonsoft.Json.JsonException) { _signedOut = true; }
            Invalidate();
        }
        else if (change.Uri == "/lol-summoner/v1/current-summoner")
        {
            if (change.EventType == "Delete" || change.Data == "null") _signedOut = true;
            else if (change.EventType == "Create") _signedOut = false;
            Invalidate();
        }
        else if (change.Uri is "/lol-inventory/v2/inventory" or "/lol-inventory/v2/inventory/CHAMPION_SKIN")
            Invalidate();
        return Task.CompletedTask;
    }

    private void SelectionChanged()
    {
        ChampionSelectSessionCache.Shared.TryGetCurrent(out var session);
        var selection = Draft.From(session);
        if (Interlocked.Exchange(ref _observed, selection) == selection) return;
        Post(() =>
        {
            if (_view?.Selection != selection)
            {
                _panel?.Update([]);
                _bridge.RequestClear();
            }
            _next = 0;
        });
    }

    private void Post(Action action)
    {
        if (!_main.IsHandleCreated || _main.IsDisposed) return;
        try { _main.BeginInvoke(() => { if (!_disposed) action(); }); }
        catch (InvalidOperationException) { /* 窗口关闭中。 */ }
    }

    // 先让旧请求失效，再通知 UI。事件线程不等待文件或网络读取。
    private void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        Post(() =>
        {
            _ = _request?.CancelAsync();
            Clear();
            _next = 0;
        });
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (_disposed) return;
        bool draft = _main.gameFlowPhase == GameFlowPhase.ChampSelect;
        if (_draft != draft)
        {
            _draft = draft;
            _next = 0;
            if (!draft) _panel?.Update([]);
        }
        if (_signedOut || !draft && !Pages.Keys.Any(page => page.Visible && !page.IsDisposed))
        {
            if (_watching)
            {
                _watching = false;
                Interlocked.Increment(ref _generation);
                _ = _request?.CancelAsync();
                Clear();
                _next = 0;
            }
            return;
        }
        _watching = true;
        if (_view != null && VerifiedInventory() == null) Clear();
        if (_request != null || Environment.TickCount64 < _next) return;
        _next = Environment.TickCount64 + 2400;
        long generation = Volatile.Read(ref _generation);
        var lease = PlayerHistorySession.Current.Capture();
        var previous = _view;
        var selection = Volatile.Read(ref _observed);
        try
        {
            using var timeout = _request = CancellationTokenSource.CreateLinkedTokenSource(_life.Token, lease.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            bool Current() => !_signedOut && !timeout.IsCancellationRequested && generation == Volatile.Read(ref _generation) &&
                lease.Key == PlayerHistorySession.Key && (!draft || selection == Volatile.Read(ref _observed));
            var result = await Task.Run(() => ReadAsync(lease, generation, previous, draft, Current, timeout.Token));
            if (_disposed) return;
            if (!Current() || (_main.gameFlowPhase == GameFlowPhase.ChampSelect) != draft || result == null ||
                !Matches(PlayerHistorySession.Current.Capture(), result.Inventory.Owner))
            {
                Clear();
                return;
            }
            _view = result;
            if (previous?.Inventory != result.Inventory) RefreshPages();
            if (!result.Inline && result.Items.Length != 0)
                (_panel ??= new()).Update(result.Items.Select(item => item.Name).ToArray());
            else _panel?.Update([]);
        }
        catch (Exception) { if (!_disposed) Clear(); }
        finally { _request = null; }
    }

    private async Task<Snapshot?> ReadAsync(ClientSessionLease lease, long generation, Snapshot? previous,
        bool draft, Func<bool> current, CancellationToken token)
    {
        if (!_engines.IsEnabled(_settings.ReadRuntime().SkinEngineMode)) return null;
        var display = await _bridge.DetectAsync(lease.Key, token).ConfigureAwait(false);
        if (display == null || !current()) return null;
        var owner = await _reader.CurrentAsync(token).ConfigureAwait(false);
        if (owner == null || !Matches(lease, owner) || !current()) return null;
        if (previous != null && previous.Inventory.Owner != owner)
        {
            Invalidate();
            return null;
        }

        long now = Environment.TickCount64;
        bool cached = previous != null && previous.Key == lease.Key && previous.Generation == generation &&
            now - previous.Loaded < 60000;
        var inventory = cached ? previous!.Inventory : await _reader.ReadAsync(owner, token).ConfigureAwait(false);
        if (inventory == null || !current()) return null;
        var selected = draft ? await _reader.DraftAsync(token).ConfigureAwait(false) : null;
        if (selected != null && !selected.Matches(owner)) return null;
        Item[] items = selected == null || !inventory.Ids.Any(id => id / 1000 == selected.ChampionId) ? []
            : cached && selected == previous!.Selection && previous.Items.Length > 0
            ? previous.Items : await _reader.ReadNamesAsync(selected.ChampionId, inventory, token).ConfigureAwait(false);
        if ((!cached || draft) && await _reader.CurrentAsync(token).ConfigureAwait(false) != owner) return null;
        if (!current()) return null;
        bool inline = false;
        try { inline = _bridge.UseInline(display, inventory, selected?.ChampionId ?? 0, current); }
        catch (Exception) { /* 插件目录只读时仍可在助手内显示。 */ }
        return new(lease.Key, generation, inventory, cached ? previous!.Loaded : now, selected, items, inline, Environment.TickCount64);
    }

    private static void RefreshPages()
    {
        foreach (var (page, refresh) in Pages.ToArray())
        {
            if (page.IsDisposed || page.Disposing) continue;
            try { refresh(); }
            catch (InvalidOperationException) { /* 页面或句柄正在重建。 */ }
        }
    }

    private void Clear()
    {
        bool changed = _view != null;
        _view = null;
        _panel?.Update([]);
        if (changed) RefreshPages();
        _bridge.RequestClear();
    }

    public void Dispose()
    {
        _disposed = true;
        _active = null;
        Interlocked.Increment(ref _generation);
        _main.Shown -= Start;
        _engines.Changed -= Invalidate;
        _events.ConnectionChanged -= ConnectionChanged;
        _events.EventReceived -= OnEvent;
        ChampionSelectSessionCache.Shared.Changed -= SelectionChanged;
        _timer.Dispose();
        _life.Cancel();
        _life.Dispose();
        _panel?.Dispose();
        _bridge.Clear();
    }
}
