using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Application.Skins;
using LOL_GameAssistant.BaseViewForm;
using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;
using LOL_GameAssistant.Infrastructure.Pengu;

namespace LOL_GameAssistant;

public partial class GameMain
{
    private readonly AntdUI.TabPage _downloadsTab = new() { Name = "tabPageDownloads", Text = "下载中心", Dock = DockStyle.Fill };
    private DownloadCenterForm? _downloads;
    private Task? _clientVisualInitialization;
    private Task<PenguGiteeRelease?>? _penguStartupCheck;
    private bool _penguUpdateAvailable;
    private DownloadCategory _downloadCategory = DownloadCategory.App;
    private long? _downloadGameId;

    private void ConfigureDownloadCenter()
    {
        _downloadsTab.Controls.Add(new DeferredPageHost(() =>
        {
            var page = new DownloadCenterForm(AppCompositionRoot.UpdateReleaseService,
                AppCompositionRoot.CslolSkins as IFileSkinResourceInstaller,
                AppCompositionRoot.PenguLocalLoader, AppCompositionRoot.PenguPlugin,
                _clientFeatureService, _skinTools.InvalidateFileSkinCatalog, _clientVisualInitialization,
                _penguStartupCheck, SetPenguUpdateAvailable);
            page.SetPenguUpdateAvailable(_penguUpdateAvailable);
            page.SelectCategory(_downloadCategory, _downloadGameId);
            return _downloads = page;
        }));
        tabs1.Controls.Add(_downloadsTab);
        tabs1.Pages.Add(_downloadsTab);
    }

    internal async Task<PenguGiteeRelease?> CheckForPenguUpdateAsync(IPenguLocalLoaderService loader)
    {
        var cancellationToken = _rankedLpLifetime.Token;
        try
        {
            if (_clientVisualInitialization != null) await _clientVisualInitialization;
            cancellationToken.ThrowIfCancellationRequested();
            var latest = await loader.GetLatestReleaseAsync(cancellationToken);
            if (IsDisposed || cancellationToken.IsCancellationRequested) return null;

            PreparedPenguLoader? installed = null;
            try { installed = loader.Prepare(); }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                RuntimeDiagnostics.WriteException(error);
            }
            SetPenguUpdateAvailable(PenguGiteeReleases.IsUpdateAvailable(installed?.ReleaseTag, latest.Tag));
            return latest;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
        catch (Exception error)
        {
            RuntimeDiagnostics.WriteException(error);
            return null;
        }
    }

    private void SetPenguUpdateAvailable(bool available)
    {
        if (_penguUpdateAvailable == available) return;
        _penguUpdateAvailable = available;
        _downloadsTab.Badge = available ? "!" : null;
        _downloadsTab.BadgeBack = Color.FromArgb(200, 70, 25);
        _downloadsTab.AccessibleDescription = available ? UiLanguage.T("Pengu 视觉组件有更新") : null;
        _downloads?.SetPenguUpdateAvailable(available);
    }

    internal void ShowDownloadCenter(DownloadCategory category, long? gameId = null)
    {
        _downloadCategory = category;
        _downloadGameId = gameId;
        if (!Visible || WindowState == FormWindowState.Minimized) ShowWindow();
        else Activate();
        tabs1.SelectedIndex = tabs1.Pages.IndexOf(_downloadsTab);
        _downloads?.SelectCategory(category, gameId);
    }
}
