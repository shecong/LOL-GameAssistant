using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Infrastructure.Skins;
using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class CslolSkinServiceTests
{
    [Fact]
    public async Task ManualShacoSlotBuildsCorrectArchiveAndDoesNotReuseSkin0Cache()
    {
        using var fixture = new Fixture();
        var entry = fixture.Entry with { ChampionKey = "Shaco", SkinId = 35071, SkinNum = 71 };
        File.WriteAllText(fixture.Manifest, JsonSerializer.Serialize(new { files = new[] { entry } }));
        File.WriteAllText(Path.Combine(fixture.Root, "tools", "hashes.game.txt"),
            "0000000000000006 data/characters/shaco/skins/skin6.bin\n0000000000000047 data/characters/shaco/skins/skin71.bin");
        string wad = Path.Combine(fixture.Game, "DATA", "FINAL", "Champions", "Shaco.wad.client");
        Directory.CreateDirectory(Path.GetDirectoryName(wad)!);
        static byte[] Bin(int slot, uint link)
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(SkinPackKeys.Fnv1a32(SkinPackKeys.Key1Path("shaco", slot)));
            writer.Write(SkinPackKeys.LinkProperty);
            writer.Write((byte)0);
            writer.Write(link);
            return ms.ToArray();
        }
        byte[] source = Bin(6, 123), target = Bin(71, 999);
        using (var writer = new BinaryWriter(File.Create(wad)))
        {
            writer.Write(new byte[] { (byte)'R', (byte)'W', 3, 0 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(2u);
            uint offset = WadFile.TocStart + 2 * WadFile.EntrySize;
            foreach (var item in new[] { (Hash: 6ul, Data: source), (Hash: 71ul, Data: target) })
            {
                writer.Write(item.Hash);
                writer.Write(offset);
                writer.Write((uint)item.Data.Length);
                writer.Write((uint)item.Data.Length);
                writer.Write(0u);
                writer.Write(0ul);
                offset += (uint)item.Data.Length;
            }
            writer.Write(source);
            writer.Write(target);
        }
        byte[] original = File.ReadAllBytes(wad);
        fixture.Runner.Champion = "Shaco";
        int slotImports = 0;
        fixture.Runner.Result = args =>
        {
            if (args[0] == "import" && Path.GetFileName(args[1]) == "slot.zip")
            {
                slotImports++;
                using var archive = System.IO.Compression.ZipFile.OpenRead(args[1]);
                Assert.Null(archive.GetEntry("raw/data/characters/shaco/skins/skin0.bin"));
                using var stream = archive.GetEntry("raw/data/characters/shaco/skins/skin6.bin")!.Open();
                using var reader = new BinaryReader(stream);
                Assert.Equal(source, reader.ReadBytes(source.Length));
            }
            return new(true, "");
        };
        using var service = fixture.Service();
        var catalog = await service.LoadCatalogAsync();
        var ordinary = await service.ApplyAsync(fixture.Game, catalog);
        var manual = await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6);
        Assert.True(ordinary.Ok, ordinary.Message);
        Assert.True(manual.Ok, manual.Message);
        Assert.NotEqual(ordinary.OverlayPath, manual.OverlayPath);
        Assert.Equal(manual.OverlayPath, (await service.ApplyForSlotAsync(fixture.Game, catalog[0], 6)).OverlayPath);
        Assert.Equal(1, slotImports);
        Assert.Equal(original, File.ReadAllBytes(wad));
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
        Directory.CreateDirectory(Path.GetDirectoryName(wad)!);
        await File.WriteAllTextAsync(wad, "complete original WAD payload");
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
        using var fixture = new Fixture();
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

        public Fixture()
        {
            Directory.CreateDirectory(Game); Directory.CreateDirectory(Path.Combine(Game, "DATA"));
            File.WriteAllText(Path.Combine(Game, "League of Legends.exe"), "fixture");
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
        public Session Session { get; } = new();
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

        private static void WriteWad(string path)
        {
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(new byte[] { (byte)'R', (byte)'W', 3, 0 });
            writer.Write(new byte[WadFile.TocCountOffset - 4]);
            writer.Write(1u);
            writer.Write(1ul);
            writer.Write((uint)(WadFile.TocStart + WadFile.EntrySize));
            writer.Write(1u);
            writer.Write(1u);
            writer.Write(0u);
            writer.Write(1ul);
            writer.Write((byte)42);
        }

        public Task<ICslolOverlaySession> StartOverlayAsync(IReadOnlyList<string> args, Action<string> status, CancellationToken token)
        { Calls.Add(args.ToArray()); return Task.FromResult<ICslolOverlaySession>(Session); }
    }

    private sealed class Session : ICslolOverlaySession
    {
        public bool Disposed; public bool IsRunning => !Disposed; public int Pid => 123;

        public void Dispose() => Disposed = true;
    }
}
