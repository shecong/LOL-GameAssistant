using System.Security.Cryptography;
using System.Text;
using LOL_GameAssistant.Infrastructure.Skins;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class ClientUnlockRestoreTests
{
    [Theory]
    [InlineData("patched", "original", "original", true)]
    [InlineData("patched", "invalid", "original", true)]
    [InlineData("patched", "invalid", null, false)]
    [InlineData("patched", null, null, false)]
    [InlineData("different-version", "original", "original", false)]
    [InlineData("original", null, "original", true)]
    [InlineData(null, "original", "original", false)]
    public void RestoreOnlyKnownPatchesWithVerifiedOriginals(string? current, string? backup, string? legacy, bool expectedOk)
    {
        var folder = Directory.CreateTempSubdirectory("client-unlock-restore-");
        try
        {
            string path = Path.Combine(folder.FullName, "assets.wad");
            string externalBackup = Path.Combine(folder.FullName, "backup.wad");
            string legacyBackup = path + ".sc-original";
            string legacyTemp = path + ".sc-temp";
            if (current != null) File.WriteAllText(path, current);
            if (backup != null) File.WriteAllText(externalBackup, backup);
            if (legacy != null) File.WriteAllText(legacyBackup, legacy);
            File.WriteAllText(legacyTemp, "old staging file");

            var target = new ClientPluginUnlock.Target("test", "test", 0, Sha("original"), Sha("patched"), "", 0, []);
            var result = ClientPluginUnlock.RestoreTarget(path, externalBackup, target);

            Assert.Equal(expectedOk, result.Ok);
            if (expectedOk)
            {
                Assert.Equal("original", File.ReadAllText(path));
                Assert.False(File.Exists(legacyBackup));
                Assert.False(File.Exists(legacyTemp));
            }
            else
            {
                Assert.Equal(current, File.Exists(path) ? File.ReadAllText(path) : null);
                Assert.Equal(legacy, File.Exists(legacyBackup) ? File.ReadAllText(legacyBackup) : null);
                Assert.True(File.Exists(legacyTemp));
            }
            Assert.Equal(backup, File.Exists(externalBackup) ? File.ReadAllText(externalBackup) : null);
            Assert.Empty(folder.GetFiles("*.sc-restore-*"));
        }
        finally
        {
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
