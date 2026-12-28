using LOL_GameAssistant.Infrastructure.Skins.Wad;
using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.Skins;

/// <summary>
/// Stream-copies game WADs to local storage when the tool cannot map the original volume.
/// Full WADs are required: mkoverlay reads unchanged entry payloads, not just their TOC.
/// This does not supply a game executable or an alternative overlay loading channel.
/// </summary>
public sealed class CslolGameIndexMirror(string cacheRoot)
{
    private sealed record SourceFile(string Path, long Length, long Modified, string? IndexSha256 = null);
    private sealed record CachedFile(SourceFile Source, string Sha256);
    private sealed record Manifest(string Game, SourceFile Executable, CachedFile[] Files);

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOL-GameAssistant", "Cslol", "game-index-mirrors");

    public async Task<string> PrepareAsync(string gamePath, Action<string> status, CancellationToken token)
    {
        gamePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        if (root.Equals(gamePath, StringComparison.OrdinalIgnoreCase)
            || root.StartsWith(Path.TrimEndingDirectorySeparator(gamePath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("本地索引镜像必须存放在游戏目录之外。");
        token.ThrowIfCancellationRequested();
        for (string? part = root; part != null; part = Path.GetDirectoryName(part))
            if (Directory.Exists(part)) RequireRegular(part);
        Directory.CreateDirectory(root);
        var sources = await Task.Run(() => Snapshot(gamePath, token), token).ConfigureAwait(false);
        var executable = Describe(gamePath, Path.Combine(gamePath, "League of Legends.exe"));
        var identity = Hash(JsonSerializer.Serialize(new { Game = gamePath.ToUpperInvariant(), executable, sources }));
        var destination = Path.Combine(root, identity);
        var candidates = Directory.EnumerateDirectories(root, identity + "*")
            .Where(path => !path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var candidate in candidates)
        {
            if (await IsValidAsync(candidate, gamePath, executable, sources, status, token).ConfigureAwait(false))
            {
                EnsureUnchanged(gamePath, executable, sources, token);
                status("已校验并复用本地游戏索引镜像");
                return candidate;
            }
        }

        long required = sources.Sum(file => file.Length);
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.DriveType == DriveType.Network)
            throw new IOException("本地索引镜像缓存位于网络盘，请将用户本地数据目录配置到可写本地磁盘。");
        if (drive.AvailableFreeSpace < required + 64L * 1024 * 1024)
            throw new IOException($"本地索引镜像空间不足，需要约 {required / 1073741824d:F2} GB，缓存位置：{root}");

        // Each attempt owns only its GUID staging directory. Failed/cancelled copies never become a usable cache.
        var staging = Path.Combine(root, identity + "." + Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(staging);
        RequireRegular(staging);
        try
        {
            var copied = new List<CachedFile>();
            long completed = 0;
            var buffer = new byte[1024 * 1024];
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                status($"正在建立本地索引镜像 {copied.Count + 1}/{sources.Length}（{completed / 1073741824d:F2}/{required / 1073741824d:F2} GB）：{source.Path}");
                string target = Path.Combine(staging, source.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var input = OpenRead(Path.Combine(gamePath, source.Path)))
                await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    long count = 0;
                    int read;
                    long nextProgress = 64L * 1024 * 1024;
                    while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                    {
                        count += read;
                        if (count > source.Length) throw new IOException("游戏资源正在更新，请更新完成后重试。");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        if (count >= nextProgress)
                        {
                            status($"正在建立本地索引镜像（{(completed + count) / 1073741824d:F2}/{required / 1073741824d:F2} GB）");
                            nextProgress = count + 64L * 1024 * 1024;
                        }
                    }
                    if (count != source.Length) throw new IOException("游戏资源读取不完整，请检查磁盘或等待游戏更新完成。");
                }
                if (IndexFingerprint(target, token) != source.IndexSha256)
                    throw new IOException("复制期间资源目录发生变化，已取消发布本地索引镜像。");
                copied.Add(new(source, Convert.ToHexString(hash.GetHashAndReset())));
                completed += source.Length;
            }
            EnsureUnchanged(gamePath, executable, sources, token);
            await File.WriteAllTextAsync(Path.Combine(staging, "mirror.json"),
                JsonSerializer.Serialize(new Manifest(gamePath, executable, copied.ToArray())), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Keep corrupt/old snapshots out of the publication path; never recursively remove a shared cache here.
            if (Directory.Exists(destination)) destination += "." + Guid.NewGuid().ToString("N");
            Directory.Move(staging, destination);
            status("本地索引镜像已准备，将重新读取游戏资源");
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void RequireRegular(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("资源包含链接，无法确认完整的索引镜像：" + path);
    }

    // 不跟随目录链接，也不静默跳过。否则一个非空但缺少英雄目录的镜像仍会被发布。
    private static IEnumerable<string> EnumerateResources(string gamePath, CancellationToken token)
    {
        var final = Path.Combine(gamePath, "DATA", "FINAL");
        if (!Directory.Exists(final)) throw new IOException("游戏目录缺少 DATA/FINAL，无法建立索引镜像。");
        RequireRegular(Path.Combine(gamePath, "DATA"));
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(final));
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            RequireRegular(directory.FullName);
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item is DirectoryInfo child) pending.Push(child);
                else if (item.Name.EndsWith(".wad.client", StringComparison.OrdinalIgnoreCase))
                {
                    RequireRegular(item.FullName);
                    yield return item.FullName;
                }
            }
        }
    }

    private static SourceFile[] Snapshot(string gamePath, CancellationToken token)
    {
        var files = EnumerateResources(gamePath, token)
            .Select(path => Describe(gamePath, path) with { IndexSha256 = IndexFingerprint(path, token) })
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new IOException("游戏目录没有可读取的 WAD 资源，无法建立索引镜像。");
        return files;
    }

    // 无盘更新可能保留长度和时间。读取完整头部和目录（含各条目校验字段），避免额外整盘复制或哈希。
    internal static string IndexFingerprint(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(path);
        return IndexFingerprint(input, token);
    }

    private static string IndexFingerprint(Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long length = input.Length;
        Span<byte> header = stackalloc byte[WadFile.HeaderSize];
        header = header[..(int)Math.Min(length, header.Length)];
        input.ReadExactly(header);
        long end = length;
        if (header.Length == WadFile.HeaderSize && header[0] == 'R' && header[1] == 'W')
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(header[WadFile.TocCountOffset..]);
            end = WadFile.TocStart + (long)count * WadFile.EntrySize;
            if (header[2] is < 2 or > 4 || count is 0 or > WadFile.MaxChunkCount || end > length)
                throw new IOException("WAD 目录无效或不完整，无法验证镜像。");
        }
        else if (length > 1024 * 1024)
            throw new IOException("无法识别 WAD 头部，无法验证镜像。");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long remaining = end - header.Length;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(buffer.Length, remaining);
                input.ReadExactly(buffer.AsSpan(0, count));
                hash.AppendData(buffer, 0, count);
                remaining -= count;
            }
            token.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static SourceFile Describe(string root, string path)
    {
        var info = new FileInfo(path);
        return new(Path.GetRelativePath(root, path), info.Length, info.LastWriteTimeUtc.Ticks);
    }

    private static void EnsureUnchanged(string gamePath, SourceFile executable, SourceFile[] sources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Describe(gamePath, Path.Combine(gamePath, executable.Path)) != executable || !Snapshot(gamePath, token).SequenceEqual(sources))
            throw new IOException("建立索引镜像期间游戏资源发生变化，请等待游戏更新完成后重试。");
    }

    private static async Task<bool> IsValidAsync(string destination, string gamePath, SourceFile executable,
        SourceFile[] sources, Action<string> status, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            RequireRegular(destination);
            string fileName = Path.Combine(destination, "mirror.json");
            if (!File.Exists(fileName)) return false;
            RequireRegular(fileName);
            var manifest = JsonSerializer.Deserialize<Manifest>(await File.ReadAllTextAsync(fileName, token).ConfigureAwait(false));
            if (manifest is null || manifest.Game != gamePath || manifest.Executable != executable
                || manifest.Files is null || manifest.Files.Any(file => file is null)
                || !manifest.Files.Select(file => file.Source).SequenceEqual(sources)) return false;
            var paths = EnumerateResources(destination, token).Select(path => Path.GetRelativePath(destination, path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
            if (!paths.SequenceEqual(sources.Select(source => source.Path), StringComparer.OrdinalIgnoreCase)) return false;
            // Use trusted source paths, never paths read from the cache manifest.
            for (int i = 0; i < sources.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                status($"正在校验本地索引镜像 {i + 1}/{sources.Length}：{sources[i].Path}");
                string target = Path.Combine(destination, sources[i].Path);
                if (!File.Exists(target) || new FileInfo(target).Length != sources[i].Length) return false;
                await using var stream = OpenRead(target);
                if (IndexFingerprint(stream, token) != sources[i].IndexSha256) return false;
                stream.Position = 0;
                if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != manifest.Files[i].Sha256) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
