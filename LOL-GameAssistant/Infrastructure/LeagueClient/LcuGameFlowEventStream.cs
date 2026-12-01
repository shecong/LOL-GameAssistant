using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LOL_GameAssistant.Infrastructure.LeagueClient;

/// <summary>
/// 基于本机 LCU WebSocket 的事件流实现。
/// 认证、协议报文和 JSON 解码都留在基础设施层，避免 WinForms 了解 LCU 传输细节。
/// </summary>
public sealed class LcuGameFlowEventStream : ILeagueClientEventStream
{
    private const string JsonApiSubscription = "[5, \"OnJsonApiEvent\"]";
    private readonly LeagueClientConnection _connection;
    private WebSocketClient? _client;
    private volatile bool _disposed;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    /// <summary>初始化 LcuGameFlowEventStream 的实例状态，并保存传入的依赖或数据。</summary>
    public LcuGameFlowEventStream(LeagueClientConnection connection) => _connection = connection;

    public event Func<LeagueClientEvent, CancellationToken, Task>? EventReceived;

    public event Action<string>? ErrorOccurred;

    public event Action<bool>? ConnectionChanged;

    public event Action<string>? Reconnecting;

    /// <summary>建立客户端 WebSocket 事件连接。</summary>
    public async Task<bool> ConnectAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ConnectCoreAsync(forceRefresh, cancellationToken).ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private async Task<bool> ConnectCoreAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        LeagueClientCredentials? credentials;
        try
        {
            credentials = await _connection.GetCredentialsAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke($"LCU 认证读取失败：{ex.Message}");
            return false;
        }

        if (credentials == null) return false;

        await DisconnectCoreAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();

        var client = new WebSocketClient(
            $"wss://127.0.0.1:{credentials.Port}",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"riot:{credentials.Token}")),
            new WebSocketClientOptions { MaxMessageBytes = 4 * 1024 * 1024 })
        { ReconnectEnabled = false }; // 由应用的唯一探测循环负责重新读取凭据和重连。
        client.OnMessageAsync += HandleRawMessageAsync;
        client.OnError += error => { if (!_disposed && ReferenceEquals(_client, client)) ErrorOccurred?.Invoke(error.Message); };
        client.OnConnectChanged += connected => { if (!_disposed && ReferenceEquals(_client, client)) ConnectionChanged?.Invoke(connected); };
        client.OnReconnecting += message => { if (!_disposed && ReferenceEquals(_client, client)) Reconnecting?.Invoke(message); };
        _client = client;

        try
        {
            await client.ConnectAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(_client, client)) _client = null;
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return client.IsConnected;
    }

    /// <summary>订阅客户端 JSON API 事件通知。</summary>
    public async Task SubscribeToJsonApiEventsAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_client != null) await _client.SendAsync(JsonApiSubscription).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>断开客户端事件连接并停止相关接收工作。</summary>
    public async Task DisconnectAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try { await DisconnectCoreAsync().ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private async Task DisconnectCoreAsync()
    {
        WebSocketClient? client = _client;
        _client = null;
        if (client == null) return;

        client.OnMessageAsync -= HandleRawMessageAsync;
        try
        {
            await client.CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>将 LCU 数组报文转换为稳定的领域事件。</summary>
    private async Task HandleRawMessageAsync(string message, CancellationToken cancellationToken)
    {
        // LCU WebSocket 除业务数组外，还可能传来空帧、心跳或其他协议控制文本。
        // 只有数组报文才可能是 [8, "OnJsonApiEvent", ...]，其余内容无需进入 JSON 解析器。
        string payloadText = message.TrimStart();
        if (payloadText.Length == 0 || payloadText[0] != '[') return;

        JsonArray? payload;
        try
        {
            payload = JsonNode.Parse(payloadText)?.AsArray();
        }
        catch (JsonException)
        {
            // LCU 偶发传入不完整的协议帧；它不是业务事件，等待下一帧即可。
            return;
        }

        if (payload == null || payload.Count < 3) return;
        if (payload[1] is not JsonValue eventNameValue ||
            !eventNameValue.TryGetValue<string>(out string? eventName) ||
            !string.Equals(eventName, "OnJsonApiEvent", StringComparison.Ordinal)) return;
        if (payload[2] is not JsonObject eventBody ||
            !eventBody.TryGetPropertyValue("uri", out JsonNode? uriNode) ||
            uriNode is not JsonValue uriValue ||
            !uriValue.TryGetValue<string>(out string? uri) ||
            string.IsNullOrWhiteSpace(uri) ||
            !eventBody.TryGetPropertyValue("data", out JsonNode? data)) return;

        string eventType = eventBody["eventType"]?.ToString() ?? "Update";
        var gameEvent = new LeagueClientEvent(uri, data == null ? "null" : GetEventDataText(data)) { EventType = eventType };
        if (uri == "/lol-champ-select/v1/session") ChampionSelectSessionCache.Shared.Observe(gameEvent.Data, eventType);
        foreach (Func<LeagueClientEvent, CancellationToken, Task> handler in EventReceived?.GetInvocationList() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            await handler(gameEvent, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>字符串事件保留原文本，复合事件保留 JSON 文本供后续应用用例扩展。</summary>
    private static string GetEventDataText(JsonNode data) =>
        data is JsonValue value && value.TryGetValue<string>(out string? text)
            ? text
            : data.ToJsonString();

    /// <summary>释放当前对象持有的资源，结束相关事件订阅或后台任务。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisconnectAsync().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    /// <summary>异步结束连接与后台工作，并释放其资源。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>对象已经释放时拒绝后续连接操作。</summary>
    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LcuGameFlowEventStream));
    }
}
