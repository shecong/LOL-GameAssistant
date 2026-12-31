using System.Security.Cryptography;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>Separates the resource loader from the CSLOL overlay without deleting either loader.</summary>
public static class GameSkinLoaderIsolation
{
    public const string ResourceLoaderSha256 = "DA1B89FB914992D012AEBF5557C41274497463A7A5D2CB8ECFACEE51F872A3E4";
    public const string LegacyResourceLoaderSha256 = "E4FBBF9671303712A764D505D9E9A6C5FAE7004873899255AB798F759D23E69B";
    public const string DisabledLoaderName = "HID.dll.sc-disabled";

    /// <summary>备份放在助手数据目录，游戏目录只保留官方文件。</summary>
    public static string BackupPath(string game)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(game))))[..16];
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LOL-GameAssistant", "LoaderBackup");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "resource-loader-" + id + ".dll");
    }

    public static async Task<bool> DisableResourceLoaderAsync(string game, Func<bool> gameRunning, CancellationToken token)
    {
        var loader = Path.Combine(game, "HID.dll");
        if (!File.Exists(loader)) return false;
        for (var directory = new DirectoryInfo(game); directory != null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("游戏目录不能经过符号链接或目录联接");
        if (gameRunning()) throw new InvalidOperationException("请先退出对局，再停用资源包加载组件");
        if (!await IsKnownLoaderAsync(loader, token).ConfigureAwait(false))
            throw new IOException("游戏目录存在其他版本的 HID.dll，与游戏外换肤可能冲突。请退出游戏，备份并移走该文件后重试。");
        token.ThrowIfCancellationRequested();
        if (gameRunning()) throw new InvalidOperationException("游戏已启动，未修改加载组件，请退出对局后重试");
        // Keep the verified loader in the assistant data directory instead of leaving
        // HID.dll.sc-disabled next to the game executable.
        File.Move(loader, BackupPath(game), overwrite: true);
        string legacy = Path.Combine(game, DisabledLoaderName);
        try
        {
            if (File.Exists(legacy) && await IsKnownLoaderAsync(legacy, token).ConfigureAwait(false))
                File.Delete(legacy);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A stale legacy backup must not block starting the overlay.
        }
        return true;
    }

    public static async Task<bool> IsKnownLoaderAsync(string path, CancellationToken token)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        return hash is ResourceLoaderSha256 or LegacyResourceLoaderSha256;
    }
}
