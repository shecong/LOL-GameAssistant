using System.Buffers.Binary;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.Skins;

public static partial class SkinPackBuilder
{
    internal sealed record FxLink(string Source, string Target, string Match);
    internal sealed record FxAudit(string Actor, int Shared, List<FxLink> Links, List<string> Unmatched, string? Issue = null);

    // Particle identity must come from the object itself, not an incidental texture path.
    internal static string? ParticleRole(ReadOnlySpan<byte> obj, uint id, string actor)
    {
        ReadOnlySpan<byte> marker = [0x38, 0x81, 0x63, 0xe7, 0x10];
        int pos = obj.LastIndexOf(marker);
        if (pos < 0 || obj.Length - pos < 7) return null;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(obj[(pos + 5)..]);
        if (length is 0 or > 512 || obj.Length - pos - 7 < length) return null;
        var path = Encoding.UTF8.GetString(obj.Slice(pos + 7, length)).ToLowerInvariant();
        if (SkinPackKeys.Fnv1a32(path) != id || !path.StartsWith("characters/" + actor + "/", StringComparison.Ordinal))
            return null;
        int split = path.LastIndexOf("/particles/", StringComparison.Ordinal);
        if (split < 0) return null;
        var name = path[(split + 11)..];
        if (!name.StartsWith(actor + "_", StringComparison.Ordinal)) return null;
        name = name[(actor.Length + 1)..];
        int first = name.IndexOf('_');
        if (first <= 0) return null;
        string prefix = name[..first];
        if (prefix == "base" || (prefix.StartsWith("skin", StringComparison.Ordinal) && int.TryParse(prefix[4..], out _)))
            name = name[(first + 1)..];
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        string[] parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Any(p => p is "sound" or "vo" or "sfx" or "audio" or "hud" or "cameraboundvfx"))
            return null;
        for (int i = 1; i < parts.Length; i++)
            parts[i] = parts[i] switch
            {
                "buff" => "buf", "target" => "tar", "cast" => "cas", "weapon" => "wpn",
                _ => parts[i]
            };
        return string.Join('_', parts);
    }

    // Only same-ability visual equivalents. No nearest-name search or cross-team fallback.
    internal static IEnumerable<string> EquivalentRoles(string role)
    {
        yield return role;
        int i = role.IndexOf('_');
        if (i <= 0) yield break;
        string spell = role[..i], detail = role[(i + 1)..];
        if ((spell.StartsWith("ba") || spell.StartsWith("aa") || spell == "crit") &&
            detail.StartsWith("trail") && detail.EndsWith("_ult", StringComparison.Ordinal))
            yield return role[..^4];
        if (spell == "crit" && detail is "trail1" or "trail1_ult")
            yield return "aa_cas_slash_1";
        if (spell is not ("q" or "w" or "e" or "r" or "p")) yield break;
        string[] options = detail switch
        {
            "hit" or "impact" => ["tar"],
            "tar" => ["hit", "impact"],
            "buf" => ["aura", "tar"],
            "buf_ground" => ["ground", "runes"],
            "cas" => ["cas_tar", "glowy_hands"],
            "cas_child" => ["runes"],
            "tar_red" => ["red_ring"],
            "tar_green" => ["green_ring"],
            "tar_warning" => ["warning"],
            "tar_afterburn" => ["tick_tar"],
            _ when detail.StartsWith("buf_") && detail.EndsWith("glow") => ["buf"],
            _ => []
        };
        foreach (string suffix in options) yield return spell + "_" + suffix;
    }

    internal static uint? SelectTarget(string role, IReadOnlyDictionary<string, uint?> candidates)
    {
        foreach (string alternative in EquivalentRoles(role))
            if (candidates.TryGetValue(alternative, out var key)) return key;
        return null;
    }

    private static Dictionary<uint, uint> FindAliases(
        string actor, byte[] source, byte[] package, Dictionary<uint, uint> incoming, Dictionary<uint, uint> bindings,
        Func<string, bool, byte[]?> load, HashSet<ulong> available, List<FxAudit> audits, CancellationToken token)
    {
        var missing = incoming.Where(x => !bindings.ContainsKey(x.Key)).ToArray();
        var audit = new FxAudit(actor, incoming.Count - missing.Length, [], []);
        var aliases = new Dictionary<uint, uint>();
        if (missing.Length == 0) { audits.Add(audit); return aliases; }

        Dictionary<uint, string?> Index(byte[] root, bool target, HashSet<uint> wanted)
        {
            var found = new Dictionary<uint, string?>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remaining = 64L * 1024 * 1024;
            void Scan(byte[] bin, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth > 8 || (remaining -= bin.Length) < 0)
                    throw new InvalidDataException("特效依赖超出检查范围");
                var keys = PackAudit.Inspect(bin, available);
                using var reader = new BinaryReader(new MemoryStream(bin));
                reader.BaseStream.Position = 8;
                var links = new List<string>();
                int count = reader.ReadInt32();
                for (int j = 0; j < count; j++)
                {
                    string path = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16())).ToLowerInvariant();
                    if (path.EndsWith(".bin") && !path.Contains("/animations/") && seen.Add(path)) links.Add(path);
                }
                int types = (int)reader.BaseStream.Position + 4;
                int offset = types + keys.Length * 4;
                for (int j = 0; j < keys.Length; j++)
                {
                    int size = 4 + BinaryPrimitives.ReadInt32LittleEndian(bin.AsSpan(offset));
                    if (wanted.Contains(keys[j]) && BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(types + j * 4)) == 0x45cd899f)
                    {
                        string? name = ParticleRole(bin.AsSpan(offset, size), keys[j], actor);
                        if (!found.TryAdd(keys[j], name) && found[keys[j]] != name) found[keys[j]] = null;
                    }
                    offset += size;
                }
                foreach (var link in links)
                {
                    if (found.Count == wanted.Count) break;
                    if (seen.Count > 128) throw new InvalidDataException("特效依赖数量超限");
                    if (load(link, target) is { } child) Scan(child, depth + 1);
                }
            }
            Scan(root, 0);
            return found;
        }

        var sourceNames = Index(source, false, missing.Select(x => x.Value).ToHashSet());
        var targetNames = Index(package, true, bindings.Values.ToHashSet());
        var candidates = new Dictionary<string, uint?>(StringComparer.Ordinal);
        foreach (var (key, id) in bindings)
        {
            if (targetNames.GetValueOrDefault(id) is not string name) continue;
            if (candidates.TryGetValue(name, out var existing) &&
                (existing == null || bindings[existing.Value] != id)) candidates[name] = null;
            else candidates[name] = key;
        }
        foreach (var (key, id) in missing)
        {
            var name = sourceNames.GetValueOrDefault(id);
            if (name == null || SelectTarget(name, candidates) is not uint dst)
            {
                audit.Unmatched.Add(name ?? key.ToString("x8"));
                continue;
            }
            var role = targetNames[bindings[dst]]!;
            aliases.Add(key, dst);
            audit.Links.Add(new(name, role, role == name ? "exact" : "equivalent"));
        }
        audits.Add(audit);
        return aliases;
    }
}
