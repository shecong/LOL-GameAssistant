using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Infrastructure.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Security.Cryptography;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class CslolSkinServiceTests
{
    [Theory]
    [InlineData("demo", "Skin109", "Q_Cast", "q_cas")]
    [InlineData("other", "Base", "E_Target_Red", "e_tar_red")]
    [InlineData("other", "Skin2", "W_Audio", null)]
    [InlineData("demo", "Skin44", "R_HUD", null)]
    public void ParticleIdentityIsScopedToActorAndObject(string actor, string skin, string suffix, string? expected)
    {
        var path = $"characters/{actor}/skins/{skin}/particles/{actor}_{skin}_{suffix}";
        var id = SkinPackKeys.Fnv1a32(path.ToLowerInvariant());
        byte[] obj = [0x38, 0x81, 0x63, 0xe7, 0x10, (byte)path.Length, 0, ..Encoding.UTF8.GetBytes(path)];
        Assert.Equal(expected, SkinPackBuilder.ParticleRole(obj, id, actor));
        Assert.Null(SkinPackBuilder.ParticleRole(obj, id ^ 1, actor));
        Assert.Null(SkinPackBuilder.ParticleRole(obj, id, "wrong"));
        Assert.Null(SkinPackBuilder.ParticleRole(obj.AsSpan(0, obj.Length - 1), id, actor));
    }

    [Fact]
    public void EffectSelectionRespectsSpellTeamAndAmbiguousKeys()
    {
        Dictionary<string, uint?> targets = new() { ["e_red_ring"] = 7, ["q_tar"] = 9 };
        Assert.Equal((uint?)7, SkinPackBuilder.SelectTarget("e_tar_red", targets));
        Assert.Null(SkinPackBuilder.SelectTarget("e_tar_green", targets));
        Assert.Null(SkinPackBuilder.SelectTarget("w_hit", targets));
        Assert.Equal((uint?)9, SkinPackBuilder.SelectTarget("q_hit", targets));
        targets["q_hit"] = null;
        Assert.Null(SkinPackBuilder.SelectTarget("q_hit", targets));
    }

    [Fact]
    public void DynamicAliasesUseOnlyTargetObjectsAndKeepExistingBindings()
    {
        static byte[] FixtureBin((uint Key, uint Value)[] pairs, params uint[] particles)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Write(0x504f5250); w.Write(3); w.Write(0); w.Write(1 + particles.Length);
            w.Write(0xef3a0f33u);
            foreach (var _ in particles) w.Write(0x45cd899f);
            w.Write(21 + pairs.Length * 8); w.Write(999);
            w.Write(new byte[] { 1, 0, 0x21, 0x87, 0xf5, 0xd2, 0x86, 0x11, 0x84 });
            w.Write(4 + pairs.Length * 8); w.Write(pairs.Length);
            foreach (var (key, value) in pairs) { w.Write(key); w.Write(value); }
            foreach (uint id in particles) { w.Write(6); w.Write(id); w.Write((ushort)0); }
            return stream.ToArray();
        }
        byte[] target = FixtureBin([(1, 11), (2, 22)], 11, 22);
        byte[] native = FixtureBin([(1, 33), (3, 44), (4, 44), (5, 55)], 33, 44, 55);
        var aliases = new Dictionary<uint, uint> { [3] = 1, [4] = 2 };
        var merged = SkinPackBuilder.MergeSlotEffects(target, native, 999, [], (_, _) => aliases);
        Assert.Equal(FixtureBin([(1, 11), (2, 22), (3, 11), (4, 22)], 11, 22), merged);
        Assert.Same(merged, SkinPackBuilder.MergeSlotEffects(merged, native, 999, [], (_, _) => aliases));
        Assert.Equal(FixtureBin([(1, 11), (2, 22)], 11, 22), target);
        Assert.Throws<InvalidDataException>(() =>
            SkinPackBuilder.MergeSlotEffects(target, FixtureBin([(3, 44)]), 999, [], (_, _) => aliases));
        Assert.Throws<InvalidDataException>(() =>
            SkinPackBuilder.MergeSlotEffects(target, FixtureBin([(3, 44), (3, 55)], 44, 55), 999, [], (_, _) => aliases));
        Assert.Throws<InvalidDataException>(() =>
            SkinPackBuilder.MergeSlotEffects(target, native, 999, [], (_, _) => new Dictionary<uint, uint> { [3] = 999 }));
        Assert.Throws<InvalidDataException>(() =>
            SkinPackBuilder.MergeSlotEffects(target, native, 999, [], (_, _) => new Dictionary<uint, uint> { [1] = 2 }));
    }

    [Fact]
    public void ReviewSeparatesDefinitionAnimationAndOtherChanges()
    {
        using var fixture = new Fixture();
        void Write(string root, params byte[] values)
        {
            string dir = Path.Combine(root, "DATA", "FINAL", "Champions");
            Directory.CreateDirectory(dir);
            using var writer = new BinaryWriter(File.Create(Path.Combine(dir, "Nasus.wad.client")));
            writer.Write(new byte[] { 82, 87, 3, 0 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(values.Length);
            string[] names = ["nasus/skins/skin5.bin", "nasus/animations/skin5.bin", "nasusult/skins/skin5.bin"];
            for (int i = 0; i < values.Length; i++)
            {
                writer.Write(XxHash64.HashToUInt64(Encoding.UTF8.GetBytes("data/characters/" + names[i])));
                writer.Write(WadFile.TocStart + WadFile.EntrySize * values.Length + i);
                writer.Write(1); writer.Write(1); writer.Write(0);
                writer.Write(XxHash3.HashToUInt64(values.AsSpan(i, 1)));
            }
            writer.Write(values);
        }
        SlotResourceReview Review() => CslolSkinService.ReviewSlot(fixture.Game, fixture.Work, "Nasus", 5, default);
        Write(fixture.Game, 1, 2, 3);
        Write(fixture.Work, 1, 2, 3);
        Assert.False(Review().DefinitionChanged);
        Write(fixture.Work, 4, 2, 3);
        Assert.Contains("仅主定义", Review().Summary);
        Write(fixture.Work, 4, 5, 6);
        Assert.Equal(new SlotResourceReview(5, true, true, 1, 0, 0), Review());
        Write(fixture.Work, 4, 5);
        Assert.Equal(1, Review().Removed);
        Assert.Throws<OperationCanceledException>(() =>
            CslolSkinService.ReviewSlot(fixture.Game, fixture.Work, "Nasus", 5, new CancellationToken(true)));
    }
    private static void Publish(Fixture fixture, string version, params CslolSkinEntry[] entries)
    {
        string root = Path.Combine(fixture.Work, "verified-packs");
        string folder = Directory.CreateDirectory(Path.Combine(root, version)).FullName;
        File.WriteAllText(Path.Combine(folder, "catalog.json"), JsonSerializer.Serialize(entries));
        File.WriteAllText(Path.Combine(folder, "version.json"), JsonSerializer.Serialize(new { version }));
        File.WriteAllText(Path.Combine(folder, "ready.json"), "{}");
        File.WriteAllText(Path.Combine(root, "selection.json"), JsonSerializer.Serialize(new { Current = version }));
    }

    [Fact]
    public async Task PublishedLibraryInvalidatesIntentCatalogAndRollbackRebindsSelection()
    {
        using var fixture = new Fixture();
        using var service = fixture.Service();
        await service.LoadCatalogAsync();
        Publish(fixture, "20261212-192214-309", fixture.Entry with { FileName = "Annie/1001/Annie.wad.client" });
        Assert.Empty(service.Catalog);
        var previous = Assert.Single(await service.LoadCatalogAsync());
        File.Delete(Path.Combine(fixture.Work, "verified-packs", "selection.json"));
        var result = await service.ApplyAsync(fixture.Game, [previous]);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(fixture.Entry, Assert.Single(service.Catalog));
    }

    [Fact]
    public async Task RemovedSkinCannotBeReboundToOtherChroma()
    {
        using var fixture = new Fixture();
        using var service = fixture.Service();
        var old = Assert.Single(await service.LoadCatalogAsync());
        Publish(fixture, "20261212-192214-309", old with { ChromaId = "1002" });
        var result = await service.ApplyChampionBaseAsync(fixture.Game, old);
        Assert.Equal("catalog", result?.Stage);
        Assert.Equal("1002", Assert.Single(service.Catalog).ChromaId);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public async Task ManualShacoSlotBuildsCorrectArchiveAndDoesNotReuseSkin0Cache()
    {
        using var fixture = new Fixture();
        static ulong Hash(string path) => XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(path));
        static byte[] Bin(uint id, byte marker, uint? link)
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(0x504f5250); writer.Write(3); writer.Write(0);
            writer.Write(link.HasValue ? 2 : 1);
            writer.Write(1);
            if (link.HasValue) writer.Write(2);
            writer.Write(link.HasValue ? 16 : 7);
            writer.Write(id); writer.Write((ushort)0); writer.Write(marker);
            if (link.HasValue)
            {
                writer.Write(SkinPackKeys.LinkProperty); writer.Write((byte)0x84); writer.Write(link.Value);
                writer.Write(6); writer.Write(link.Value); writer.Write((ushort)0);
            }
            return ms.ToArray();
        }
        static Dictionary<ulong, byte[]> Slot(int slot, byte marker)
        {
            uint id = SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path("shaco", slot));
            return new()
            {
                [Hash($"data/characters/shaco/skins/skin{slot}.bin")] = Bin(id, marker, (uint)(123 + slot)),
                [Hash($"data/characters/shaco/animations/skin{slot}.bin")] = Bin((uint)(789 + slot), marker, null)
            };
        }
        static byte[] Wad(Dictionary<ulong, byte[]> chunks)
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(new byte[] { 82, 87, 3, 0 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(chunks.Count);
            int offset = WadFile.TocStart + chunks.Count * WadFile.EntrySize;
            foreach (var (key, data) in chunks)
            {
                writer.Write(key);
                writer.Write(offset); writer.Write(data.Length); writer.Write(data.Length); writer.Write(0);
                writer.Write(XxHash3.HashToUInt64(data)); offset += data.Length;
            }
            foreach (var data in chunks.Values) writer.Write(data);
            return ms.ToArray();
        }
        var wad = Path.Combine(fixture.Game, "DATA", "FINAL", "Champions", "Shaco.wad.client");
        Directory.CreateDirectory(Path.GetDirectoryName(wad)!);
        var originals = Slot(0, 1);
        foreach (var pair in Slot(6, 1)) originals.Add(pair.Key, pair.Value);
        byte[] original = Wad(originals);
        File.WriteAllBytes(wad, original);
        string package = Path.Combine(fixture.Root, "shaco.fantome");
        using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry("WAD/Shaco.wad.client").Open()) stream.Write(Wad(Slot(0, 42)));
        var entry = fixture.Entry with { ChampionKey = "Shaco", SkinId = 35071, SkinNum = 71, FileName = "shaco.fantome",
            Size = new FileInfo(package).Length, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))) };
        File.WriteAllText(fixture.Manifest, JsonSerializer.Serialize(new { files = new[] { entry } }));
        fixture.Runner.Champion = "Shaco";
        int slotImports = 0;
        fixture.Runner.Result = args =>
        {
            if (args[0] == "import")
            {
                if (Path.GetFileName(args[1]) == "slot.zip") slotImports++;
                using var zip = System.IO.Compression.ZipFile.OpenRead(args[1]);
                using var stream = zip.GetEntry("WAD/Shaco.wad.client")!.Open();
                using var output = File.Create(Path.Combine(args[2], "WAD", "Shaco.wad.client"));
                stream.CopyTo(output);
            }
            if (args[0] == "mkoverlay")
            {
                var dir = Directory.CreateDirectory(Path.Combine(args[2], "DATA", "FINAL", "Champions"));
                string mod = Path.Combine(args[1], "mod_0", "WAD", "Shaco.wad.client");
                var merged = new Dictionary<ulong, byte[]>(originals);
                foreach (var chunk in WadFile.Read(mod).Entries)
                    merged[chunk.Hash] = PackAudit.Read(mod, chunk, importedArchive: true);
                File.WriteAllBytes(Path.Combine(dir.FullName, "Shaco.wad.client"), Wad(merged));
            }
            return new(true, "");
        };
        using var service = fixture.Service(library: fixture.Root);
        var catalog = await service.LoadCatalogAsync();
        var ordinary = await service.ApplyAsync(fixture.Game, catalog);
        var manual = await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6);
        Assert.True(ordinary.Ok, ordinary.Message);
        Assert.True(manual.Ok, manual.Message);
        Assert.Equal(new SlotResourceReview(0, true, true, 0, 0, 0), ordinary.ResourceReview);
        Assert.Equal(new SlotResourceReview(6, true, true, 0, 0, 0)
            { EffectNote = "特效新匹配 0，未匹配 0，未解析表 1" }, manual.ResourceReview);
        var outputFile = Path.Combine(manual.OverlayPath, "DATA", "FINAL", "Champions", "Shaco.wad.client");
        var table = WadFile.Read(outputFile);
        Assert.Equal(4, table.Count);
        foreach (var (key, data) in Slot(0, 1)) Assert.Equal(data, PackAudit.Read(outputFile, table.ByHash[key]));
        var definition = table.ByHash[Hash("data/characters/shaco/skins/skin6.bin")];
        var animation = table.ByHash[Hash("data/characters/shaco/animations/skin6.bin")];
        Assert.Equal(Bin(SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path("shaco", 6)), 42, 129),
            PackAudit.Read(outputFile, definition));
        Assert.Equal(Bin(795, 42, null), PackAudit.Read(outputFile, animation));
        Assert.NotEqual(ordinary.OverlayPath, manual.OverlayPath);
        var cached = await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6);
        Assert.Equal(manual.OverlayPath, cached.OverlayPath);
        Assert.Equal(manual.ResourceReview, cached.ResourceReview);
        Assert.Equal(1, slotImports);
        await service.StopAsync();
        File.WriteAllBytes(outputFile, original);
        Assert.True((await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6)).Ok);
        Assert.Equal(2, slotImports);
        Assert.Equal(original, File.ReadAllBytes(wad));
        Publish(fixture, "20261212-192214-309", entry with { FileName = "Shaco/35071/Shaco.wad.client" });
        Assert.False((await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6)).Ok);
        Assert.Equal(2, slotImports);
    }

    [Theory]
    [InlineData("nasus", "skins", 5)]
    [InlineData("nasus", "animations", 1)]
    [InlineData("jade_nasus", "animations", 5)]
    public void IdentityUsesConfirmedSlotWithoutChangingOtherObjectReferences(string actor, string kind, int slot)
    {
        uint Id(int n) => SkinPackKeys.Fnv1a32($"characters/{actor}/{kind}/skin{n}");
        byte[] Definition(uint name)
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(0x504f5250); writer.Write(3); writer.Write(1);
            writer.Write((ushort)3); writer.Write("abc"u8);
            writer.Write(2); writer.Write(1); writer.Write(2);
            foreach (uint key in new[] { 123u, Id(slot) })
            {
                writer.Write(15); writer.Write(key); writer.Write((ushort)1);
                writer.Write(0x1d369c29); writer.Write((byte)0x11);
                writer.Write(key == 123 ? Id(25) : name);
            }
            return ms.ToArray();
        }
        var mapped = Definition(Id(25));
        var native = Definition(Id(slot));
        SkinPackBuilder.NormalizeObjectName(mapped, native, Id(slot), Id(25));
        Assert.Equal(native, mapped);
        var other = Definition(Id(17));
        SkinPackBuilder.NormalizeObjectName(other, native, Id(slot), Id(25));
        Assert.Equal(Definition(Id(17)), other);
        Assert.Throws<InvalidDataException>(() =>
            SkinPackBuilder.NormalizeObjectName(Definition(Id(25)), other, Id(slot), Id(25)));
    }

    [Fact]
    public void SlotLinkRewriteKeepsNativeLinksAndObjectBody()
    {
        const string oldPath = "data/characters/nasus/animations/skin0.bin";
        const string movedPath = "data/characters/nasus/animations/skin15.bin";
        const string nativePath = "data/characters/nasus/animations/skin25.bin";
        var paths = new[] { oldPath, movedPath, nativePath }.Select(x => XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(x))).ToHashSet();
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input);
        writer.Write(0x504f5250); writer.Write(3); writer.Write(2);
        foreach (string path in new[] { oldPath.ToUpperInvariant(), nativePath })
        {
            writer.Write((ushort)path.Length); writer.Write(Encoding.UTF8.GetBytes(path));
        }
        writer.Write(1); writer.Write(1); writer.Write(6); writer.Write(123); writer.Write((ushort)0);
        var raw = input.ToArray();
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [oldPath] = movedPath };
        var result = SkinPackBuilder.RemapLinks(raw, moved, paths);
        Assert.True(PackAudit.LinksTo(result, movedPath));
        Assert.True(PackAudit.LinksTo(result, nativePath));
        Assert.False(PackAudit.LinksTo(result, oldPath));
        Assert.Equal(raw[^18..], result[^18..]);
        Assert.Same(result, SkinPackBuilder.RemapLinks(result, moved, paths));
        paths.Remove(XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(movedPath)));
        Assert.Throws<InvalidDataException>(() => SkinPackBuilder.RemapLinks(raw, moved, paths));
    }

    [Fact]
    public async Task InvalidPrewarmOutputIsNotPublishedAndRetryBuildsAValidOverlay()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var entry = Assert.Single(await service.LoadCatalogAsync());
        var store = new ChampionBaseStore(Path.Combine(fixture.Work, "champions"));
        fixture.Runner.Result = args =>
        {
            if (args[0] == "mkoverlay")
            {
                Directory.CreateDirectory(args[2]);
                File.WriteAllBytes(Path.Combine(args[2], "Map11.wad.client"), new byte[1024]);
            }
            return new(true, "");
        };
        Assert.Equal("mkoverlay", (await service.EnsureBaseAsync(fixture.Game, entry))?.Stage);
        Assert.Null(store.Read(entry.ChampionKey));
        Assert.DoesNotContain(fixture.Runner.Calls, args => args[0] == "runoverlay");

        fixture.Runner.Result = null;
        var applied = await service.ApplyChampionBaseAsync(fixture.Game, entry);
        Assert.True(applied?.Ok == true, applied?.Message);
        Assert.Equal(2, fixture.Runner.Calls.Count(args => args[0] == "import"));
        Assert.Equal(applied!.OverlayPath, store.Read(entry.ChampionKey)?.OverlayDirectory);
        Assert.NotNull(WadFile.Read(Path.Combine(applied.OverlayPath, "Annie.wad.client")));
    }

    [Fact]
    public async Task CancelledPrewarmPreservesPublishedBaseAndRunningOverlay()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var entry = Assert.Single(await service.LoadCatalogAsync());
        var first = await service.ApplyChampionBaseAsync(fixture.Game, entry);
        Assert.True(first?.Ok == true, first?.Message);
        File.SetLastWriteTimeUtc(Path.Combine(fixture.Game, "League of Legends.exe"), DateTime.UtcNow.AddHours(-1));
        using var cancel = new CancellationTokenSource();
        fixture.Runner.Result = args =>
        {
            if (args[0] == "mkoverlay") cancel.Cancel();
            return new(true, "");
        };
        Assert.Equal("cancelled", (await service.EnsureBaseAsync(fixture.Game, entry, cancel.Token))?.Stage);
        var store = new ChampionBaseStore(Path.Combine(fixture.Work, "champions"));
        Assert.Equal(first!.OverlayPath, store.Read(entry.ChampionKey)?.OverlayDirectory);
        Assert.True(service.IsRunning);
        Assert.True(File.Exists(Path.Combine(first.OverlayPath, "Annie.wad.client")));

        fixture.Runner.Result = null;
        var warm = await service.EnsureBaseAsync(fixture.Game, entry);
        Assert.True(warm?.Ok == true, warm?.Message);
        Assert.NotEqual(first.OverlayPath, warm!.OverlayPath);
        Assert.True(service.IsRunning);
        Assert.True(Directory.Exists(first.OverlayPath));
        Assert.Single(fixture.Runner.Calls, args => args[0] == "runoverlay");
    }

    [Fact]
    public async Task CorruptedPublishedBaseIsRebuiltInsteadOfReused()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var entry = Assert.Single(await service.LoadCatalogAsync());
        var warm = await service.EnsureBaseAsync(fixture.Game, entry);
        Assert.True(warm?.Ok == true, warm?.Message);
        File.WriteAllBytes(Path.Combine(warm!.OverlayPath, "Annie.wad.client"), new byte[1024]);

        var result = await service.ApplyChampionBaseAsync(fixture.Game, entry);
        Assert.True(result?.Ok == true, result?.Message);
        Assert.NotEqual(warm.OverlayPath, result!.OverlayPath);
        Assert.False(Directory.Exists(warm.OverlayPath));
        Assert.Equal(2, fixture.Runner.Calls.Count(args => args[0] == "mkoverlay"));
    }

    [Fact]
    public async Task OrdinaryFallbackDoesNotStartAnInvalidOverlay()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var entries = await service.LoadCatalogAsync();
        fixture.Runner.Result = args =>
        {
            if (args[0] == "mkoverlay")
            {
                Directory.CreateDirectory(args[2]);
                File.WriteAllBytes(Path.Combine(args[2], "Annie.wad.client"), new byte[1024]);
            }
            return new(true, "");
        };
        Assert.Equal("mkoverlay", (await service.ApplyAsync(fixture.Game, entries)).Stage);
        Assert.DoesNotContain(fixture.Runner.Calls, args => args[0] == "runoverlay");
    }

    [Fact]
    public async Task DisklessUpdateInvalidatesSameLengthSameTimestampOverlay()
    {
        using var fixture = new Fixture();
        using var service = fixture.Service();
        var entries = await service.LoadCatalogAsync();
        Assert.True((await service.ApplyAsync(fixture.Game, entries)).Ok);
        await service.StopAsync();
        string wad = Path.Combine(fixture.Game, "DATA", "FINAL", "Champions", "Annie.wad.client");
        DateTime originalTime = File.GetLastWriteTimeUtc(wad);
        long length = new FileInfo(wad).Length;
        fixture.Runner.WriteWad(wad, 2);
        File.SetLastWriteTimeUtc(wad, originalTime);
        Assert.Equal(length, new FileInfo(wad).Length);
        Assert.True((await service.ApplyAsync(fixture.Game, entries)).Ok);
        Assert.Equal(2, fixture.Runner.Calls.Count(args => args[0] == "mkoverlay"));
    }

    [Fact]
    public async Task UnchangedDefaultDefinitionDoesNotStartAnOverlay()
    {
        using var fixture = new Fixture();
        using var service = fixture.Service();
        fixture.Runner.WriteWad(Path.Combine(fixture.Game, "DATA", "FINAL", "Champions", "Annie.wad.client"));
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.False(result.Ok);
        Assert.Equal("slot-review", result.Stage);
        Assert.DoesNotContain(fixture.Runner.Calls, call => call[0] == "runoverlay");
    }

    [Fact]
    public async Task OrdinaryApplyReusesCompleteOverlayWithoutRewritingWad()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var entries = await service.LoadCatalogAsync();
        var first = await service.ApplyAsync(fixture.Game, entries);
        Assert.True(first.Ok, first.Message);
        string path = Path.Combine(first.OverlayPath, "Annie.wad.client");
        byte[] original = File.ReadAllBytes(path);

        var second = await service.ApplyAsync(fixture.Game, entries);
        Assert.True(second.Ok, second.Message);
        Assert.Equal(first.OverlayPath, second.OverlayPath);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Single(fixture.Runner.Calls, args => args[0] == "mkoverlay");
        Assert.Equal(2, fixture.Runner.Calls.Count(args => args[0] == "runoverlay"));
    }

    [Fact]
    public async Task OverlayKeepsStdinOpenAndDisposesItsOwnProcess()
    {
        if (!OperatingSystem.IsWindows()) return;
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var runner = new CslolToolRunner(shell);
        var session = await runner.StartOverlayAsync(["-NoProfile", "-Command", "Write-Output 'Waiting'; [Console]::ReadLine() | Out-Null"], _ => { }, default);
        Assert.True(session.IsRunning);
        int pid = session.Pid; session.Dispose();
        Assert.False(session.IsRunning);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
    }

    [Fact]
    public async Task OverlayEarlyExitIsReportedInsteadOfSuccessfulApplication()
    {
        if (!OperatingSystem.IsWindows()) return;
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var runner = new CslolToolRunner(shell);
        var error = await Assert.ThrowsAsync<IOException>(() => runner.StartOverlayAsync(["/d", "/c", "echo startup-failure & exit /b 5"], _ => { }, default));
        Assert.Contains("startup-failure", error.Message);
    }

    [Fact]
    public async Task AppliesVerifiedPackagesWithArgumentBoundariesAndStopsOnlyOwnedOverlay()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var catalog = await service.LoadCatalogAsync();
        Assert.Equal("Annie", Assert.Single(catalog).ChampionKey);
        var result = await service.ApplyAsync(fixture.Game, catalog);
        Assert.True(result.Ok, result.Message); Assert.Equal("waiting", result.Stage);
        Assert.True(service.IsRunning); Assert.Equal(3, fixture.Runner.Calls.Count);
        Assert.Contains("--game:" + fixture.Game, fixture.Runner.Calls[0]);
        Assert.Equal(fixture.Entry.Size, new FileInfo(fixture.Runner.Calls[0][1]).Length);
        Assert.True((await service.StopAsync()).Ok); Assert.False(service.IsRunning);
        Assert.True(fixture.Runner.Session.Disposed);
    }

    [Fact]
    public async Task ForeignResourceLoaderRejectsBeforeToolsAndIsPreserved()
    {
        using var fixture = new Fixture(); using var service = fixture.Service();
        var loader = Path.Combine(fixture.Game, "HID.dll");
        await File.WriteAllTextAsync(loader, "foreign-loader");
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.Equal("loader-conflict", result.Stage); Assert.Empty(fixture.Runner.Calls);
        Assert.Equal("foreign-loader", await File.ReadAllTextAsync(loader));
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task RunningGameRejectsBeforeAnyToolAndDoesNotStopExistingOverlay()
    {
        using var fixture = new Fixture(); bool running = false;
        using var service = fixture.Service(game: () => running);
        var entries = await service.LoadCatalogAsync(); Assert.True((await service.ApplyAsync(fixture.Game, entries)).Ok);
        int count = fixture.Runner.Calls.Count; running = true;
        Assert.Equal("game-running", (await service.ApplyAsync(fixture.Game, entries)).Stage);
        Assert.Equal(count, fixture.Runner.Calls.Count); Assert.False(fixture.Runner.Session.Disposed);
    }

    [Fact]
    public async Task MemoryEngineAndForeignEntriesRejectWithoutStartingTools()
    {
        using var fixture = new Fixture(); bool memory = true; using var service = fixture.Service(memory: () => memory);
        var entries = await service.LoadCatalogAsync();
        Assert.Equal("engine-conflict", (await service.ApplyAsync(fixture.Game, entries)).Stage);
        memory = false;
        Assert.Equal("catalog", (await service.ApplyAsync(fixture.Game, [fixture.Entry with { FileName = "other" }])).Stage);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public async Task SameChampionIncludingChromasConflictsBeforeImport()
    {
        using var fixture = new Fixture();
        var chroma = fixture.Entry with { ChromaId = "2", FileName = "other.fantome" };
        await File.WriteAllTextAsync(fixture.Manifest, JsonSerializer.Serialize(new { files = new[] { fixture.Entry, chroma } }));
        using var service = fixture.Service(); var catalog = await service.LoadCatalogAsync();
        Assert.Equal("conflict", (await service.ApplyAsync(fixture.Game, catalog)).Stage);
        Assert.Equal(catalog[0].ConflictKey, catalog[1].ConflictKey); Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public async Task CorruptedSameLengthCacheIsReplacedUsingHash()
    {
        using var fixture = new Fixture();
        var cache = Path.Combine(fixture.Work, "package-cache", fixture.Entry.Sha256 + ".fantome");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await File.WriteAllBytesAsync(cache, new byte[fixture.Entry.Size]);
        using var service = fixture.Service(); var entries = await service.LoadCatalogAsync();
        Assert.True((await service.ApplyAsync(fixture.Game, entries)).Ok);
        Assert.Equal(fixture.Plain, await File.ReadAllBytesAsync(cache));
    }

    [Fact]
    public async Task StopCancelsImportAndPreventsLaterOverlayStart()
    {
        using var fixture = new Fixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Runner.Import = async token => { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); };
        using var service = fixture.Service(); var entries = await service.LoadCatalogAsync();
        var apply = service.ApplyAsync(fixture.Game, entries); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = await service.StopAsync(); var result = await apply;
        Assert.True(stopped.Ok); Assert.Equal("cancelled", result.Stage); Assert.False(service.IsRunning);
        Assert.Single(fixture.Runner.Calls);
    }

    [Fact]
    public async Task GameStartingDuringPreparationPreventsOverlay()
    {
        using var fixture = new Fixture(); bool running = false;
        fixture.Runner.Import = _ => { running = true; return Task.CompletedTask; };
        using var service = fixture.Service(game: () => running); var entries = await service.LoadCatalogAsync();
        Assert.Equal("game-running", (await service.ApplyAsync(fixture.Game, entries)).Stage);
        Assert.Single(fixture.Runner.Calls); Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task LocalLibraryTakesPriorityAndVerifiesHashWithoutReadingPackage()
    {
        using var fixture = new Fixture(); var library = Path.Combine(fixture.Root, "skinlib");
        var source = Path.Combine(library, "Annie", "Goth Annie", "Goth Annie.fantome");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!); await File.WriteAllBytesAsync(source, fixture.Plain);
        await File.WriteAllTextAsync(fixture.Package, "invalid encrypted package");
        using var service = fixture.Service(library: library); var entries = await service.LoadCatalogAsync();
        Assert.True((await service.ApplyAsync(fixture.Game, entries)).Ok);
        Assert.Equal(source, fixture.Runner.Calls[0][1]);
    }

    [Theory]
    [InlineData("import", false)]
    [InlineData("import", true)]
    [InlineData("mkoverlay", false)]
    [InlineData("mkoverlay", true)]
    public async Task GameReadFailureRetriesWithLocalMirrorButStartsAgainstRealGame(string stage, bool warningOnly)
    {
        using var fixture = new Fixture();
        var wad = Path.Combine(fixture.Game, "DATA", "FINAL", "Champions", "Annie.wad.client");
        bool failed = false;
        fixture.Runner.Result = args =>
        {
            if (args[0] == stage && !failed)
            {
                failed = true;
                return new(warningOnly, "[WRN] Failed to open game wad file DATA/FINAL/Champions/Annie.wad.client: mapping failed");
            }
            return new(true, "");
        };
        using var service = fixture.Service();
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.True(result.Ok, result.Message);
        var retries = fixture.Runner.Calls.Where(args => args[0] == stage).ToArray();
        Assert.Equal(2, retries.Length);
        Assert.Contains("--game:" + fixture.Game, retries[0]);
        string mirror = Assert.Single(retries[1], arg => arg.StartsWith("--game:"))[7..];
        Assert.NotEqual(fixture.Game, mirror);
        Assert.Equal(await File.ReadAllBytesAsync(wad), await File.ReadAllBytesAsync(Path.Combine(mirror, "DATA", "FINAL", "Champions", "Annie.wad.client")));
        Assert.False(File.Exists(Path.Combine(mirror, "League of Legends.exe")));
        Assert.Contains("--game:" + fixture.Game, fixture.Runner.Calls.Last());
        Assert.Equal("runoverlay", fixture.Runner.Calls.Last()[0]);
        if (stage == "import") Assert.Contains("--game:" + mirror, fixture.Runner.Calls.Single(args => args[0] == "mkoverlay"));
    }

    [Fact]
    public async Task RepeatedMirrorReadFailureStopsWithoutStartingOverlay()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Game, "DATA", "FINAL"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Game, "DATA", "FINAL", "Annie.wad.client"), "payload");
        fixture.Runner.Result = _ => new(true, "Failed to open game wad file: Access denied");
        using var service = fixture.Service();
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.Equal("index-mirror", result.Stage);
        Assert.Equal(2, fixture.Runner.Calls.Count);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task UnrelatedToolFailureDoesNotCopyGameOrRetry()
    {
        using var fixture = new Fixture();
        fixture.Runner.Result = _ => new(false, "Invalid mod archive");
        using var service = fixture.Service();
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.Equal("import", result.Stage);
        Assert.Single(fixture.Runner.Calls);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "mirrors")));
    }

    [Fact]
    public async Task MissingGameResourcesReportMirrorFailureInsteadOfStartingOverlay()
    {
        using var fixture = new Fixture(includeGameResources: false);
        fixture.Runner.Result = _ => new(false, "Not a valid Game folder");
        using var service = fixture.Service();
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.Equal("index-mirror", result.Stage);
        Assert.Contains("DATA/FINAL", result.Message);
        Assert.Single(fixture.Runner.Calls);
    }

    [Fact]
    public async Task GameStartingDuringMirrorCopyPreventsRetryAndOverlay()
    {
        using var fixture = new Fixture(); bool running = false;
        Directory.CreateDirectory(Path.Combine(fixture.Game, "DATA", "FINAL"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Game, "DATA", "FINAL", "Annie.wad.client"), "payload");
        fixture.Runner.Result = _ => new(false, "Not a valid Game folder");
        using var service = fixture.Service(game: () => running);
        service.StatusChanged += status => { if (status.Contains("镜像已准备")) running = true; };
        var result = await service.ApplyAsync(fixture.Game, await service.LoadCatalogAsync());
        Assert.Equal("game-running", result.Stage);
        Assert.Single(fixture.Runner.Calls);
    }

    [Theory]
    [InlineData(-1, 20)]
    [InlineData(10000, 20)]
    [InlineData(0, -1)]
    public void PackageRejectsInvalidEntryRanges(long offset, int size)
    {
        using var fixture = new Fixture(); fixture.WritePackage(offset, size);
        using var store = new SkinPackageStore(fixture.Package, fixture.Key);
        Assert.Throws<InvalidDataException>(() => store.Find(fixture.Entry.FileName));
    }

    [Fact]
    public async Task WrongAuthenticationTagDoesNotPublishPartialFantome()
    {
        using var fixture = new Fixture(); var bytes = await File.ReadAllBytesAsync(fixture.Package); bytes[12] ^= 1;
        await File.WriteAllBytesAsync(fixture.Package, bytes);
        using var service = fixture.Service(); var entries = await service.LoadCatalogAsync();
        Assert.False((await service.ApplyAsync(fixture.Game, entries)).Ok);
        Assert.Empty(fixture.Runner.Calls);
        Assert.Empty(Directory.EnumerateFiles(fixture.Work, "*.fantome", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task NativeCoreCannotEnableWhenFileEngineOwnsSession()
    {
        var service = new NativeSkinCoreService(new NeverTransport(), memoryAllowed: () => false);
        Assert.Throws<SkinCoreException>(() => service.SetEnabled(true));
        await Assert.ThrowsAsync<SkinCoreException>(() => service.GetCatalogAsync());
    }

    private sealed class NeverTransport : ISkinCoreTransport

    { public Task<SkinCoreReply> InvokeAsync(IReadOnlyList<string> args, CancellationToken token) => throw new InvalidOperationException("Transport must not run"); }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "cslol-tests-" + Guid.NewGuid().ToString("N"));
        public string Game => Path.Combine(Root, "game with spaces");
        public string Work => Path.Combine(Root, "work");
        public string Manifest => Path.Combine(Root, "manifest.json");
        public string Package => Path.Combine(Root, "skins.plskin");
        public string Key { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        public byte[] Plain { get; } = Encoding.UTF8.GetBytes("synthetic fantome fixture");
        public CslolSkinEntry Entry { get; }
        public Runner Runner { get; } = new();

        public Fixture(bool includeGameResources = true)
        {
            Directory.CreateDirectory(Game); Directory.CreateDirectory(Path.Combine(Game, "DATA"));
            File.WriteAllText(Path.Combine(Game, "League of Legends.exe"), "fixture");
            if (includeGameResources)
            {
                var folder = Directory.CreateDirectory(Path.Combine(Game, "DATA", "FINAL", "Champions"));
                Runner.WriteWad(Path.Combine(folder.FullName, "Annie.wad.client"), 1);
            }
            Directory.CreateDirectory(Path.Combine(Root, "tools"));
            foreach (var name in new[] { "mod-tools.exe", "cslol-dll.dll", "hashes.game.txt" }) File.WriteAllText(Path.Combine(Root, "tools", name), "fixture");
            Entry = new()
            {
                ChampionKey = "Annie",
                SkinName = "Goth Annie",
                SkinId = 1001,
                SkinNum = 1,
                FileName = "skins/Annie/Goth Annie.fantome",
                Size = Plain.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(Plain)).ToLowerInvariant()
            };
            File.WriteAllText(Manifest, JsonSerializer.Serialize(new { files = new[] { Entry } })); WritePackage();
        }

        public void WritePackage(long offset = 0, int? size = null)
        {
            var nonce = RandomNumberGenerator.GetBytes(12); var cipher = new byte[Plain.Length]; var tag = new byte[16];
            using (var aes = new AesGcm(Convert.FromBase64String(Key), 16)) aes.Encrypt(nonce, Plain, cipher, tag);
            using var stream = File.Create(Package); stream.Write(Encoding.ASCII.GetBytes("PLSKINPK")); stream.Write(BitConverter.GetBytes((uint)cipher.Length)); stream.Write(cipher);
            stream.Write(JsonSerializer.SerializeToUtf8Bytes(new
            {
                files = new[] { new { Entry.FileName, offset, encryptedSize = size ?? cipher.Length, size = size ?? Plain.Length,
                nonce = Convert.ToBase64String(nonce), tag = Convert.ToBase64String(tag) } }
            }));
        }

        public CslolSkinService Service(Func<bool>? memory = null, Func<bool>? game = null, string? library = null) =>
            new(Path.Combine(Root, "tools"), Package, Manifest, Work, Key, library, memory, game ?? (() => false), Runner,
                indexMirrorRoot: Path.Combine(Root, "mirrors"));

        public void Dispose()
        { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    private sealed class Runner : ICslolToolRunner
    {
        public string Champion = "Annie";
        public List<string[]> Calls { get; } = [];
        public Session Session { get; private set; } = new();
        public Func<CancellationToken, Task>? Import;
        public Func<IReadOnlyList<string>, CslolToolResult>? Result;

        public async Task<CslolToolResult> RunAsync(IReadOnlyList<string> args, Action<string> status, CancellationToken token)
        {
            Calls.Add(args.ToArray());
            if (args[0] == "import")
            {
                if (Import != null) await Import(token);
                Directory.CreateDirectory(Path.Combine(args[2], "WAD"));
                WriteWad(Path.Combine(args[2], "WAD", Champion + ".wad.client"));
            }
            CslolToolResult result = Result?.Invoke(args) ?? new(true, "");
            if (args[0] == "mkoverlay" && result.Ok && !Directory.Exists(args[2]))
            {
                if (!Directory.Exists(Path.Combine(args[1], "mod_0", "WAD")))
                    return new(false, "missing staged mod");
                Directory.CreateDirectory(args[2]);
                WriteWad(Path.Combine(args[2], Champion + ".wad.client"));
            }
            return result;
        }

        internal void WriteWad(string path, byte marker = 42)
        {
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(new byte[] { (byte)'R', (byte)'W', 3, 0 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(1u);
            writer.Write(XxHash64.HashToUInt64(Encoding.UTF8.GetBytes($"data/characters/{Champion.ToLowerInvariant()}/skins/skin0.bin")));
            writer.Write((uint)(WadFile.TocStart + WadFile.EntrySize));
            writer.Write(1u);
            writer.Write(1u);
            writer.Write(0u);
            writer.Write(XxHash3.HashToUInt64(new byte[] { marker }));
            writer.Write(marker);
        }

        public Task<ICslolOverlaySession> StartOverlayAsync(IReadOnlyList<string> args, Action<string> status, CancellationToken token)
        { Calls.Add(args.ToArray()); Session = new(); return Task.FromResult<ICslolOverlaySession>(Session); }
    }

    private sealed class Session : ICslolOverlaySession
    {
        public bool Disposed; public bool IsRunning => !Disposed; public int Pid => 123;

        public void Dispose() => Disposed = true;
    }
}
