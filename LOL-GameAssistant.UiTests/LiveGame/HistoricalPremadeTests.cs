using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Domain.Teams;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using LOL_GameAssistant.LoLApi;
using Xunit;
using GameHeadModel = LOL_GameAssistant.Entity.GameHeadModel;

namespace LOL_GameAssistant.UiTests;

public sealed class HistoricalPremadeTests
{
    [Fact]
    public void RelationshipChainDoesNotBecomeThreePlayers()
    {
        var result = Detect(Game(1, "a", "b"), Game(2, "a", "b"), Game(3, "b", "c"), Game(4, "b", "c"));
        Assert.Equal(2, Assert.Single(result.Groups).Puuids.Count);
    }

    [Fact]
    public void WholeGroupMustShareAtLeastTwoDistinctMatches()
    {
        Assert.Empty(Detect(Game(1, "a", "b", "c")).Groups);
        var result = Detect(Game(1, "a", "b", "c"), Game(2, "a", "b", "c"));
        Assert.Equal(3, Assert.Single(result.Groups).Puuids.Count);
        Assert.Empty(Detect(Game(1, "a", "b"), Game(1, "a", "b")).Groups);
    }

    [Fact]
    public void MissingOrDuplicateSlotsNeverLinkPlayersOrDiscardUnrelatedSlots()
    {
        var missing = Game(2, "a", "b");
        missing.Participants![1].ParticipantId = missing.ParticipantIdentities![1].ParticipantId = 0;
        var duplicates = Game(3, "a", "b");
        duplicates.Participants!.Add(new() { ParticipantId = 2, TeamId = 200 });
        var ambiguous = Game(4, "a", "b");
        ambiguous.ParticipantIdentities![1].ParticipantId = 1;
        Assert.Empty(Detect(Game(1, "a", "b"), missing, duplicates, ambiguous).Groups);

        var partial = Game(5, "a", "b", "c");
        partial.Participants!.Add(new() { ParticipantId = 3, TeamId = 200 });
        var group = Assert.Single(Detect(Game(1, "a", "b", "c"), partial).Groups);
        Assert.Equal(new[] { "a", "b" }, group.Puuids);
    }

    [Fact]
    public void ConflictingTeamsAcrossSummariesNeverDependOnReadOrder()
    {
        var first = Game(1, "a", "b");
        var second = Game(2, "a", "b");
        var conflict = Game(2, "b");
        conflict.Participants![0].TeamId = 200;
        Assert.Empty(Detect(first, second, conflict).Groups);
        Assert.Empty(Detect(first, conflict, second).Groups);
    }

    [Fact]
    public async Task CrossRegionCollisionsDoNotCountButLegacySinglePlayerSummariesStillWork()
    {
        var source = SecondPhaseRegressionTests.Service<IMatchHistoryService>((_, args) =>
        {
            string owner = (string)args[0]!;
            MatchHistoryGame Row(int id, string platform) => new()
            {
                GameId = id, PlatformId = platform,
                ParticipantIdentities = [new() { Player = new() { Puuid = owner } }],
                Participants = [new() { teamId = 100, stats = new() { Win = id > 2, HasWinResult = true } }]
            };
            return Task.FromResult<MatchHistoryResponse?>(new()
            {
                Games = new()
                {
                    Games = [Row(1, owner == "a" ? "" : "HN1"), Row(2, owner == "a" ? "hn1" : "HN1"),
                        Row(3, owner == "a" ? "HN1" : "HN2"), Row(4, owner == "a" ? "HN1" : "HN2")]
                }
            });
        });
        var history = await new LegacyPremadeDetectionService(source).DetectAsync([new("a", "甲"), new("b", "乙")], []);
        var detail = Assert.Single(history.Groups).GetHistoryExplanation();
        Assert.Contains("全组同队 2 场 · 0 胜 2 负", detail);
        Assert.Contains("对局编号 2 · 1", detail);
    }

    [Fact]
    public async Task HistoricalEvidenceReusesSummariesAndDoesNotInventWinsOrLosses()
    {
        var timestamp = new DateTimeOffset(2026, 8, 24, 8, 30, 0, TimeSpan.Zero);
        int requests = 0;
        var source = SecondPhaseRegressionTests.Service<IMatchHistoryService>((method, args) =>
        {
            Assert.Equal(nameof(IMatchHistoryService.GetPageAsync), method.Name);
            Interlocked.Increment(ref requests);
            var player = (string)args[0]!;
            int slot = player == "a" ? 1 : 2;
            MatchHistoryGame Row(int id, bool? win, int team = 100) => new()
            {
                GameId = id, GameCreation = timestamp.AddHours(id - 404).ToUnixTimeMilliseconds(),
                ParticipantIdentities = [new() { ParticipantId = slot, Player = new() { Puuid = player } }],
                Participants = [new()
                {
                    participantId = slot, teamId = team,
                    stats = new() { Win = win ?? false, HasWinResult = win.HasValue }
                }]
            };
            return Task.FromResult<MatchHistoryResponse?>(new()
            {
                Games = new()
                {
                    Games = [Row(401, true), Row(402, false), Row(403, null), Row(404, slot == 1),
                        Row(405, true, slot == 1 ? 100 : 200)]
                }
            });
        });
        var history = await new LegacyPremadeDetectionService(source).DetectAsync([new("a", "甲"), new("b", "乙")], []);
        var group = Assert.Single(CurrentPartyDetector.Detect([], []).WithHistoryFallback(history).Groups.Groups);
        string detail = group.GetHistoryExplanation();
        Assert.Contains("全组同队 4 场 · 1 胜 1 负 · 2 场胜负未知", detail);
        Assert.Contains(timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), detail);
        Assert.Contains("对局编号 404 · 403 · 402", detail);
        Assert.Contains("4 games · 1W 1L · 2 unknown", group.GetHistoryExplanation(english: true));
        Assert.Empty((group with { IsInferred = false }).GetHistoryExplanation());
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData(1700, "")]
    [InlineData(1820, "")]
    [InlineData(0, "cherry")]
    public void SquadModesCannotEstablishAHistoricalPartyUsingTeamId(int queueId, string mode)
    {
        var arena = Game(2, "a", "b");
        arena.QueueId = queueId;
        arena.GameMode = mode;
        Assert.Empty(Detect(Game(1, "a", "b"), arena).Groups);
    }

    private static PremadeDetector.PremadeResult Detect(params GameHeadModel.GameInfo[] games) =>
        PremadeDetector.DetectCore([("a", "甲"), ("b", "乙"), ("c", "丙")], [],
            [("a", new GameHeadModel.MatchHistoryResponse { Games = new GameHeadModel.GamesContainer { Games = games.ToList() } })]);

    private static GameHeadModel.GameInfo Game(long id, params string[] players) => new()
    {
        GameId = id,
        Participants = players.Select((_, index) => new GameHeadModel.Participant { ParticipantId = index + 1, TeamId = 100 }).ToList(),
        ParticipantIdentities = players.Select((puuid, index) => new GameHeadModel.ParticipantIdentity
        {
            ParticipantId = index + 1,
            Player = new GameHeadModel.PlayerInfo { Puuid = puuid }
        }).ToList()
    };
}
