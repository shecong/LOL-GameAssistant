using LOL_GameAssistant.Domain.GameData;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class AugmentNameMatcherTests
{
    [Theory]
    [InlineData(1322, "罪恶快感", 1)]
    [InlineData(2111, "邦！", 1)]
    [InlineData(3004, "罪恶快感！", 1)]
    [InlineData(3016, "伤不过三", 2)]
    [InlineData(3025, "音之屏障", 0)]
    [InlineData(3060, "单曲红人", 1)]
    [InlineData(3081, "命运之武器", 1)]
    [InlineData(3123, "珠光手镯", 1)]
    [InlineData(3150, "升级：\n风暴狂涌", 1)]
    [InlineData(3159, "登峰造极境", 2)]
    [InlineData(3163, "迷人蝴蝶", 1)]
    [InlineData(3170, "重型", 1)]
    [InlineData(3171, "力量", 1)]
    [InlineData(3172, "鞭挞", 1)]
    [InlineData(3173, "厄运", 1)]
    [InlineData(3262, "史莱姆时间", 0)]
    [InlineData(3263, "超坚定风采", 1)]
    [InlineData(3264, "秘术卫士", 0)]
    [InlineData(3265, "坚不可破", 0)]
    public void UpdatedMayhemTitles_MatchOfflineCatalogWithRarity(int id, string text, int rarity)
    {
        var catalog = LOL_GameAssistant.Infrastructure.GameData.AugmentCatalog.GetAll();
        var names = catalog.Where(item => item.Id >= 1000)
            .SelectMany(item => new[] { (item.Id, item.Name), (item.Id, item.EnglishName ?? "") });
        Assert.Equal(id, AugmentNameMatcher.MatchCard(text, names)?.Id);
        Assert.Equal(rarity, Assert.Single(catalog, item => item.Id == id).Rarity);
    }

    [Theory]
    [InlineData("残\n\n《LA\n\nPa\n")]
    [InlineData("邹 刍\n\nFU Lt\n\n小子\n")]
    public void CardTitle_RejectsObservedLatinNoise(string text)
    {
        var names = LOL_GameAssistant.Infrastructure.GameData.AugmentCatalog.GetAll()
            .Where(item => item.Id >= 1000)
            .SelectMany(item => new[] { (item.Id, item.Name), (item.Id, item.EnglishName ?? "") });
        Assert.Null(AugmentNameMatcher.MatchCard(text, names));
    }

    [Fact]
    public void MeaningfulPunctuationAndHistoricalQuestTitlesArePreserved()
    {
        (int Id, string Name)[] names = [(1322, "罪恶快感"), (3004, "罪恶快感！"), (2111, "邦！"), (1361, "Icathia's Fall")];
        Assert.Equal(1322, AugmentNameMatcher.MatchCard("罪恶快感", names)?.Id);
        Assert.Equal(3004, AugmentNameMatcher.MatchCard("罪恶快感!", names)?.Id);
        Assert.Equal(3004, AugmentNameMatcher.MatchCard("罪恶\n快感！", names)?.Id);
        Assert.Equal(2111, AugmentNameMatcher.MatchCard("邦！", names)?.Id);
        Assert.Null(AugmentNameMatcher.MatchCard("邦", names));
        Assert.Null(AugmentNameMatcher.MatchCard("罪恶快感\n罪恶快感！", names));
        Assert.Equal(1361, AugmentNameMatcher.MatchCard("Quest: Icathia's Fall", names)?.Id);
    }

    [Fact]
    public void ShortChineseTitle_AllowsInsertedCharacterButRejectsSubstitution()
    {
        (int Id, string Name)[] names = [(1001, "夺金"), (1002, "牙仙子")];
        Assert.Equal(1001, AugmentNameMatcher.MatchCard("夺人金", names)?.Id);
        Assert.Null(AugmentNameMatcher.MatchCard("牙先子", names));
        Assert.Null(AugmentNameMatcher.MatchCard("力量值", [(3171, "力量")]));
    }

    [Fact]
    public void EnglishTitle_RejectsShortSubstringButKeepsFullTitle()
    {
        (int Id, string Name)[] names = [(1001, "Slap Around"), (1002, "Witchful Thinking")];
        Assert.Null(AugmentNameMatcher.MatchCard("lap\nful", names));
        Assert.Equal(1001, AugmentNameMatcher.MatchCard("Slap\nAround", names)?.Id);
    }

    [Fact]
    public void MixedScriptFragmentsMustFormAnExactTitle()
    {
        (int Id, string Name)[] names = [(1001, "回力OK镖")];
        Assert.Equal(1001, AugmentNameMatcher.MatchCard("回力\nＯＫ\n镖", names)?.Id);
        Assert.Null(AugmentNameMatcher.MatchCard("回力\nＯＸ\n镖", names));
    }

    [Fact]
    public void CardTitle_DoesNotAcceptDescriptionsOrConflictingExactNames()
    {
        (int Id, string Name)[] names = [(3060, "单曲红人"), (3159, "登峰造极境")];
        Assert.Null(AugmentNameMatcher.MatchCard("获得单曲红人后提升伤害", names));
        Assert.Null(AugmentNameMatcher.MatchCard("单曲红人\n登峰造极境", names));
        Assert.Equal(3060, AugmentNameMatcher.MatchCard("单曲红人\n单曲红人\n[E]", names)?.Id);
    }

    [Fact]
    public void ExactCardTitleWinsOverNameContainedInTitle()
    {
        (int Id, string Name)[] names = [(1001, "巨人"), (1002, "巨人杀手")];

        Assert.Equal([1002], AugmentNameMatcher.Match("巨人杀手", names, limit: 1));
    }

    [Fact]
    public void CardTitle_PreservesSingleCharacterFragments()
    {
        (int Id, string Name)[] names = [(1001, "珠光护手")];
        Assert.Equal(1001, AugmentNameMatcher.MatchCard("珠\n光护\n手", names)?.Id);
    }

    [Fact]
    public void CardTitle_JoinsLongEnglishTitles()
    {
        (int Id, string Name)[] names = [(1001, "From Beginning to End")];
        Assert.Equal(1001, AugmentNameMatcher.MatchCard("From Beginning\nto End", names)?.Id);
    }

    [Fact]
    public void CardTitle_ToleratesOneWrongCharacterAcrossLines()
    {
        (int Id, string Name)[] names = [(1001, "珠光护手")];
        var match = AugmentNameMatcher.MatchCard("珠先\n护手", names);
        Assert.Equal(1001, match?.Id);
        Assert.Equal(0.75, match?.Score);
    }

    [Fact]
    public void CardTitle_RejectsEquallyPlausibleNames()
    {
        (int Id, string Name)[] names = [(1001, "珠光护手"), (1002, "珠光妙手")];
        Assert.Null(AugmentNameMatcher.MatchCard("珠光好手", names));
    }

    [Fact]
    public void CardTitle_PrefersExactNameOverSimilarName()
    {
        (int Id, string Name)[] names = [(1001, "珠光护手"), (1002, "珠光妙手")];
        Assert.Equal(1002, AugmentNameMatcher.MatchCard("珠光妙手", names)?.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n : \n")]
    [InlineData("123456789")]
    public void CardTitle_RejectsEmptyOrUnrelatedReadings(string text)
    {
        (int Id, string Name)[] names = [(1001, "珠光护手")];
        Assert.Null(AugmentNameMatcher.MatchCard(text, names));
    }
}
