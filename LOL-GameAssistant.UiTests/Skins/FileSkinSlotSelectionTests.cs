using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class FileSkinSlotSelectionTests
{
    private static readonly CslolSkinEntry Prestige = new() { ChampionKey = "Shaco", SkinId = 35071, SkinNum = 71 };
    private static readonly CslolSkinEntry AatroxBase = new() { ChampionKey = "Aatrox", ChampionId = 266, SkinId = 266007, SkinNum = 7 };
    private static readonly CslolSkinEntry AatroxChroma = AatroxBase with { ChromaId = "266040" };

    private static string Session(int champion, int selected, int chroma = 0) =>
        $$"""{"localPlayerCellId":2,"myTeam":[{"cellId":1,"championId":{{champion}},"selectedSkinId":35071},{"cellId":2,"championId":{{champion}},"selectedSkinId":{{selected}},"selectedChromaId":{{chroma}}}]}""";

    [Theory]
    [InlineData(35, 35000, 0, 0)]
    [InlineData(35, 35006, 0, 6)]
    [InlineData(35, 35071, 0, 71)]
    [InlineData(266, 266007, 0, 7)]
    [InlineData(266, 266007, 266040, 40)]
    [InlineData(266, 266007, 35072, null)]
    [InlineData(35, 36006, 0, null)]
    [InlineData(35, 0, 0, null)]
    public void ConfirmedSlotComesFromLocalMember(int champion, int selected, int chroma, int? expected) =>
        Assert.Equal(expected, FileSkinSlotSelection.ReadConfirmedSlot(Session(champion, selected, chroma), champion));

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{\"localPlayerCellId\":2,\"myTeam\":[{\"cellId\":2,\"championId\":35}]}")]
    [InlineData("{\"localPlayerCellId\":2,\"myTeam\":[{\"cellId\":2,\"championId\":1,\"selectedSkinId\":35006}]}")]
    public void UnconfirmedSelectionNeverMeansDefault(string? json) =>
        Assert.Null(FileSkinSlotSelection.ReadConfirmedSlot(json, 35));

    [Fact]
    public void RemapsAnyValidSourceSlotInsteadOfAssumingDefault()
    {
        Assert.Equal(FileSkinSlotRoute.Remapped, FileSkinSlotSelection.Choose(6, 71, Prestige));
        Assert.Equal(FileSkinSlotRoute.Default, FileSkinSlotSelection.Choose(0, 71, Prestige));
        Assert.Equal(FileSkinSlotRoute.Native, FileSkinSlotSelection.Choose(0, 0, null));
        Assert.Equal(FileSkinSlotRoute.Unknown, FileSkinSlotSelection.Choose(null, 71, Prestige));
        Assert.Equal(FileSkinSlotRoute.Remapped, FileSkinSlotSelection.Choose(7, 40, AatroxChroma));
        Assert.Equal(FileSkinSlotRoute.Unsupported, FileSkinSlotSelection.Choose(7, 40, null));
    }

    [Fact]
    public void ResolvesExactChromaWithoutSilentlyApplyingBaseOrCrossChampion()
    {
        CslolSkinEntry[] catalog = [AatroxChroma, AatroxBase, Prestige];
        Assert.Same(AatroxBase, FileSkinSlotSelection.FindTarget(catalog, 266, 266007, 0));
        Assert.Same(AatroxChroma, FileSkinSlotSelection.FindTarget(catalog, 266, 266007, 266040));
        Assert.Same(AatroxChroma, FileSkinSlotSelection.FindTarget(catalog, 266, 266040, 0));
        Assert.Null(FileSkinSlotSelection.FindTarget(catalog, 266, 266007, 266041));
        Assert.Null(FileSkinSlotSelection.FindTarget(catalog, 266, 266030, 266040));
        Assert.Null(FileSkinSlotSelection.FindTarget(catalog, 35, 35071, 266040));
    }

    [Fact]
    public async Task WaitsForTwoMatchingFreshSelectionReads()
    {
        var samples = new Queue<string?>([Session(266, 266000), Session(266, 266007), Session(266, 266007)]);
        Assert.Equal(7, await FileSkinSlotSelection.ReadStableSlotAsync(266, _ => Task.FromResult(samples.Dequeue()),
            default, minimumObserveMs: 0, sampleDelayMs: 10, maxSamples: 4));
        Assert.Empty(samples);
    }

    [Fact]
    public async Task IgnoresTheTransientUnownedSelectionUntilItSettles()
    {
        // 未拥有皮肤：先出现点击值 266007，随后被服务器回退到 266000。
        var samples = new Queue<string?>([
            Session(266, 266007), Session(266, 266007), Session(266, 266000), Session(266, 266000),
        ]);
        Assert.Equal(0, await FileSkinSlotSelection.ReadStableSlotAsync(266, _ => Task.FromResult(samples.Dequeue()),
            default, minimumObserveMs: 400, sampleDelayMs: 100, maxSamples: 6));
    }

    [Fact]
    public async Task DoesNotFallBackToDefaultWithUnstableSelection()
    {
        var samples = new Queue<string?>([Session(35, 35000), null, Session(35, 35000), null, Session(35, 35000), null]);
        Assert.Null(await FileSkinSlotSelection.ReadStableSlotAsync(35, _ => Task.FromResult(samples.Dequeue()),
            default, minimumObserveMs: 0, sampleDelayMs: 10, maxSamples: 6));
    }
}
