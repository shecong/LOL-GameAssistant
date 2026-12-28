namespace LOL_GameAssistant.Application.ClientFeatures;

public sealed record PreparedPenguLoader(string Version, string CorePath, string PluginsDirectory)
{
    public string? ReleaseTag { get; init; }
}

public sealed record PenguGiteeRelease(string Tag, string DownloadUrl, string ReleasePageUrl, string ArchiveSha256)
{
    public string? PluginVersion { get; init; }
    public string? PluginDownloadUrl { get; init; }
    public string? PluginArchiveSha256 { get; init; }
}

public interface IPenguLocalLoaderService
{
    string SourceDirectory { get; }

    PreparedPenguLoader Prepare();

    void SelectDirectory(string directory);

    Task<PenguGiteeRelease> GetLatestReleaseAsync(CancellationToken cancellationToken = default);

    Task<PreparedPenguLoader> InstallFromGiteeAsync(CancellationToken cancellationToken = default, PenguGiteeRelease? release = null);

    void SetActivated(bool enabled, bool replaceLocalPengu = false);
}
