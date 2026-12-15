using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace LOL_GameAssistant.Application.Matches;

/// <summary>Low-cardinality transport metrics. Never records paths, identities, or credentials.</summary>
internal static class HistoryTiming
{
    internal const string MeterName = "LOL.GameAssistant.History";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("history.stage.duration", "ms");
    private static readonly Counter<long> Retries = Meter.CreateCounter<long>("history.retry");

    internal static long Start() => Duration.Enabled ? Stopwatch.GetTimestamp() : 0;

    internal static void End(long timestamp, string source, string stage)
    {
        if (timestamp != 0)
            Duration.Record(Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds,
                new KeyValuePair<string, object?>("source", source), new("stage", stage));
    }

    internal static void Retry(string source, string stage)
    {
        if (Retries.Enabled)
            Retries.Add(1, new KeyValuePair<string, object?>("source", source), new("stage", stage));
    }
}
