using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>一次倒计时采样：Ready = 进入 FINALIZATION 且本地英雄已锁定（Rose 的 early patcher 时点）。</summary>
public sealed record LoadoutTick(bool Ready, int RemainingMs, string Phase, int ChampionId, string? Reason);

/// <summary>
/// Rose <c>threads/utilities/loadout_ticker.py</c> 的等价实现：
/// 本地 deadline 插值 + 每 0.2s LCU 校准；进入 FINALIZATION 且本地英雄锁定后 ready（对应 early patcher），
/// RemainingMs 用于阈值之后冻结选择。
/// </summary>
public sealed class LoadoutTicker(ILcuRequestSender lcu)
{
    // Rose config.py 里的常量
    public const int TimerHzDefault = 1000;
    public const int TimerHzMin = 10;
    public const int TimerHzMax = 2000;
    public const double TimerPollPeriodSeconds = 0.2;
    public const double InjectionThresholdDefaultSeconds = 0.75;
    public const double InjectionThresholdMinSeconds = 0.35;
    public const double InjectionThresholdMaxSeconds = 2.0;

    /// <summary>对应 Rose 的 skin_write_ms（injection_threshold），默认 0.75s，UI 里按秒暴露。</summary>
    public int ThresholdMs { get; set; } = (int)(InjectionThresholdDefaultSeconds * 1000);

    private DateTime _deadline = DateTime.MinValue;
    private DateTime _nextPoll = DateTime.MinValue;
    private DateTime _nextSample = DateTime.MinValue;
    private bool _known;
    private bool _seenFinalization;
    private int _championId;

    public int RemainingMs { get; private set; }

    /// <summary>最近一次从 LCU 读到的原始剩余毫秒（未做本地插值），用来发现客户端“跳过最后几秒”。</summary>
    public int LastRawLeftMs { get; private set; }

    public void Reset()
    {
        _known = false;
        _deadline = DateTime.MinValue;
        _nextPoll = DateTime.MinValue;
        _nextSample = DateTime.MinValue;
        _championId = 0;
        _seenFinalization = false;
        RemainingMs = 0;
        LastRawLeftMs = 0;
    }

    /// <summary>读当前锁定（或预选）的英雄；写盘前做一次英雄归属校验，避免把 A 英雄的皮肤写到 B 英雄上。</summary>
    internal static async Task<int> ReadLockedChampionAsync(ILcuRequestSender lcu, CancellationToken token)
    {
        try
        {
            string? json = await lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return 0;
            var session = Newtonsoft.Json.Linq.JObject.Parse(json);
            int cell = session.Value<int>("localPlayerCellId");
            var member = (session["myTeam"] as Newtonsoft.Json.Linq.JArray ?? [])
                .OfType<Newtonsoft.Json.Linq.JObject>()
                .FirstOrDefault(item => item.Value<int>("cellId") == cell);
            int picked = member?.Value<int>("championId") ?? 0;
            return picked > 0 ? picked : member?.Value<int>("championPickIntent") ?? 0;
        }
        catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException
            or OperationCanceledException)
        {
            return 0;
        }
    }

    public async Task<LoadoutTick> PollAsync(GameFlowPhase phase, int championId, CancellationToken token)
    {
        if (phase == GameFlowPhase.GameStart) return new LoadoutTick(true, 0, "GameStart", championId, null);
        if (phase == GameFlowPhase.InProgress) return new LoadoutTick(false, 0, "InProgress", championId, "已经进对局");
        DateTime now = DateTime.UtcNow;
        // Rose 每 0.2s 都拿 adjustedTimeLeftInPhase 重新校准，且 deadline 只许提前不许延后。
        // 之前只在“未知”时读一次，一旦客户端报的时间偏长，整局就等不到阈值（实测差 1.2s）。
        if (now >= _nextPoll)
        {
            // 临门（<3s）加密到 0.1s：客户端会把剩余几秒直接跳掉，400ms 的粒度抓不到。
            double period = _known && RemainingMs <= 5000 ? 0.1 : TimerPollPeriodSeconds;
            _nextPoll = now.AddSeconds(period);
            try
            {
                string? json = await lcu.GetStringAsync("/lol-champ-select/v1/session", token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json))
                {
                    Reset();
                    return new LoadoutTick(false, 0, "", championId, "不在选人阶段");
                }
                var session = Newtonsoft.Json.Linq.JObject.Parse(json);
                var timer = session["timer"] as Newtonsoft.Json.Linq.JObject;
                string timerPhase = timer?.Value<string>("phase") ?? "";
                // 有些队列只填其中一个字段，两个都试。
                long left = timer?.Value<long?>("adjustedTimeLeftInPhase") ?? 0;
                if (left <= 0) left = timer?.Value<long?>("timeLeftInPhase") ?? 0;
                LastRawLeftMs = (int)Math.Clamp(left, 0, int.MaxValue);
                int cell = session.Value<int>("localPlayerCellId");
                var member = (session["myTeam"] as Newtonsoft.Json.Linq.JArray ?? [])
                    .OfType<Newtonsoft.Json.Linq.JObject>()
                    .FirstOrDefault(item => item.Value<int>("cellId") == cell);
                // Rose 用 locked_champ_id or hovered_champ_id：没锁时退回预选英雄。
                int picked = member?.Value<int>("championId") ?? 0;
                int locked = picked > 0 ? picked : member?.Value<int>("championPickIntent") ?? 0;
                if (timerPhase.Equals("FINALIZATION", StringComparison.OrdinalIgnoreCase) && left > 0 && locked > 0)
                {
                    DateTime candidate = now.AddMilliseconds(left);
                    if (!_known || candidate < _deadline) _deadline = candidate;
                    _known = true;
                    _seenFinalization = true;
                    _championId = locked;
                }
                else
                {
                    bool jumped = _seenFinalization && locked > 0
                        && (timerPhase.Equals("GAME_STARTING", StringComparison.OrdinalIgnoreCase) || left <= 0);
                    _known = false;
                    _seenFinalization = false;
                    _deadline = DateTime.MinValue;
                    _championId = locked;
                    // 客户端会把 FINALIZATION 剩下的几秒直接跳掉（实测 4.2s → GAME_STARTING / left=0）。
                    // 这就是“到点了”：放行一次，让上层赶在游戏进程起来之前写盘。
                    if (jumped)
                    {
                        RemainingMs = 0;
                        return new LoadoutTick(true, 0, timerPhase, locked, null);
                    }
                }
                // 每 2 秒落一条采样：下次出问题能直接看到卡在哪个字段。
                if (!_known && DateTime.UtcNow >= _nextSample)
                {
                    _nextSample = DateTime.UtcNow.AddSeconds(2);
                    RuntimeDiagnostics.Report("换肤计时", "采样",
                        $"timerPhase={timerPhase} left={left} projected={RemainingMs} locked={locked} picked={picked} cell={cell}");
                }
            }
            catch (Exception error) when (error is HttpRequestException or Newtonsoft.Json.JsonException or OperationCanceledException)
            {
                Reset();
                return new LoadoutTick(false, 0, "", championId, "读取选人会话失败");
            }
        }
        if (!_known) return new LoadoutTick(false, 0, "", championId, "等待 FINALIZATION / 英雄锁定");
        if (championId > 0 && _championId != championId)
            return new LoadoutTick(false, RemainingMs, "FINALIZATION", _championId, "英雄与意图不匹配");
        RemainingMs = Math.Max(0, (int)(_deadline - DateTime.UtcNow).TotalMilliseconds);
        return new LoadoutTick(true, RemainingMs, "FINALIZATION", _championId, null);
    }
}
