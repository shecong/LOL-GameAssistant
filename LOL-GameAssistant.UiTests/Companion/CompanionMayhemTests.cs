using LOL.Companion;
using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.ChampionSelect;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LiveGame;
using LOL_GameAssistant.Application.Lobby;
using LOL_GameAssistant.Application.Players;
using LOL_GameAssistant.Application.Runtime;
using LOL_GameAssistant.Domain.ChampionSelect;
using LOL_GameAssistant.Domain.Coaching;
using LOL_GameAssistant.Domain.LeagueClient;
using LOL_GameAssistant.Domain.LiveGame;
using LOL_GameAssistant.Domain.Players;
using LOL_GameAssistant.Infrastructure.Companion;
using System.Text.Json;
using Xunit;
using static LOL_GameAssistant.UiTests.SecondPhaseRegressionTests;

namespace LOL_GameAssistant.UiTests;

public sealed class CompanionMayhemTests
{
    private static AugmentScanResult Scan(params int?[] ids) => new([], "private-status", "private-text")
    {
        Cards = ids.Select((id, i) => new AugmentCardScan(i, id, "private-card", [new(9999, .5)])).ToArray()
    };

    [Fact]
    public void OfferKeepsOnlyFreshDistinctCardPositionsFromOneScan()
    {
        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        var scan = Scan(1001, null, 1002, 999);
        var reversed = scan with { Cards = scan.Cards.Reverse().ToArray() };
        var projected = CompanionMayhemReader.ProjectOffer(reversed, start)!;
        Assert.Equal(new[] { 1001, 0, 1002, 0 }, projected.Cards);
        Assert.InRange(projected.RemainingSeconds, 1, 15);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(projected));
        Assert.DoesNotContain("9999", JsonSerializer.Serialize(projected));
        Assert.Null(CompanionMayhemReader.ProjectOffer(scan, scan.ScannedAt.AddTicks(1)));
        Assert.Null(CompanionMayhemReader.ProjectOffer(scan with { ScannedAt = DateTimeOffset.UtcNow.AddSeconds(-15) }, start));
        Assert.Null(CompanionMayhemReader.ProjectOffer(scan with { ScannedAt = DateTimeOffset.UtcNow.AddMinutes(1) }, start));
        foreach (var invalid in new[] { Scan(1001, 1002), Scan(1001, 1001, 1002), Scan(0, 1001, null),
            scan with { Cards = [scan.Cards[0], scan.Cards[0], scan.Cards[2]] },
            scan with { Cards = [scan.Cards[0], scan.Cards[2], scan.Cards[3]] } })
            Assert.Null(CompanionMayhemReader.ProjectOffer(invalid, start));
    }

    private static LiveClientGameSnapshot Live(string mode = "KIWI") => new(900, [], 350, mode)
    {
        Telemetry = new CoachingTelemetry
        {
            HasCompleteRoster = true, Gold = 900,
            Players =
            [
                new() { Key = "private-identity", Champion = "寒冰射手", Position = "ADC", IsSelf = true,
                    IsAlly = true, Kills = 5, Level = 9, HasItems = true,
                    Items = [new(-1, "private-item", 1), new(3006, "狂战士胫甲", 1)] },
                new() { IsAlly = true, Kills = 6, HasItems = true },
                new() { IsAlly = false, Kills = 2, HasItems = false }
            ]
        }
    };

    private static CompanionMayhemReader Reader(Func<GameSessionContext?> session, Func<Task<ActiveGameSnapshot?>> current,
        Func<int>? draft = null, Func<AugmentScanResult?>? review = null, Func<int, Task<OpggBuildChoices>>? builds = null) =>
        new(Service<ILobbyService>((_, _) => current()),
            Service<IChampionSelectService>((_, _) => Task.FromResult<ChampionSelectionSnapshot?>(new()
            {
                LocalPlayerCellId = 2, MyTeam = [new() { CellId = 1, ChampionId = 99 },
                    new() { CellId = 2, ChampionPickIntent = draft?.Invoke() ?? 0 }]
            })),
            Service<IPlayerProfileService>((_, _) => Task.FromResult<PlayerProfile?>(
                new("private-owner", "private-account", "", 0, 0, 0, 0))),
            Service<IChampionCatalog>((m, _) => m.Name == "FindIdByDisplayName" ? 22 : "寒冰射手"),
            Service<IOpggBuildApplyService>((_, args) => builds?.Invoke((int)args[0]!) ??
                Task.FromResult(OpggBuildChoices.Failure("offline"))),
            Service<IGameAssetService>((_, _) => Task.FromResult("装备")),
            Service<IAugmentReviewService>((_, _) => review?.Invoke()), session);

    private static Task<ActiveGameSnapshot?> Current(int queue, string mode = "", long gameId = 0, int champion = 0) =>
        Task.FromResult<ActiveGameSnapshot?>(new()
        {
            QueueId = queue, GameMode = mode, GameId = gameId,
            TeamTwo = [new() { Puuid = "private-owner", ChampionId = champion }]
        });

    [Theory]
    [InlineData(2400, "", "ARAM", true)]
    [InlineData(3270, "", "ARAM", true)]
    [InlineData(0, "kiwi", "", true)]
    [InlineData(0, "", "KIWI", true)]
    [InlineData(450, "KIWI", "KIWI", false)]
    [InlineData(420, "", "CLASSIC", false)]
    public async Task QueueOverridesModeAndLegacyScoreboardRemainsIntact(int queue, string mode, string liveMode, bool mayhem)
    {
        using var session = new GameSessionContext(123);
        var reader = Reader(() => session, () => Current(queue, mode), review: () => Scan(1001, 1002, null));
        var live = Service<ILiveClientGameStateService>((_, _) => Task.FromResult(Live(liveMode)));
        var frame = await new CompanionSnapshotReader(live, () => (1, GameFlowPhase.InProgress), reader).ReadAsync(default);
        Assert.Equal("playing", frame.Phase);
        Assert.Equal(11, frame.AllyKills);
        Assert.Equal(2, frame.EnemyKills);
        Assert.Equal(900, frame.Gold);
        Assert.Equal("寒冰射手", frame.Champion);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(frame));
        Assert.Equal(mayhem, frame.Mayhem != null);
        if (mayhem)
        {
            Assert.Equal(22, frame.Mayhem!.ChampionId);
            Assert.Equal(3006, Assert.Single(frame.Mayhem.Items!).Id);
            Assert.Equal(new[] { 1001, 1002, 0 }, frame.Mayhem.Offer!.Cards);
            Assert.Equal(new[] { 3006 }, frame.Players![0].ItemIds);
            Assert.Empty(frame.Players[1].ItemIds!);
            Assert.Null(frame.Players[2].ItemIds);
        }
        else Assert.All(frame.Players!, p => Assert.Null(p.ItemIds));
    }

    [Fact]
    public void DraftSwapReconnectAndNextGameUseTheCorrectHeroAndMatchKey()
    {
        using var first = new GameSessionContext(123);
        using var second = new GameSessionContext(456);
        var session = first;
        int pick = 22;
        var reader = Reader(() => session, () => Current(2400, gameId: session.GameId, champion: 51), () => pick);
        var draft = reader.Read((1, GameFlowPhase.ChampSelect), null, default)!;
        Assert.Equal(22, draft.ChampionId);
        pick = 99;
        Assert.Equal(99, reader.Read((1, GameFlowPhase.ChampSelect), null, default)!.ChampionId);
        var playing = reader.Read((3, GameFlowPhase.InProgress), null, default)!;
        Assert.Equal(draft.MatchKey, playing.MatchKey);
        Assert.Equal(51, playing.ChampionId);
        var reconnect = reader.Read((4, GameFlowPhase.Reconnect), null, default)!;
        Assert.Equal(playing.MatchKey, reconnect.MatchKey);
        session = second;
        Assert.NotEqual(playing.MatchKey, reader.Read((5, GameFlowPhase.InProgress), null, default)!.MatchKey);
    }

    [Fact]
    public void PreviousLcuSessionCannotPinItsHeroToTheNextGame()
    {
        using var session = new GameSessionContext(456);
        var previous = Current(2400, gameId: 123, champion: 99);
        var reader = Reader(() => session, () => previous);
        var current = reader.Read((1, GameFlowPhase.InProgress), Live(), default);
        Assert.Equal(22, current?.ChampionId);
        previous = Current(2400, gameId: 456, champion: 22);
        Assert.Equal(22, reader.Read((1, GameFlowPhase.InProgress), Live(), default)!.ChampionId);
    }

    [Theory]
    [InlineData(450)]
    [InlineData(2400)]
    public void LateGameIdInvalidatesCachedQueueAndHeroEvenWithoutPhaseChange(int previousQueue)
    {
        using var session = new GameSessionContext(0);
        var current = Current(previousQueue, gameId: 123, champion: 99);
        var reader = Reader(() => session, () => current);
        var initial = reader.Read((1, GameFlowPhase.InProgress), null, default);
        if (previousQueue == 450) Assert.Null(initial);
        else Assert.Equal(99, initial!.ChampionId);

        session.GameId = 456;
        current = Current(2400, gameId: 456, champion: 22);
        var corrected = reader.Read((1, GameFlowPhase.InProgress), Live(), default)!;
        Assert.Equal(22, corrected.ChampionId);
    }

    [Fact]
    public async Task LatePlanFromSwappedChampionCannotOverwriteCurrentRoutesAndAugments()
    {
        int pick = 22;
        var previous = new TaskCompletionSource<OpggBuildChoices>(TaskCreationOptions.RunContinuationsAsynchronously);
        static OpggBuildChoices Plan(int hero) => new(true, "", "", "",
            [new(1, [0, 1036], [3006, 3031, 3036], [3085, -1], 0, 0, [], 100, 50),
             new(2, [], [0, 3031, 3036], [], 0, 0, [], 80, 40)],
            "aram_mayhem", [new(1001, 1, 10, 5), new(1002, 1, 30, 5), new(1001, 1, 1, 1),
                new(999, 1, 40, 30)], ChampionId: hero);
        var reader = Reader(() => null, () => Current(2400), () => pick,
            builds: hero => hero == 22 ? previous.Task : Task.FromResult(Plan(hero)));
        CompanionMayhem Read() => reader.Read((1, GameFlowPhase.ChampSelect), null, default)!;
        Assert.Empty(Read().Routes);
        var stale = Field<Task>(reader, "_plan");
        pick = 99;
        Assert.Equal(99, Read().ChampionId);
        await Field<Task>(reader, "_plan").WaitAsync(TimeSpan.FromSeconds(5));
        previous.SetResult(Plan(22) with { Options = [], Augments = [] });
        await stale.WaitAsync(TimeSpan.FromSeconds(5));
        var frame = Read();
        Assert.Equal(99, frame.ChampionId);
        var route = Assert.Single(frame.Routes);
        Assert.Equal(new[] { 1036 }, route.Starter);
        Assert.Equal(new[] { 3006, 3031, 3036 }, route.Core);
        Assert.Equal(new[] { 3085 }, route.Optional);
        Assert.Equal(new[] { 1002, 1001 }, frame.AugmentIds);
        Assert.Equal(new[] { 3006, 3031, 3036, 1036, 3085 }, frame.Shop.Select(item => item.Id));
    }

    [Fact]
    public async Task LateLiveResponseIsDiscardedWhenTheGameEnds()
    {
        var pending = new TaskCompletionSource<LiveClientGameSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var live = Service<ILiveClientGameStateService>((_, _) => pending.Task);
        var phase = (1L, GameFlowPhase.InProgress);
        var reading = new CompanionSnapshotReader(live, () => phase).ReadAsync(default);
        phase = (2L, GameFlowPhase.EndOfGame);
        pending.SetResult(Live());
        var frame = await reading;
        Assert.Equal("results", frame.Phase);
        Assert.Null(frame.Players);
        Assert.Null(frame.GameSeconds);
        Assert.Null(frame.Mayhem);
    }
}
