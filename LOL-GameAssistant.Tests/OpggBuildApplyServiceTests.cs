using LOL_GameAssistant.Application.Builds;
using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Application.LeagueClient;
using LOL_GameAssistant.Domain.Builds;
using LOL_GameAssistant.Domain.GameData;
using LOL_GameAssistant.Infrastructure.LeagueClient;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class OpggBuildApplyServiceTests
{
    [Fact]
    public async Task RuneOnlyApplicationPreservesItemsAndDoesNotDependOnItemWriteAvailability()
    {
        var lcu = new FakeLcuRequestSender(2, 0) { FailItemWrite = true };
        lcu.ItemSets["itemSets"] = JArray.Parse("""[{"uid":"manual","title":"自己的出装"}]""");
        var originalItems = lcu.ItemSets.DeepClone();
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption(),
            applySummonerSpells: false, applyItemSet: false);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(CreateOption().RunePerkIds, Assert.Single(lcu.RunePages)["selectedPerkIds"]!.Values<int>());
        Assert.True(JToken.DeepEquals(originalItems, lcu.ItemSets));
        Assert.DoesNotContain(lcu.PutEndpoints, endpoint => endpoint.Contains("item-sets"));
        Assert.Empty(lcu.PatchEndpoints);
    }

    [Fact]
    public async Task RepeatedBuildsAcrossChampionsReplaceOneManagedSetAndKeepManualConfigurations()
    {
        var manualPage = new JObject { ["id"] = 11, ["name"] = "自己保存的符文", ["current"] = true };
        var manualSet = JObject.Parse("""{"uid":"manual","title":"自己的出装","associatedChampions":[1],"blocks":[],"extra":"keep"}""");
        var lcu = new FakeLcuRequestSender(10, 3, manualPage,
            new JObject { ["id"] = 22, ["name"] = "LOL助手 OP.GG · 旧方案" },
            new JObject { ["id"] = 33, ["name"] = "LOL助手 个人 · 旧方案" });
        lcu.ItemSets["itemSets"] = new JArray(manualSet.DeepClone(),
            JObject.Parse("""{"uid":"old-opgg","title":"LOL助手 OP.GG · 旧英雄","associatedChampions":[2]}"""),
            JObject.Parse("""{"uid":"old-personal","title":"LOL助手 个人 · 旧个人方案","associatedChampions":[1]}"""));
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        Assert.True((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
        var items = (JArray)lcu.ItemSets["itemSets"]!;
        Assert.Equal(2, items.Count);
        Assert.True(JToken.DeepEquals(manualSet, items[0]));
        string uid = items[1].Value<string>("uid")!;
        Assert.Equal("old-personal", uid);
        Assert.Equal(new[] { "/lol-perks/v1/pages/33" }, lcu.DeleteEndpoints);
        Assert.Equal(2, lcu.RunePages.Count);
        for (int championId = 2; championId <= 4; championId++)
        {
            Assert.True((await service.ApplyBuildAsync(championId, "MID", CreateOption())).Succeeded);
            items = (JArray)lcu.ItemSets["itemSets"]!;
            Assert.Equal(2, items.Count);
            Assert.Equal(uid, items[1].Value<string>("uid"));
            Assert.Equal(new[] { championId }, items[1]["associatedChampions"]!.Values<int>());
            Assert.True(JToken.DeepEquals(manualSet, items[0]));
            Assert.Equal(2, lcu.RunePages.Count);
        }
        Assert.Equal("自己保存的符文", lcu.RunePages.Single(p => p.Value<long>("id") == 11).Value<string>("name"));
    }

    [Fact]
    public async Task PersonalAndRecommendedBuildsShareTheSameManagedItemSlot()
    {
        var lcu = new FakeLcuRequestSender(10, 0);
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        Assert.True((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
        string uid = lcu.ItemSets["itemSets"]![0]!.Value<string>("uid")!;
        var preset = new LOL_GameAssistant.Domain.Builds.PersonalRunePreset
        {
            Name = "我的另一套方案",
            ChampionId = 2,
            PrimaryStyleId = 8000,
            SubStyleId = 8200,
            RunePerkIds = CreateOption().RunePerkIds.ToList(),
            SummonerSpellIds = [4, 14],
            ItemBlocks = [new("核心", [3006, 3031, 3094])]
        };
        Assert.True((await service.ApplyPersonalRunePresetAsync(preset)).Succeeded);
        var item = Assert.Single((JArray)lcu.ItemSets["itemSets"]!);
        Assert.Equal(uid, item.Value<string>("uid"));
        Assert.Equal("LOL助手 个人 · 我的另一套方案", item.Value<string>("title"));
        Assert.True((await service.ApplyBuildAsync(3, "TOP", CreateOption())).Succeeded);
        Assert.Equal(uid, Assert.Single((JArray)lcu.ItemSets["itemSets"]!).Value<string>("uid"));
        Assert.Single(lcu.RunePages);
    }

    [Fact]
    public async Task EquipmentWritesRemoveStaleGameExportsAndKeepOneCopyPerMap()
    {
        string install = Path.Combine(Path.GetTempPath(), "lol-item-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            string gameDirectory = Path.Combine(install, "Game");
            Directory.CreateDirectory(Path.Combine(gameDirectory, "DATA"));
            File.WriteAllText(Path.Combine(gameDirectory, "League of Legends.exe"), "");
            string config = Path.Combine(gameDirectory, "Config");
            string recommendations = Path.Combine(config, "Champions", "Annie", "Recommended");
            string oldHero = Path.Combine(config, "Champions", "Olaf", "Recommended");
            string global = Path.Combine(config, "Global", "Recommended");
            foreach (string directory in new[] { recommendations, oldHero, global }) Directory.CreateDirectory(directory);

            var lcu = new FakeLcuRequestSender(10, 0) { InstallDirectory = Path.Combine(install, "LeagueClient") };
            var cache = new GameItemSetCache(lcu, () => throw new InvalidOperationException("Use the connected client's install"));
            var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog(), null, cache);
            Assert.True((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
            var current = (JObject)Assert.Single((JArray)lcu.ItemSets["itemSets"]!);

            void Export(string directory, int number, string map, Action<JObject>? edit = null)
            {
                var copy = (JObject)current.DeepClone();
                copy["map"] = map;
                copy["sortrank"] = 9999;
                edit?.Invoke(copy);
                File.WriteAllText(Path.Combine(directory, $"RIOT_ItemSet_{number}.json"), copy.ToString(Formatting.None));
            }

            Export(recommendations, 1, "SR", copy => copy["blocks"] = new JArray());
            Export(recommendations, 2, "SR");
            Export(recommendations, 3, "SR");
            Export(recommendations, 4, "HA");
            Export(recommendations, 5, "HA");
            Export(recommendations, 6, "SR", copy => copy["title"] = "我的自定义出装");
            Export(recommendations, 7, "SR", copy => copy["type"] = "riot");
            Export(oldHero, 1, "SR", copy => copy["associatedChampions"] = new JArray(2));
            Export(global, 1, "SR", copy => copy["title"] = "LOL助手 个人 · 旧出装");
            string unmanagedFile = Path.Combine(recommendations, "imported.json");
            File.WriteAllText(unmanagedFile, current.ToString(Formatting.None));

            lcu.FailItemWrite = true;
            Assert.False((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
            Assert.True(File.Exists(Path.Combine(recommendations, "RIOT_ItemSet_1.json")));
            Assert.Single(Directory.GetFiles(oldHero));
            lcu.FailItemWrite = false;

            var result = await service.ApplyBuildAsync(1, "TOP", CreateOption());
            Assert.True(result.Succeeded, result.Message);
            Assert.Contains("已清理 5 份", result.Message);
            Assert.Empty(Directory.GetFiles(oldHero));
            Assert.Empty(Directory.GetFiles(global));
            Assert.True(File.Exists(unmanagedFile));
            var entries = Directory.GetFiles(recommendations, "RIOT_ItemSet_*.json")
                .Select(path => JObject.Parse(File.ReadAllText(path))).ToArray();
            Assert.Equal(4, entries.Length);
            Assert.Equal(new[] { "HA", "SR" }, entries.Where(entry => GameItemSetCache.IsManaged(entry) &&
                entry.Value<string>("type") == "custom").Select(entry => entry.Value<string>("map")).Order());

            var preset = new PersonalRunePreset
            {
                Name = "个人出装",
                ChampionId = 2,
                PrimaryStyleId = 8000,
                SubStyleId = 8200,
                RunePerkIds = CreateOption().RunePerkIds.ToList(),
                SummonerSpellIds = [4, 14],
                ItemBlocks = [new("核心", [3006])]
            };
            var personal = await service.ApplyPersonalRunePresetAsync(preset);
            Assert.True(personal.Succeeded, personal.Message);
            Assert.Contains("已清理 2 份", personal.Message);
            Assert.Equal(new[] { "RIOT_ItemSet_6.json", "RIOT_ItemSet_7.json", "imported.json" },
                Directory.GetFiles(recommendations).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(install)) Directory.Delete(install, recursive: true);
        }
    }

    [Fact]
    public async Task CurrentManagedPageIsReusedAndOldPagesAreOnlyCleanedAfterSuccessfulSwitch()
    {
        var lcu = new FakeLcuRequestSender(10, 3,
            new JObject { ["id"] = 11, ["name"] = "LOL助手 OP.GG · 非当前旧页" },
            new JObject { ["id"] = 22, ["name"] = "LOL助手 个人 · 当前页", ["current"] = true },
            new JObject { ["id"] = 33, ["name"] = "LOL助手 OP.GG · 临时页", ["isTemporary"] = true });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        lcu.FailNextCurrentSwitch = true;
        Assert.False((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
        Assert.Empty(lcu.DeleteEndpoints);
        Assert.Equal(3, lcu.RunePages.Count);
        Assert.True((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
        Assert.Equal(new[] { "/lol-perks/v1/pages/11" }, lcu.DeleteEndpoints);
        Assert.Contains(lcu.RunePages, p => p.Value<long>("id") == 22 && p.Value<bool>("current"));
        Assert.Contains(lcu.RunePages, p => p.Value<long>("id") == 33);
    }

    [Fact]
    public async Task FailedCleanupKeepsAppliedRunesAndReportsThatOldPagesNeedRetry()
    {
        var lcu = new FakeLcuRequestSender(10, 2,
            new JObject { ["id"] = 11, ["name"] = "LOL助手 OP.GG · 旧页" },
            new JObject { ["id"] = 22, ["name"] = "LOL助手 OP.GG · 当前页", ["current"] = true })
        { FailRuneDeletion = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption());
        Assert.True(result.Succeeded);
        Assert.Contains("未清理成功", result.Message);
        Assert.Equal(2, lcu.RunePages.Count);
        Assert.True(lcu.RunePages.Single(p => p.Value<long>("id") == 22)["selectedPerkIds"]!.Values<int>().SequenceEqual(CreateOption().RunePerkIds));
        lcu.FailRuneDeletion = false;
        Assert.True((await service.ApplyBuildAsync(1, "TOP", CreateOption())).Succeeded);
        Assert.Equal(22, Assert.Single(lcu.RunePages).Value<long>("id"));
    }

    [Fact]
    public async Task RejectedItemWriteLeavesOldSetsIntact()
    {
        var lcu = new FakeLcuRequestSender(10, 0) { FailItemWrite = true };
        lcu.ItemSets["itemSets"] = JArray.Parse("""[{"uid":"old","title":"LOL助手 OP.GG · 旧方案"},{"uid":"manual","title":"手动方案"}]""");
        var before = lcu.ItemSets.DeepClone();
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption());
        Assert.False(result.Succeeded);
        Assert.True(JToken.DeepEquals(before, lcu.ItemSets));
    }

    [Fact]
    public void RecommendationsUseDistinctRuneAndEquipmentVariants()
    {
        var data = JObject.Parse("""
            {"runes":[
                {"primary_page_id":8000,"secondary_page_id":8200,"primary_rune_ids":[8005,9111,9104,8014],"secondary_rune_ids":[8234,8236],"play":100},
                {"primary_page_id":8100,"secondary_page_id":8200,"primary_rune_ids":[8112,8126,8138,8135],"secondary_rune_ids":[8234,8236],"play":80}],
             "core_items":[{"ids":[1,2,3],"play":100,"win":50},{"ids":[1,2,3],"play":90},{"ids":[4,5,6],"play":80,"win":42}]}
            """);
        var options = OpggBuildApplyService.ParseBuildPayload(data, "ranked").Options;
        Assert.Equal(4, options.Count);
        Assert.Equal(2, options.Take(3).Select(option => option.PrimaryStyleId).Distinct().Count());
        Assert.Equal(2, options.Take(3).Select(option => string.Join(',', option.CoreItemIds)).Distinct().Count());
        Assert.Equal(options.Count, options.Select(option => string.Join(',', option.RunePerkIds) + ":" + string.Join(',', option.CoreItemIds)).Distinct().Count());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task AppliedRuneHistoryReflectsActualRuneWrite(bool rejectRune, int expectedRecords)
    {
        var lcu = new FakeLcuRequestSender(10, 0) { RejectRuneCreation = rejectRune };
        var records = new List<LOL_GameAssistant.Domain.Builds.PersonalRunePreset>();
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog(), records.Add);
        await service.ApplyBuildAsync(1, "TOP", CreateOption());
        Assert.Equal(expectedRecords, records.Count);
        if (records.Count > 0)
        {
            Assert.True(records[0].IsValid);
            Assert.False(records[0].AutoApply);
            Assert.NotNull(records[0].LastAppliedAt);
        }
    }

    [Fact]
    public async Task ExistingClientRunePagesCanBeViewedWithoutChampionSelection()
    {
        var lcu = new FakeLcuRequestSender(10, 1, JObject.Parse("""
            {"id":42,"name":"我之前应用的符文","primaryStyleId":8000,"subStyleId":8200,"selectedPerkIds":[8005,9111,9104,8014,8234,8236]}
            """));
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var pages = await service.GetLocalRunePagesAsync();
        Assert.Single(pages);
        Assert.Equal("我之前应用的符文", pages[0].Name);
        Assert.Equal(6, pages[0].RunePerkIds.Count);
        Assert.Empty(lcu.DeleteEndpoints);
        Assert.Empty(lcu.PutEndpoints);
    }

    [Fact]
    public async Task PreconfigurationWritesRunesAndItemsWithoutPatchingSummonerSpells()
    {
        var lcu = new FakeLcuRequestSender(2, 0);
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP",
            CreateOption() with { SummonerSpellIds = [4, 14] }, applySummonerSpells: false);

        Assert.True(result.Succeeded);
        Assert.Single(lcu.RunePages);
        Assert.Contains("/lol-item-sets/v1/item-sets/1/sets", lcu.PutEndpoints);
        Assert.Empty(lcu.PatchEndpoints);
        Assert.Contains("召唤师技能需在选人时应用", result.Message);
    }

    [Fact]
    public async Task MayhemBuilds_ResolveLatestVersionAndReadStructuredBuildsWithAugments()
    {
        const string detail = """
        {
          "champion":{"id":60,"stats":{"sampleCount":1000}},
          "summoners":[{"spells":[{"id":4},{"id":14}],"sampleCount":50},
                       {"spells":[{"id":4},{"id":32}],"sampleCount":720}],
          "augments":{"all":[{"id":1920,"sampleCount":250,"winRate":0.6},
                             {"id":1920,"sampleCount":101,"winRate":0.1},
                             {"id":1963,"sampleCount":99,"winRate":0.8},
                             {"id":1,"sampleCount":555,"winRate":0.8},
                             {"id":1765,"sampleCount":500,"winRate":55.0}]},
          "builds":{"filtered":{"archetypes":[{"profiles":[
            {"sampleCount":200,"winRate":0.555,"pickRate":0.8,
             "itemSet":[{"id":3111},{"id":3084},{"id":3065}],
             "routes":[{"sampleCount":190,"purchaseOrder":[{"id":3001},{"id":3111},{"id":3065}]},
                       {"sampleCount":140,"purchaseOrder":[{"id":3084},{"id":3111},{"id":3065}],
                        "starters":[{"sampleCount":99,"items":[{"id":1054},{"id":1054}]}],
                        "boots":[{"sampleCount":80,"item":{"id":0}},{"sampleCount":30,"item":{"id":3009}}],
                        "laterItems":[{"sampleCount":62,"item":{"id":3001}},{"sampleCount":40,"item":{"id":3065}}]}]},
            {"sampleCount":250,"winRate":0.6,"itemSet":[{"id":3001},{"id":3001},{"id":3065}]}
          ]}]}}
        }
        """;
        using var handler = new MayhemHttpHandler(detail);
        using var http = new HttpClient(handler);
        var lcu = new FakeLcuRequestSender(0, null);
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog(), null, null, http);

        var choices = await service.GetBuildChoicesAsync(60, null, new OpggBuildRequest("KIWI"));

        Assert.True(choices.Succeeded, choices.Message);
        Assert.Equal("16.23", choices.DataVersion);
        Assert.Equal(["https://data.aramkit.com/data/versions.json",
            "https://data.aramkit.com/data/16.23-fixture/stats/all/champion-details/60.json"], handler.Requests);
        var build = Assert.Single(choices.Options);
        Assert.Equal([3084, 3111, 3065], build.CoreItemIds);
        Assert.Equal([1054, 1054], build.StarterItemIds);
        Assert.Equal([3009, 3001], build.SituationalItemIds);
        Assert.Equal([4, 32], build.SummonerSpellIds);
        Assert.Empty(build.RunePerkIds);
        Assert.Equal(200, build.Matches);
        Assert.Equal(55.5, build.WinRate, 8);
        Assert.Equal(20d, build.PickRate);
        Assert.Equal(new OpggAugmentRecommendation(1920, -1, 250, 150), Assert.Single(choices.Augments!));
        Assert.Empty(lcu.PutEndpoints);
        Assert.Empty(lcu.PatchEndpoints);
    }

    [Fact]
    public async Task MayhemBuilds_KeepsAugmentsWhenNoBuildsAreAvailable()
    {
        using var handler = new MayhemHttpHandler("""
            {"champion":{"id":60},"augments":{"all":[{"id":1920,"sampleCount":100,"winRate":0.5}]}}
            """);
        using var http = new HttpClient(handler);
        var service = new OpggBuildApplyService(new FakeLcuRequestSender(0, null), new FakeChampionCatalog(), null, null, http);
        var choices = await service.GetBuildChoicesAsync(60, null, new OpggBuildRequest("ARAM", QueueId: 2400));
        Assert.True(choices.Succeeded, choices.Message);
        Assert.Empty(choices.Options);
        Assert.Equal(1920, Assert.Single(choices.Augments!).Id);
    }

    [Theory]
    [InlineData("//example.test/other", 60, 1)]
    [InlineData("data/16.23-fixture", 17, 2)]
    public async Task MayhemBuilds_RejectsForeignDataPathsAndWrongChampion(string path, int returnedId, int requests)
    {
        string detail = new JObject { ["champion"] = new JObject { ["id"] = returnedId } }.ToString(Formatting.None);
        using var handler = new MayhemHttpHandler(detail, path);
        using var http = new HttpClient(handler);
        var service = new OpggBuildApplyService(new FakeLcuRequestSender(0, null), new FakeChampionCatalog(), null, null, http);

        var choices = await service.GetBuildChoicesAsync(60, null, new OpggBuildRequest("KIWI"));

        Assert.False(choices.Succeeded);
        Assert.Empty(choices.Options);
        Assert.Contains("ARAMKit", choices.Message);
        Assert.Equal(requests, handler.Requests.Count);
    }

    private sealed class MayhemHttpHandler(string detail, string path = "data/16.23-fixture") : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var uri = request.RequestUri!;
            Requests.Add(uri.AbsoluteUri);
            string json = uri.AbsolutePath == "/data/versions.json" ? $$"""
                {"latest":"16.23","versions":[{"version":"16.22","dataPath":"data/stale"},{"version":"16.23","dataPath":"{{path}}"}]}
                """ : detail;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    /// <summary>
    /// 额度已满且没有助手创建的页面时，用户页和选人阶段的临时页都不能改写。
    /// </summary>
    [Fact]
    public async Task ApplyBuild_WhenCustomRunePagesAreFull_LeavesUserPagesUnchanged()
    {
        var lcu = new FakeLcuRequestSender(
            ownedPageCount: 2,
            customPageCount: 2,
            new JObject { ["id"] = 11, ["name"] = "101资料站-菲兹", ["current"] = false, ["isTemporary"] = false },
            new JObject { ["id"] = 22, ["name"] = "101资料站-提莫", ["current"] = false, ["isTemporary"] = false },
            new JObject { ["id"] = 33, ["name"] = "诺克萨斯之手 - 征服者", ["current"] = true, ["isTemporary"] = true, ["isEditable"] = true });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(1, "TOP", CreateOption());

        Assert.False(result.Succeeded);
        Assert.Contains("客户端拒绝创建符文页", result.Message);
        Assert.Empty(lcu.DeleteEndpoints);
        Assert.DoesNotContain("/lol-perks/v1/pages/33", lcu.PutEndpoints);
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 11 && page.Value<string>("name") == "101资料站-菲兹");
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 22 && page.Value<string>("name") == "101资料站-提莫");
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 33 && page.Value<string>("name") == "诺克萨斯之手 - 征服者");
    }

    [Fact]
    public async Task ApplyBuild_WhenFullAndReplacementAuthorized_ReplacesOnlyCurrentEditablePage()
    {
        var lcu = new FakeLcuRequestSender(2, 2,
            new JObject { ["id"] = 11, ["name"] = "保留页", ["current"] = false, ["isEditable"] = true },
            new JObject { ["id"] = 22, ["name"] = "原当前页", ["current"] = true, ["isEditable"] = true });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption(), allowReplaceCurrentRunePage: true);

        Assert.True(result.Succeeded);
        Assert.Contains(lcu.RunePages, page => page.Value<long>("id") == 11 && page.Value<string>("name") == "保留页");
        Assert.Contains(lcu.RunePages, page => page.Value<long>("id") == 22 && page.Value<bool>("current") &&
            page["selectedPerkIds"]!.Values<int>().SequenceEqual(CreateOption().RunePerkIds));
        Assert.Contains("/lol-item-sets/v1/item-sets/1/sets", lcu.PutEndpoints);
        Assert.Empty(lcu.DeleteEndpoints);
    }

    [Fact]
    public async Task PersonalPresetCanReplaceCurrentPageWhenAutomaticReplacementIsEnabled()
    {
        var lcu = new FakeLcuRequestSender(1, 1,
            new JObject { ["id"] = 22, ["name"] = "原当前页", ["current"] = true, ["isEditable"] = true });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var preset = new LOL_GameAssistant.Domain.Builds.PersonalRunePreset
        {
            Name = "个人方案",
            ChampionId = 1,
            PrimaryStyleId = 8000,
            SubStyleId = 8200,
            RunePerkIds = CreateOption().RunePerkIds.ToList(),
            SummonerSpellIds = [4, 14],
            ItemBlocks = [new("核心", [3006, 3031, 3094])]
        };
        var result = await service.ApplyPersonalRunePresetAsync(preset, allowReplaceCurrentRunePage: true);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(preset.RunePerkIds, Assert.Single(lcu.RunePages)["selectedPerkIds"]!.Values<int>());
        Assert.Contains("/lol-item-sets/v1/item-sets/1/sets", lcu.PutEndpoints);
    }

    [Fact]
    public async Task ApplyBuild_WhenAuthorizedReplacementSwitchFails_RestoresOriginalRunes()
    {
        var original = new JObject
        {
            ["id"] = 22,
            ["name"] = "原当前页",
            ["current"] = true,
            ["isEditable"] = true,
            ["primaryStyleId"] = 8100,
            ["subStyleId"] = 8000,
            ["order"] = 0,
            ["selectedPerkIds"] = new JArray(8112, 8139, 8120, 8105, 9111, 9104)
        };
        var lcu = new FakeLcuRequestSender(1, 1, original) { FailNextCurrentSwitch = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption(), allowReplaceCurrentRunePage: true);

        Assert.False(result.Succeeded);
        Assert.True(JToken.DeepEquals(original, Assert.Single(lcu.RunePages)));
        Assert.Contains("/lol-item-sets/v1/item-sets/1/sets", lcu.PutEndpoints);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ApplyBuild_WhenCurrentPageCannotBeReplaced_LeavesItUnchanged(bool editable, bool temporary)
    {
        var original = new JObject
        {
            ["id"] = 22,
            ["name"] = "原当前页",
            ["current"] = true,
            ["isEditable"] = editable,
            ["isTemporary"] = temporary
        };
        var lcu = new FakeLcuRequestSender(1, 1, original) { RejectRuneCreation = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption(), allowReplaceCurrentRunePage: true);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(lcu.PutEndpoints, endpoint => endpoint.StartsWith("/lol-perks/", StringComparison.Ordinal));
        Assert.True(JToken.DeepEquals(original, Assert.Single(lcu.RunePages)));
    }

    [Fact]
    public async Task ApplyBuild_WhenManagedPageExists_ReplacesOnlyManagedPage()
    {
        var lcu = new FakeLcuRequestSender(2, 2,
            new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true },
            new JObject { ["id"] = 22, ["name"] = "LOL助手 OP.GG · 旧方案", ["current"] = false });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(1, "TOP", CreateOption());

        Assert.True(result.Succeeded);
        Assert.Contains("已替换助手创建的旧页", result.Message);
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 11 && page.Value<string>("name") == "用户符文页");
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 22 && page.Value<string>("name") == "LOL助手 OP.GG · 测试英雄 上路 · 方案 1");
        Assert.Empty(lcu.DeleteEndpoints);
    }

    [Fact]
    public async Task ApplyBuild_WhenCurrentSwitchFails_RestoresManagedPage()
    {
        var lcu = new FakeLcuRequestSender(2, 2,
            new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true },
            new JObject { ["id"] = 22, ["name"] = "LOL助手 OP.GG · 旧方案", ["current"] = false })
        { FailNextCurrentSwitch = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(1, "TOP", CreateOption());

        Assert.False(result.Succeeded);
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 22 && page.Value<string>("name") == "LOL助手 OP.GG · 旧方案");
        Assert.Contains("/lol-perks/v1/pages/22", lcu.PutEndpoints);
    }

    [Fact]
    public async Task ApplyBuild_WhenCustomRunePagesHaveRoom_CreatesManagedPage()
    {
        var lcu = new FakeLcuRequestSender(
            ownedPageCount: 2,
            customPageCount: 1,
            new JObject { ["id"] = 11, ["name"] = "保留的自定义页", ["current"] = true, ["isTemporary"] = false });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(1, "TOP", CreateOption());

        Assert.True(result.Succeeded);
        Assert.Contains("符文页已设为当前", result.Message);
        Assert.Empty(lcu.DeleteEndpoints);
        Assert.Contains(lcu.RunePages, page =>
            page.Value<long?>("id") == 99 &&
            (page.Value<string>("name") ?? "").StartsWith("LOL助手 OP.GG ·", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyBuild_WhenInventoryUnderreportsCapacity_UsesClientCreationResult()
    {
        var lcu = new FakeLcuRequestSender(2, 2,
            new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption());

        Assert.True(result.Succeeded);
        Assert.Contains(lcu.RunePages, page => page.Value<long?>("id") == 99);
    }

    [Fact]
    public async Task ApplyBuild_WhenRuneCreationFails_StillWritesItemsAndReportsRuneFailure()
    {
        var lcu = new FakeLcuRequestSender(1, 1,
            new JObject { ["id"] = 11, ["name"] = "临时页", ["current"] = true, ["isTemporary"] = true })
        { RejectRuneCreation = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var result = await service.ApplyBuildAsync(1, "TOP", CreateOption(), allowReplaceCurrentRunePage: true);

        Assert.False(result.Succeeded);
        Assert.Contains("物品集", result.Message);
        Assert.Contains("符文页：", result.Message);
        Assert.Contains("/lol-item-sets/v1/item-sets/1/sets", lcu.PutEndpoints);
        Assert.DoesNotContain(lcu.PutEndpoints, endpoint => endpoint.StartsWith("/lol-perks/v1/pages/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyBuild_WhenRecommendationHasSpells_PatchesCurrentChampionSelection()
    {
        var lcu = new FakeLcuRequestSender(
            ownedPageCount: 2,
            customPageCount: 1,
            new JObject { ["id"] = 11, ["name"] = "保留的自定义页", ["current"] = true, ["isTemporary"] = false });
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(
            1,
            "TOP",
            CreateOption() with { SummonerSpellIds = new[] { 4, 14 } });

        Assert.True(result.Succeeded);
        Assert.Contains("召唤师技能", result.Message);
        Assert.Contains("/lol-champ-select/v1/session/my-selection", lcu.PatchEndpoints);
    }

    [Fact]
    public async Task ApplyBuild_WhenSpellWriteFails_ReportsPartialApply()
    {
        var lcu = new FakeLcuRequestSender(2, 1,
            new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true })
        { FailSpellWrite = true };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        OpggBuildApplyResult result = await service.ApplyBuildAsync(1, "TOP",
            CreateOption() with { SummonerSpellIds = new[] { 4, 14 } });

        Assert.False(result.Succeeded);
        Assert.Contains("已写入：", result.Message);
        Assert.Contains("召唤师技能：客户端拒绝写入", result.Message);
    }

    [Theory]
    [InlineData(4, 7, 14, 4, 4, 14)]
    [InlineData(7, 4, 4, 14, 14, 4)]
    [InlineData(7, 4, 11, 4, 11, 4)]
    [InlineData(4, 7, 14, 7, 14, 7)]
    [InlineData(11, 12, 14, 4, 14, 4)]
    public async Task RecommendedFlashUsesCurrentDOrFSlotWithoutChangingSpellPair(int currentD, int currentF, int recommendedD, int recommendedF, int expectedD, int expectedF)
    {
        var lcu = new FakeLcuRequestSender(2, 1, new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true })
        { MySelection = new JObject { ["spell1Id"] = currentD, ["spell2Id"] = currentF } };
        var result = await new OpggBuildApplyService(lcu, new FakeChampionCatalog()).ApplyBuildAsync(1, "TOP",
            CreateOption() with { SummonerSpellIds = [recommendedD, recommendedF] });
        Assert.True(result.Succeeded);
        Assert.Equal(expectedD, lcu.LastSpellPatch!.Value<int>("spell1Id"));
        Assert.Equal(expectedF, lcu.LastSpellPatch.Value<int>("spell2Id"));
    }

    [Fact]
    public async Task FlashFallbackUsesOnlyLocalPlayerAndPersonalPresetAlsoRespectsSlot()
    {
        var lcu = new FakeLcuRequestSender(2, 1, new JObject { ["id"] = 11, ["name"] = "用户符文页", ["current"] = true })
        {
            SelectionSession = new JObject
            {
                ["localPlayerCellId"] = 3,
                ["myTeam"] = new JArray(
                new JObject { ["cellId"] = 1, ["spell1Id"] = 4, ["spell2Id"] = 14 },
                new JObject { ["cellId"] = 3, ["spell1Id"] = 7, ["spell2Id"] = 4 })
            }
        };
        var option = CreateOption();
        var preset = new PersonalRunePreset
        {
            Name = "我的方案",
            ChampionId = 1,
            PrimaryStyleId = option.PrimaryStyleId,
            SubStyleId = option.SubStyleId,
            RunePerkIds = option.RunePerkIds.ToList(),
            SummonerSpellIds = [4, 7]
        };
        var result = await new OpggBuildApplyService(lcu, new FakeChampionCatalog()).ApplyPersonalRunePresetAsync(preset);
        Assert.True(result.Succeeded);
        Assert.Equal(7, lcu.LastSpellPatch!.Value<int>("spell1Id"));
        Assert.Equal(4, lcu.LastSpellPatch.Value<int>("spell2Id"));
    }

    [Fact]
    public async Task CapturePersonalPreset_ReadsCurrentRunesAndFallsBackToSessionForSpells()
    {
        var lcu = new FakeLcuRequestSender(2, 1)
        {
            CurrentRunePage = new JObject
            {
                ["name"] = "我的致命节奏",
                ["primaryStyleId"] = 8000,
                ["subStyleId"] = 8100,
                ["selectedPerkIds"] = new JArray(8005, 9111, 9104, 8014, 8139, 8105)
            },
            SelectionSession = new JObject
            {
                ["localPlayerCellId"] = 3,
                ["myTeam"] = new JArray(new JObject
                {
                    ["cellId"] = 3,
                    ["spell1Id"] = 4,
                    ["spell2Id"] = 7
                })
            }
        };
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());

        var preset = await service.CaptureCurrentRunePresetAsync(22, "ranked", "BOTTOM");

        Assert.NotNull(preset);
        Assert.Equal(22, preset.ChampionId);
        Assert.Equal("adc", preset.Position);
        Assert.Equal([4, 7], preset.SummonerSpellIds);
        Assert.Equal(6, preset.RunePerkIds.Count);
    }

    [Fact]
    public async Task ApplyPersonalPreset_WritesManagedPageAndSummonerSpells()
    {
        var lcu = new FakeLcuRequestSender(2, 1);
        var service = new OpggBuildApplyService(lcu, new FakeChampionCatalog());
        var preset = new LOL_GameAssistant.Domain.Builds.PersonalRunePreset
        {
            Name = "常用射手",
            ChampionId = 22,
            Mode = "ranked",
            Position = "adc",
            PrimaryStyleId = 8000,
            SubStyleId = 8100,
            RunePerkIds = [8005, 9111, 9104, 8014, 8139, 8105],
            SummonerSpellIds = [4, 7]
        };

        OpggBuildApplyResult result = await service.ApplyPersonalRunePresetAsync(preset);

        Assert.True(result.Succeeded);
        Assert.Contains(lcu.RunePages, page =>
            (page.Value<string>("name") ?? "").StartsWith("LOL助手 个人 · 常用射手", StringComparison.Ordinal));
        Assert.Contains("/lol-champ-select/v1/session/my-selection", lcu.PatchEndpoints);
    }

    private static OpggBuildOption CreateOption() => new(
        1,
        new[] { 1055 },
        new[] { 3078, 3006, 3031 },
        Array.Empty<int>(),
        8000,
        8100,
        new[] { 8005, 9111, 9104, 8014, 8139, 8105 },
        100,
        55);

    private sealed class FakeChampionCatalog : IChampionCatalog
    {
        public string GetDisplayName(int championId) => championId == 1 ? "测试英雄" : "";

        public IReadOnlyList<ChampionReference> GetAll() => Array.Empty<ChampionReference>();

        public int? FindIdByDisplayName(string? displayName) => null;
    }

    private sealed class FakeLcuRequestSender : ILcuRequestSender
    {
        private readonly int _ownedPageCount;
        private readonly int? _customPageCount;

        public List<JObject> RunePages { get; }
        public List<string> DeleteEndpoints { get; } = new();
        public List<string> PutEndpoints { get; } = new();
        public List<string> PatchEndpoints { get; } = new();
        public bool FailNextCurrentSwitch { get; set; }
        public bool FailSpellWrite { get; set; }
        public bool RejectRuneCreation { get; set; }
        public bool FailRuneDeletion { get; set; }
        public bool FailItemWrite { get; set; }
        public string? InstallDirectory { get; set; }
        public JObject? CurrentRunePage { get; set; }
        public JObject? MySelection { get; set; }
        public JObject? LastSpellPatch { get; private set; }
        public JObject? SelectionSession { get; set; }
        public JObject ItemSets { get; } = new() { ["accountId"] = 1, ["itemSets"] = new JArray() };

        public FakeLcuRequestSender(int ownedPageCount, int? customPageCount, params JObject[] pages)
        {
            _ownedPageCount = ownedPageCount;
            _customPageCount = customPageCount;
            RunePages = pages.Select(page => (JObject)page.DeepClone()).ToList();
        }

        public Task<string?> GetStringAsync(string endpoint, CancellationToken cancellationToken = default)
        {
            string content = endpoint switch
            {
                "/lol-perks/v1/pages" => new JArray(RunePages).ToString(Formatting.None),
                "/lol-perks/v1/currentpage" => (CurrentRunePage ?? new JObject()).ToString(Formatting.None),
                "/lol-champ-select/v1/session/my-selection" => (MySelection ?? new JObject()).ToString(Formatting.None),
                "/lol-champ-select/v1/session" => (SelectionSession ?? new JObject()).ToString(Formatting.None),
                "/lol-perks/v1/inventory" => new JObject
                {
                    ["ownedPageCount"] = _ownedPageCount,
                    ["customPageCount"] = _customPageCount
                }.ToString(Formatting.None),
                "/lol-summoner/v1/current-summoner" => new JObject { ["summonerId"] = 1, ["accountId"] = 1 }.ToString(Formatting.None),
                "/data-store/v1/install-dir" => JsonConvert.SerializeObject(InstallDirectory),
                _ when endpoint.StartsWith("/lol-item-sets/v1/item-sets/", StringComparison.Ordinal) =>
                    ItemSets.ToString(Formatting.None),
                _ => "{}"
            };
            return Task.FromResult<string?>(content);
        }

        public Task<byte[]?> GetBytesAsync(string endpoint, CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);

        public Task<bool> PostAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default)
        {
            if (endpoint == "/lol-perks/v1/pages")
            {
                if (RejectRuneCreation || RunePages.Count(page => page.Value<bool?>("isTemporary") != true) >= _ownedPageCount)
                    return Task.FromResult(false);
                var page = JObject.Parse(jsonBody);
                page["id"] = 99;
                RunePages.Add(page);
            }
            return Task.FromResult(true);
        }

        public Task<bool> PutAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default)
        {
            PutEndpoints.Add(endpoint);
            if (endpoint.StartsWith("/lol-item-sets/v1/item-sets/", StringComparison.Ordinal))
            {
                if (FailItemWrite) return Task.FromResult(false);
                var updated = JObject.Parse(jsonBody);
                foreach (var property in updated.Properties()) ItemSets[property.Name] = property.Value.DeepClone();
            }
            if (endpoint == "/lol-perks/v1/currentpage")
            {
                // LCU requires a scalar page ID, not an object containing an ID.
                JToken token = JToken.Parse(jsonBody);
                Assert.Equal(JTokenType.Integer, token.Type);
                if (!FailNextCurrentSwitch)
                    foreach (var page in RunePages) page["current"] = page.Value<long>("id") == token.Value<long>();
            }
            if (endpoint == "/lol-perks/v1/currentpage" && FailNextCurrentSwitch)
            {
                FailNextCurrentSwitch = false;
                return Task.FromResult(false);
            }
            if (endpoint.StartsWith("/lol-perks/v1/pages/", StringComparison.Ordinal))
            {
                long id = long.Parse(endpoint[(endpoint.LastIndexOf('/') + 1)..]);
                JObject? page = RunePages.FirstOrDefault(item => item.Value<long?>("id") == id);
                if (page != null)
                {
                    foreach (var property in JObject.Parse(jsonBody).Properties())
                        page[property.Name] = property.Value.DeepClone();
                }
            }
            return Task.FromResult(true);
        }

        public Task<bool> PatchAsync(string endpoint, string jsonBody, CancellationToken cancellationToken = default)
        {
            PatchEndpoints.Add(endpoint);
            if (endpoint == "/lol-champ-select/v1/session/my-selection") LastSpellPatch = JObject.Parse(jsonBody);
            return Task.FromResult(!FailSpellWrite);
        }

        public Task<bool> DeleteAsync(string endpoint, CancellationToken cancellationToken = default)
        {
            DeleteEndpoints.Add(endpoint);
            if (FailRuneDeletion) return Task.FromResult(false);
            long id = long.Parse(endpoint[(endpoint.LastIndexOf('/') + 1)..]);
            RunePages.RemoveAll(page => page.Value<long?>("id") == id);
            return Task.FromResult(true);
        }
    }
}
