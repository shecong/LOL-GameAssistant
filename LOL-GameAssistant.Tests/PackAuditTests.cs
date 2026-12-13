using System.IO.Hashing;
using LOL_GameAssistant.Infrastructure.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class PackAuditTests
{
    [Theory]
    [InlineData("")]
    [InlineData("cached")]
    public void KnownCockpitFailureOverridesOnlyMatchingOfflineBytes(string reason)
    {
        const string version = "16.24.847.876";
        var row = new PackAudit.Result("Vayne", "67011", "skin", "offline", reason,
            ["definition"], [], [], "8a1c4e3a947093c4cb26af3b3e99fb366a2fa9f5b1a30c10b8be2eda79e1dfe4", "67011");
        var result = PackAudit.Review(version, row);
        Assert.Equal("isolated", result.State);
        Assert.Contains("座舱", result.Reason);
        Assert.Equal(row.Sha256, result.Sha256);
        Assert.Same(row.Paths, result.Paths);
        Assert.Same(row, PackAudit.Review("16.25", row));
        foreach (var other in new[] { row with { Hero = "Other" }, row with { Id = "67012" },
            row with { Sha256 = new string('0', 64) }, row with { State = "failed" } })
            Assert.Same(other, PackAudit.Review(version, other));
    }

    [Fact]
    public void TierIndexPreservesIndependentEntriesAndRejectsWrongChampion()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"base":{"id":1001,"name":"Root","chromas":[{"id":1004,"name":"Color"}],
              "questSkinInfo":{"tiers":[{"id":1001,"name":"Root","stage":1},
                {"id":1002,"name":"Second","stage":2},{"id":1003,"name":"Third","stage":3},
                {"id":1004,"name":"Conflict","stage":4},{"id":2005,"name":"Foreign","stage":5}]}},
             "other":{"id":1003,"name":"Current"}}
            """);
        var result = PackAudit.ParseLive(doc.RootElement);
        Assert.Equal(4, result.Count);
        Assert.Null(result[1001].TierOf);
        Assert.Equal(new PackAudit.Live(1002, "Second", null, 1001), result[1002]);
        Assert.Equal("Current", result[1003].Name);
        Assert.Equal("Color", result[1004].Color);
    }

    [Fact]
    public void DuplicateTierOwnersFailClosed()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"a":{"id":1001,"name":"A","questSkinInfo":{"tiers":[{"id":1003,"name":"C","stage":2}]}},
             "b":{"id":1002,"name":"B","questSkinInfo":{"tiers":[{"id":1003,"name":"C","stage":2}]}}}
            """);
        Assert.Throws<InvalidDataException>(() => PackAudit.ParseLive(doc.RootElement));
    }

    [Fact]
    public void OnlyAbsentLegacyHashesCanBeRetired()
    {
        Assert.True(PackAudit.RetiredHash("00000000000000ff", []));
        Assert.False(PackAudit.RetiredHash("00000000000000ff", [255]));
        Assert.False(PackAudit.RetiredHash("data/characters/test/skins/skin0.bin", []));
        Assert.False(PackAudit.RetiredHash("00000000000000xz", []));
    }

    [Fact]
    public void ProgressSubsetsAreNotCountedTwice()
    {
        var progress = new SkinPackGenerationProgress
        {
            SkinTotal = 5, SkinSkipped = 3, Native = 1, Aliases = 2, SkinGenerated = 2,
            ChromaTotal = 4, ChromaSkipped = 3, Variants = 2, ChromaExisting = 1
        };
        SkinPackGenerationProgress? Parse(SkinPackGenerationProgress value) =>
            SkinPackGenerationProgress.Parse(SkinPackGenerationProgress.Prefix + System.Text.Json.JsonSerializer.Serialize(value));
        Assert.Equal(9, Parse(progress)!.Processed);
        Assert.Null(Parse(progress with { Native = 2 }));
        Assert.Null(Parse(progress with { Variants = 4 }));
        Assert.Null(Parse(progress with { Aliases = -1 }));
    }

    [Fact]
    public void ReleaseFastPathChecksInputsAndEveryArtifact()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string proof = Path.Combine(root.FullName, "proof.json");
            string[] names = ["catalog.json", "report.json", "ready.json", "hero.wad.client"];
            var hashes = new Dictionary<string, string>();
            foreach (string name in names)
            {
                string path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, "sample");
                hashes[name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            }
            File.WriteAllText(proof, System.Text.Json.JsonSerializer.Serialize(new { Inputs = "test", Checksums = hashes }));
            Assert.True(PackAudit.MatchesRelease(root.FullName, "test", default));
            Assert.False(PackAudit.MatchesRelease(root.FullName, "new", default));
            string pack = Path.Combine(root.FullName, "hero.wad.client");
            File.WriteAllText(pack, "broken");
            Assert.False(PackAudit.MatchesRelease(root.FullName, "test", default));
            File.Delete(pack);
            Assert.False(PackAudit.MatchesRelease(root.FullName, "test", default));
            File.WriteAllText(proof, "{");
            Assert.False(PackAudit.MatchesRelease(root.FullName, "test", default));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void BatchFailureOnlyRetriesAffectedGroup()
    {
        var calls = new List<string>();
        var finished = new Dictionary<int, Exception?>();
        PackAudit.ImportWithFallback<int>([1, 2, 3, 4], batch =>
        {
            calls.Add(string.Join(",", batch));
            if (batch.Contains(3)) throw new IOException("bad package");
        }, finished.Add, CancellationToken.None);
        Assert.Equal(new[] { "1,2,3,4", "1,2", "3,4", "3", "4" }, calls);
        Assert.Equal(4, finished.Count);
        Assert.IsType<IOException>(finished[3]);
        Assert.All(finished.Where(x => x.Key != 3), x => Assert.Null(x.Value));
    }

    [Fact]
    public void CancelledBatchCompletesAllWaitersWithoutLaunchingTools()
    {
        var completed = new Dictionary<int, Exception?>();
        PackAudit.ImportWithFallback<int>([1, 2], _ => throw new InvalidOperationException("unexpected launch"),
            completed.Add, new CancellationToken(true));
        Assert.Equal(2, completed.Count);
        Assert.All(completed.Values, ex => Assert.IsType<OperationCanceledException>(ex));
    }

    [Fact]
    public void UpdatingCacheDoesNotModifyPublishedPackages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string source = Path.Combine(root.FullName, "imported");
            string cache = Path.Combine(root.FullName, "cache");
            string first = Path.Combine(root.FullName, "published");
            File.WriteAllText(source, "original");
            PackAudit.SaveCache(source, cache);
            PackAudit.Materialize(cache, first);
            File.WriteAllText(source, "new");
            PackAudit.SaveCache(source, cache);
            Assert.Equal("original", File.ReadAllText(first));
            Assert.Equal("new", File.ReadAllText(cache));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void TrimKeepsCurrentAndPreviousReleaseEvenWhenRolledBack()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string first = "20261212-110000-001", current = "20261212-120000-002", previous = "20261212-130000-003";
            string Pack(string id) => Path.Combine(root.FullName, id, "Annie", "1001", "Annie.wad.client");
            foreach (var id in new[] { first, current, previous, "notes" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Pack(id))!);
                File.WriteAllText(Pack(id), "sample");
                File.WriteAllText(Path.Combine(root.FullName,id,"ready.json"), "{}");
                File.WriteAllText(Path.Combine(root.FullName,id,"version.json"), "{}");
            }
            File.WriteAllText(Pack(first)+".notes", "keep");
            File.WriteAllText(Path.Combine(root.FullName,"selection.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Current = current, Previous = previous }));
            PackAudit.TrimVersions(root.FullName, _ => { });
            Assert.False(File.Exists(Pack(first)));
            Assert.True(File.Exists(Pack(first)+".notes"));
            Assert.True(File.Exists(Pack(current)));
            Assert.True(File.Exists(Pack(previous)));
            Assert.True(File.Exists(Pack("notes")));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Restore_swaps_complete_versions_and_can_return_to_legacy()
    {
        var work = Directory.CreateTempSubdirectory();
        try
        {
            var root = work.CreateSubdirectory("verified-packs");
            var first = root.CreateSubdirectory("20261212-110000-001");
            var second = root.CreateSubdirectory("20261212-120000-002");
            var file = Path.Combine(root.FullName, "selection.json");
            void Select(string? previous) => File.WriteAllText(file,
                System.Text.Json.JsonSerializer.Serialize(new { Current = second.Name, Previous = previous }));
            Select(first.Name);
            Assert.Throws<InvalidDataException>(() => PackAudit.Selected(work.FullName));
            foreach (var folder in new[] { first, second })
                File.WriteAllText(Path.Combine(folder.FullName, "ready.json"), "{}");
            Assert.Equal(second.FullName, PackAudit.Selected(work.FullName));
            PackAudit.Restore(root.FullName);
            Assert.Equal(first.FullName, PackAudit.Selected(work.FullName));
            PackAudit.Restore(root.FullName);
            Assert.Equal(second.FullName, PackAudit.Selected(work.FullName));
            Select(null);
            PackAudit.Restore(root.FullName);
            Assert.Null(PackAudit.Selected(work.FullName));
        }
        finally { work.Delete(true); }
    }

    [Fact]
    public void Prop_requires_complete_records_and_resolved_dependencies()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("PROP"u8);
        writer.Write(3);
        writer.Write(1);
        writer.Write((ushort)5);
        writer.Write("A.bin"u8);
        writer.Write(1);
        writer.Write(123);
        writer.Write(6);
        writer.Write(456);
        writer.Write((ushort)0);
        var data = bytes.ToArray();
        var hashes = new HashSet<ulong> { XxHash64.HashToUInt64("a.bin"u8) };
        Assert.Equal(new uint[] { 456 }, PackAudit.Inspect(data, hashes));
        Assert.True(PackAudit.LinksTo(data, "a.bin"));
        Assert.False(PackAudit.LinksTo(data, "a.bi"));
        Assert.False(PackAudit.LinksTo(data, "b.bin"));
        Assert.Throws<InvalidDataException>(() => PackAudit.LinkResolver(data, "b.bin", hashes));
        hashes.Add(XxHash64.HashToUInt64("b.bin"u8));
        var linked = PackAudit.LinkResolver(data, "b.bin", hashes);
        Assert.True(PackAudit.LinksTo(linked, "a.bin"));
        Assert.True(PackAudit.LinksTo(linked, "B.bin"));
        Assert.Equal(data[12..], linked[19..]);
        Assert.Throws<InvalidDataException>(() => PackAudit.LinkResolver(linked, "B.bin", hashes));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect(data, []));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect(data[..^1], hashes));
        Assert.Throws<InvalidDataException>(() => PackAudit.Inspect([.. data, 0], hashes));
    }

    [Fact]
    public void Bad_chunk_hash_and_out_of_bounds_are_rejected()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, "ABCD"u8.ToArray());
            var entry = new WadFile.Entry(1, 0, 0, 4, 4, 0, XxHash3.HashToUInt64("ABCD"u8));
            Assert.Equal("ABCD"u8.ToArray(), PackAudit.Read(path, entry));
            Assert.Throws<InvalidDataException>(() => PackAudit.Read(path, entry with { Offset = 1 }));
            Assert.Throws<InvalidDataException>(() => PackAudit.Read(path, entry with { Checksum = 1 }));
        }
        finally { File.Delete(path); }
    }
}
