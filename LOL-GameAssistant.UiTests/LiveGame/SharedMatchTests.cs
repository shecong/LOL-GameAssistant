using LOL_GameAssistant.Domain.Matches;
using LOL_GameAssistant.Infrastructure.Matches;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class SharedMatchTests
{
    private static MatchParticipant Player(int id, int champion, int team, bool won) => new()
    {
        participantId = id, championId = champion, teamId = team,
        stats = new() { kills = id, deaths = 2, assists = 7, Win = won }
    };

    private static MatchHistoryGame Game(long id, params MatchParticipant[] players) => new()
    {
        GameId = id, PlatformId = "TEST", QueueId = 420, GameMode = "CLASSIC",
        GameDuration = 1800, GameCreation = id * 1000, Participants = [.. players]
    };

    private static SharedMatch Compare(MatchHistoryGame mine, MatchHistoryGame theirs) =>
        Assert.Single(SharedMatch.Compare("self", "peer", new Dictionary<long, MatchHistoryGame> { [mine.GameId] = mine }, [theirs]));

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, false)]
    public void SingleParticipantSummariesBelongOnlyToTheirRespectiveOwners(int peerTeam, bool allies)
    {
        var meeting = Compare(Game(17, Player(3, 99, 100, true)), Game(17, Player(8, 22, peerTeam, allies)));
        Assert.Equal(new EncounterPlayer(99, 100, "3/2/7", true), meeting.Me);
        Assert.Equal(new EncounterPlayer(22, peerTeam, "8/2/7", allies), meeting.Peer);
        Assert.Equal(allies, meeting.Allies);

        var missing = Compare(Game(17), Game(17, Player(8, 22, peerTeam, allies)));
        Assert.Equal(new EncounterPlayer(0, 0, null, null), missing.Me);
        Assert.Null(missing.Allies);
    }

    [Fact]
    public void FullSummariesAndDetailsJoinByIdentityAndOnlySupplyMissingFields()
    {
        var full = Game(21, Player(8, 22, 200, false), Player(3, 99, 100, true));
        full.ParticipantIdentities =
        [
            new() { ParticipantId = 3, Player = new() { Puuid = "self" } },
            new() { ParticipantId = 8, Player = new() { Puuid = "peer" } }
        ];
        var expected = Compare(full, Game(21));
        Assert.Equal(new EncounterPlayer(99, 100, "3/2/7", true), expected.Me);
        Assert.Equal(new EncounterPlayer(22, 200, "8/2/7", false), expected.Peer);
        Assert.Equal(expected, Compare(Game(21), full));

        var detail = full.ToSummaryDetail();
        full.ParticipantIdentities.Clear();
        var partial = Compare(full, Game(21));
        Assert.Null(partial.Me.Kda);
        Assert.Null(partial.Peer.Kda);
        Assert.Equal(expected, partial.TryFillDetail(detail, "self", "peer"));
        var known = Compare(Game(21, Player(3, 54, 100, true)), Game(21));
        Assert.Equal(54, known.TryFillDetail(detail, "self", "peer")!.Me.Champion);
        detail.PlatformId = "OTHER";
        Assert.Null(partial.TryFillDetail(detail, "self", "peer"));
        detail.PlatformId = "TEST";
        detail.GameId++;
        Assert.Null(partial.TryFillDetail(detail, "self", "peer"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AmbiguousIdentitySlotsDoNotAssignTheSameStatsToBothPlayers(int slot)
    {
        var damaged = Game(22, Player(slot, 22, 100, true), Player(3, 99, 200, false));
        damaged.ParticipantIdentities =
        [
            new() { ParticipantId = slot, Player = new() { Puuid = "self" } },
            new() { ParticipantId = slot, Player = new() { Puuid = "peer" } }
        ];
        var match = Compare(damaged, Game(22));
        Assert.Null(match.Allies);
        Assert.Null(match.Me.Kda);
        Assert.Null(match.Peer.Kda);
        Assert.Null(match.TryFillDetail(damaged.ToSummaryDetail(), "self", "peer"));
    }

    [Theory]
    [InlineData(1700, "CHERRY", 100)]
    [InlineData(1710, "", 200)]
    [InlineData(1810, "", 100)]
    [InlineData(1820, "", 200)]
    [InlineData(1830, "", 100)]
    [InlineData(1840, "", 200)]
    [InlineData(0, "cherry", 100)]
    [InlineData(420, "CLASSIC", 0)]
    [InlineData(420, "CLASSIC", 300)]
    public void UnconfirmedTeamsAndMissingStatsAreNotInferredFromTheOutcome(int queue, string mode, int team)
    {
        var missing = Player(3, 99, 100, false);
        missing.stats!.HasKdaResult = false;
        missing.stats!.HasWinResult = false;
        var opponent = Player(8, 22, team, false);
        opponent.stats!.deaths = -1;
        var summary = Game(21, opponent);
        summary.QueueId = queue;
        summary.GameMode = mode;
        var meeting = Compare(Game(21, missing), summary);
        Assert.Null(meeting.Allies);
        Assert.Null(meeting.Me.Kda);
        Assert.Null(meeting.Me.Won);
        Assert.Null(meeting.Peer.Kda);
        Assert.False(meeting.Peer.Won);
    }

    [Fact]
    public void OnlyUniqueCommonGamesOnCompatiblePlatformsAppearNewestFirst()
    {
        var own = new[] { Game(1), Game(2), Game(3) }.ToDictionary(g => g.GameId);
        var conflict = Game(2);
        conflict.PlatformId = "OTHER";
        var newest = Game(3);
        newest.PlatformId = "test";
        MatchHistoryGame[] theirs = [Game(1), conflict, newest, Game(4), newest];
        var matches = SharedMatch.Compare("self", "peer", own, theirs);
        Assert.Equal(new long[] { 3, 1 }, matches.Select(g => g.GameId));
        Assert.Empty(SharedMatch.Compare("self", "self", own, theirs));
        Assert.Empty(SharedMatch.Compare(null, "peer", own, theirs));
        Assert.Empty(SharedMatch.Compare("self", "", own, theirs));
    }

    private static SharedMatch Record(long id, int age) =>
        Compare(Game(id, Player(3, 99, 100, true)), Game(id, Player(8, 22, 200, false))) with
        { Created = DateTimeOffset.UtcNow.AddDays(-age).ToUnixTimeMilliseconds() };

    [Fact]
    public void SparseRefreshKeepsVerifiedFieldsOnlyForTheSamePlatformAndMatch()
    {
        var known = Record(10, 1);
        var partial = known with { Me = new(0, 0, null, null), Peer = known.Peer with { Team = 0 } };
        Assert.Equal(known, partial.Fill(known));
        Assert.Equal(known, Assert.Single(SharedMatch.Merge([partial], [known])));
        Assert.Equal(partial, partial.Fill(known with { GameId = 11 }));
        Assert.Equal(partial, partial.Fill(known with { Platform = "OTHER" }));
        Assert.Equal(partial, Assert.Single(SharedMatch.Merge([partial], [known with { Platform = "OTHER" }])));
    }

    [Fact]
    public async Task NotesCanBeSavedAndClearedWithoutOptingInToMatchStorage()
    {
        var directory = Directory.CreateTempSubdirectory("lga-notes-");
        try
        {
            LocalEncounterArchive Open() => new("self", "peer", directory.FullName);
            var match = Record(7, 1);
            Assert.Empty((await Open().UpdateAsync([match])).Games);
            Assert.Empty(directory.GetFiles());
            await Open().UpdateAsync([match], note: "  曾经同队  ");
            var reloaded = await Open().UpdateAsync([match]);
            Assert.Equal("曾经同队", reloaded.Note);
            Assert.Equal(0, reloaded.Days);
            Assert.Empty(reloaded.Games);
            await Open().UpdateAsync([], note: "");
            Assert.Empty((await Open().UpdateAsync([match])).Note);
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    [InlineData(365)]
    public async Task RetentionPrunesExpiredGamesAndKeepsAccountsAndPeersIsolated(int days)
    {
        var directory = Directory.CreateTempSubdirectory("lga-archive-");
        try
        {
            LocalEncounterArchive Open(string self = "self", string peer = "peer") => new(self, peer, directory.FullName);
            var older = Record(17, days - 1);
            var latest = Record(18, 1);
            await Open().UpdateAsync([older, older, Record(16, days + 1)], days, "备注");
            var refreshed = await Open().UpdateAsync([latest, older]);
            Assert.Equal(days, refreshed.Days);
            Assert.Equal(new[] { latest, older }, refreshed.Games);
            Assert.Equal("备注", refreshed.Note);
            Assert.Empty((await Open(self: "other").UpdateAsync([latest])).Games);
            Assert.Empty((await Open(peer: "other").UpdateAsync([])).Note);
            Assert.Empty((await Open("peer", "self").UpdateAsync([])).Games);
            Assert.Single(directory.GetFiles());
            if (days > 30)
                Assert.Equal(latest, Assert.Single((await Open().UpdateAsync([], days: 30)).Games));
            var stopped = await Open().UpdateAsync([latest], days: 0);
            Assert.Empty(stopped.Games);
            Assert.Equal("备注", stopped.Note);
            Assert.Empty((await Open().UpdateAsync([latest])).Games);
            await Open().UpdateAsync([], days: 0, note: "");
            Assert.Empty((await Open().UpdateAsync([latest])).Games);
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }
}
