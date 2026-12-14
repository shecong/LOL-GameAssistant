using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.Domain.Skins;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.Tests;

public sealed class ForeignSkinTests
{
    [Fact]
    public void NormalizeGameDirectory_AcceptsInstallRootGameFolderAndExecutable()
    {
        using var sandbox = new TempFolder();
        string game = sandbox.CreateGameDirectory();

        Assert.Equal(game, ForeignSkinLocator.NormalizeGameDirectory(game));
        Assert.Equal(game, ForeignSkinLocator.NormalizeGameDirectory(Path.GetDirectoryName(Path.GetDirectoryName(game))!));
        Assert.Equal(game, ForeignSkinLocator.NormalizeGameDirectory(Path.Combine(game, "League of Legends.exe")));
    }

    [Fact]
    public void NormalizeGameDirectory_RejectsFolderWithoutGameExecutable()
    {
        using var sandbox = new TempFolder();

        Assert.Null(ForeignSkinLocator.NormalizeGameDirectory(sandbox.Path));
        Assert.Null(ForeignSkinLocator.NormalizeGameDirectory(""));
        Assert.Null(ForeignSkinLocator.NormalizeGameDirectory(@"Z:\does-not-exist"));
    }

    [Fact]
    public void NormalizeGameDirectory_HandlesQuotedPath()
    {
        using var sandbox = new TempFolder();
        string game = sandbox.CreateGameDirectory();

        Assert.Equal(game, ForeignSkinLocator.NormalizeGameDirectory($"\"{game}\""));
    }

    [Fact]
    public void Describe_FlagsGlobalLayoutButNotWeGameLayout()
    {
        using var sandbox = new TempFolder();
        string global = sandbox.CreateGameDirectory("Riot Games", "League of Legends");
        string wegame = sandbox.CreateGameDirectory("WeGameApps", "英雄联盟");

        ForeignSkinTarget globalTarget = ForeignSkinLocator.Describe(global);
        ForeignSkinTarget wegameTarget = ForeignSkinLocator.Describe(wegame);

        Assert.True(globalTarget.IsValid);
        Assert.True(globalTarget.LooksLikeGlobalClient);
        Assert.EndsWith("League of Legends.exe", globalTarget.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.False(wegameTarget.LooksLikeGlobalClient);
    }

    [Fact]
    public void PersistedEnumValues_StayStableForSettingsMigration()
    {
        // 这些数值会写进 settings.json；2 现在是落盘 WAD 补丁引擎。
        Assert.Equal(0, (int)SkinEngineMode.Memory);
        Assert.Equal(1, (int)SkinEngineMode.File);
        Assert.Equal(2, (int)SkinEngineMode.Patch);
        Assert.Equal(3, (int)SkinEngineMode.None);
        Assert.Equal(4, (int)SkinEngineMode.Foreign);
        Assert.Equal(0, (int)SkinInjectionChannel.Classic);
        Assert.Equal(1, (int)SkinInjectionChannel.KernelRelay);
        Assert.Equal(2, (int)SkinInjectionChannel.KernelCallbackTable);
    }

    private sealed class TempFolder : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lga-foreign-" + Guid.NewGuid().ToString("N"));

        internal TempFolder() => Directory.CreateDirectory(Path);

        internal string CreateGameDirectory(params string[]? segments)
        {
            string[] parts = [Path, .. segments is { Length: > 0 } ? segments : ["Riot Games", "League of Legends", "Game"]];
            string game = System.IO.Path.Combine(parts);
            Directory.CreateDirectory(game);
            File.WriteAllBytes(System.IO.Path.Combine(game, "League of Legends.exe"), [0x4D, 0x5A]);
            return game;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (Exception) { }
        }
    }
}
