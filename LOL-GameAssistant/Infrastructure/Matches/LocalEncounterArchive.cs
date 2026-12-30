using LOL_GameAssistant.Domain.Matches;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Matches;

/// <summary>每个账号与玩家组合独立存储。没有主动选择保留或保存备注时不创建文件。</summary>
internal sealed record EncounterPreferences(int Days, string Note, SharedMatch[] Games)
{
    internal static readonly EncounterPreferences Empty = new(0, "", []);
}

internal sealed class LocalEncounterArchive
{
    private static readonly object FileGate = new();
    private readonly string _path;

    internal LocalEncounterArchive(string self, string peer, string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "Encounters");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(self + "\0" + peer)));
        _path = Path.Combine(folder, key + ".json");
    }

    // 读写在后台按顺序合并，切换账号或清除后，迟到的自动更新不能重新打开留存。
    internal Task<EncounterPreferences> UpdateAsync(IReadOnlyList<SharedMatch> recent,
        int? days = null, string? note = null) => Task.Run(() =>
    {
        lock (FileGate)
        {
            var original = File.Exists(_path)
                ? JsonSerializer.Deserialize<EncounterPreferences>(File.ReadAllText(_path))
                    ?? throw new InvalidDataException("交手档案不可读")
                : EncounterPreferences.Empty;
            int retention = (days ?? original.Days) switch { 30 => 30, 90 => 90, 365 => 365, _ => 0 };
            string memo = (note ?? original.Note ?? "").Trim();
            if (retention == 0 && memo.Length == 0)
            {
                if ((days != null || note != null) && File.Exists(_path)) File.Delete(_path);
                return EncounterPreferences.Empty;
            }
            long since = DateTimeOffset.UtcNow.AddDays(-retention).ToUnixTimeMilliseconds();
            var history = original.Games ?? [];
            SharedMatch[] games = retention == 0 ? [] : SharedMatch.Merge(recent, history)
                .Where(g => g.Created >= since).ToArray();
            if (original.Days == retention && original.Note == memo && history.SequenceEqual(games))
                return original;
            var next = new EncounterPreferences(retention, memo, games);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next));
                File.Move(temp, _path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return next;
        }
    });
}
