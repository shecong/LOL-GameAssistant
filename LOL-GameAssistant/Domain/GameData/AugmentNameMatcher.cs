using System.Text;

namespace LOL_GameAssistant.Domain.GameData;

/// <summary>在固定的海克斯名称表中容错匹配 OCR 结果。</summary>
public static class AugmentNameMatcher
{
    /// <summary>将识别文本与强化名称候选进行匹配。</summary>
    public static IReadOnlyList<int> Match(string recognizedText, IReadOnlyDictionary<int, string> names, int limit = 3)
        => Match(recognizedText, names.Select(item => (item.Key, item.Value)), limit);

    /// <summary>将识别文本与强化名称候选进行匹配。</summary>
    public static IReadOnlyList<int> Match(string recognizedText, IEnumerable<(int Id, string Name)> names, int limit = 3)
    {
        if (limit <= 0) return [];
        var prepared = new PreparedNames(names);
        return RankMatches(Readings(recognizedText, prepared), prepared).Take(limit).Select(item => item.Id).ToArray();
    }

    /// <summary>单张卡片只接受明确的最佳候选，避免把相似名称中的任意一个当成结果。</summary>
    public static AugmentNameMatch? MatchCard(string recognizedText, IEnumerable<(int Id, string Name)> names)
        => new PreparedNames(names).MatchCard(recognizedText);

    /// <summary>一次扫描共用一份规范化词表，保留同名条目的原有优先级和顺序。</summary>
    internal sealed class PreparedNames
    {
        internal readonly Dictionary<string, int> Exact = new(StringComparer.Ordinal);
        internal readonly HashSet<string> ExactOnly = new(StringComparer.Ordinal);
        internal readonly (int Id, string Name, bool Chinese)[] Candidates;
        internal readonly int MaxLength;

        internal PreparedNames(IEnumerable<(int Id, string Name)> names)
        {
            var exclamations = new Dictionary<string, int>(StringComparer.Ordinal);
            // Arena and Mayhem can have identical names. Prefer Mayhem IDs (1000+).
            foreach (var (id, name) in names)
            {
                if (string.IsNullOrWhiteSpace(name) || name.Length > 128) continue;
                string key = Normalize(name);
                if (HasChinese(key) && EndsWithExclamation(name))
                {
                    exclamations[key] = Math.Max(exclamations.GetValueOrDefault(key), id);
                    continue;
                }
                if (key.Length is < 2 or > 128) continue;
                if (!Exact.TryGetValue(key, out int previous) || id > previous) Exact[key] = id;
                // 资源表里的两字标题也常出现在说明中，不能靠增删一个字命中。
                if (id is >= 3170 and <= 3173 && key.Length == 2 && HasChinese(key)) ExactOnly.Add(key);
                if (id is 1343 or 1361 && !HasChinese(key) && !key.StartsWith("quest", StringComparison.Ordinal))
                    Exact.TryAdd("quest" + key, id);
            }
            // 「罪恶快感」与「罪恶快感！」是不同的增幅。「邦！」也不能用一个汉字模糊匹配。
            foreach (var (key, id) in exclamations)
            {
                if (key.Length == 1 || (Exact.TryGetValue(key, out int other) && other != id))
                {
                    ExactOnly.Add(key);
                    ExactOnly.Add(key + "!");
                    Exact[key + "!"] = id;
                }
                else Exact[key] = id;
            }
            Candidates = Exact.Select(item => (item.Value, item.Key, HasChinese(item.Key))).ToArray();
            MaxLength = Candidates.Length == 0 ? 0 : Candidates.Max(item => item.Name.Length);
        }

        internal AugmentNameMatch? MatchCard(string recognizedText)
        {
            var readings = Readings(recognizedText, this);
            // 标题完整时只查索引，避免在 x86 上每次都计算几百次编辑距离。
            // 多行命中不同 ID 仍视为歧义，不能直接取第一行。
            int? exact = null;
            foreach (var line in readings)
            {
                if (!Exact.TryGetValue(line, out int id)) continue;
                if (exact.HasValue && exact.Value != id) return null;
                exact = id;
            }
            if (exact.HasValue) return new AugmentNameMatch(exact.Value, 1);
            var ranked = RankMatches(readings, this).Take(2).ToArray();
            if (ranked.Length == 0 || (ranked.Length > 1 && ranked[0].Score - ranked[1].Score < 0.08))
                return null;
            return ranked[0];
        }
    }

    private static HashSet<string> Readings(string recognizedText, PreparedNames names)
    {
        if (string.IsNullOrWhiteSpace(recognizedText) || names.MaxLength == 0) return [];
        string[] lines = recognizedText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var normalizedLines = lines.Select(line => (Key: Normalize(line), Exclamation: EndsWithExclamation(line)))
            .Where(line => line.Key.Length > 0).ToArray();
        string Reading(string key, int lastLine) =>
            normalizedLines[lastLine].Exclamation && names.ExactOnly.Contains(key + "!") ? key + "!" : key;
        // Keep one-character fragments and join up to three lines, including long English titles.
        var readings = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < normalizedLines.Length; index++)
        {
            string joined = normalizedLines[index].Key;
            readings.Add(Reading(joined, index));
            bool allowFuzzy = true;
            for (int next = index + 1; next < Math.Min(index + 3, normalizedLines.Length); next++)
            {
                // 中英混排或很短的英文碎片仅允许精确拼合，例如“回力 / OK / 镖”。
                string fragment = normalizedLines[next].Key;
                if (joined.Length + fragment.Length > names.MaxLength) break;
                if (HasChinese(joined) != HasChinese(fragment) ||
                    (!HasChinese(joined) && (joined.Length < 3 || fragment.Length < 3))) allowFuzzy = false;
                joined += fragment;
                string reading = Reading(joined, next);
                if (allowFuzzy || names.Exact.ContainsKey(reading)) readings.Add(reading);
            }
        }
        return readings;
    }

    /// <summary>计算候选名称与识别文本的相似度并排序。</summary>
    private static IEnumerable<AugmentNameMatch> RankMatches(HashSet<string> readings, PreparedNames names)
    {
        var result = new List<(int Id, double Score)>();
        foreach (string line in readings)
        {
            if (line.Length < 2 || line.Length > Math.Max(4, names.MaxLength * 4 / 3)) continue;
            bool isChinese = HasChinese(line);
            foreach (var (id, name, chinese) in names.Candidates)
            {
                if (isChinese != chinese) continue;
                if (line != name && names.ExactOnly.Contains(name)) continue;
                if (line != name && !chinese && line.Length < 4) continue;
                // Short Chinese titles cannot safely tolerate arbitrary substitutions.
                // Still allow one inserted/deleted character, e.g. 夺人金 -> 夺金.
                bool shortTitle = chinese && name.Length <= 3;
                int longest = Math.Max(line.Length, name.Length);
                int difference = Math.Abs(line.Length - name.Length);
                // 标题至少覆盖读数的 75%，避免把长描述中恰好出现的名称当成卡片。
                // 长度差也是编辑距离的下界，先排除达不到阈值的词条。
                if (!shortTitle && difference > longest / 4) continue;
                int? distance = null;
                if (shortTitle && line != name)
                {
                    if (difference != 1) continue;
                    distance = Distance(line, name);
                    if (distance != 1) continue;
                }
                double score = line == name ? 1 :
                    line.Contains(name, StringComparison.Ordinal) ? 0.9 :
                    name.Contains(line, StringComparison.Ordinal) && line.Length >= (chinese ? 3 : 6) &&
                        line.Length >= name.Length * 0.75 ? 0.82 :
                    1d - (double)(distance ?? Distance(line, name)) / longest;
                double threshold = shortTitle ? 0.66 : 0.75;
                if (score >= threshold) result.Add((id, score));
            }
        }
        return result.OrderByDescending(item => item.Score)
            .DistinctBy(item => item.Id).Select(item => new AugmentNameMatch(item.Id, item.Score));
    }

    private static bool HasChinese(string text) => text.Any(c =>
        c is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or >= '\uf900' and <= '\ufaff');

    private static bool EndsWithExclamation(string text) =>
        text.AsSpan().TrimEnd() is [.., '!' or '！'];

    /// <summary>将配置或文本输入规范化为后续处理使用的形式。</summary>
    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text.Normalize(NormalizationForm.FormKC))
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
        return builder.ToString();
    }

    /// <summary>计算两个规范化文本的编辑距离。</summary>
    private static int Distance(string left, string right)
    {
        int width = right.Length + 1;
        Span<int> previous = width <= 128 ? stackalloc int[width] : new int[width];
        Span<int> current = width <= 128 ? stackalloc int[width] : new int[width];
        for (int j = 0; j < width; j++) previous[j] = j;
        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            var swap = previous;
            previous = current;
            current = swap;
        }
        return previous[right.Length];
    }
}

/// <summary>强化名称匹配的候选标识、名称和相似度。</summary>
public sealed record AugmentNameMatch(int Id, double Score);
