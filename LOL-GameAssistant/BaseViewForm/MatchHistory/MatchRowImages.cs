using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.GameData;

namespace LOL_GameAssistant.BaseViewForm;

/// <summary>仅下载静态图标，不请求任何单局详情；图片归当前控件所有。</summary>
internal sealed class MatchRowImages(IGameAssetService assets, Action changed) : IDisposable
{
    private static readonly SemaphoreSlim Gate = new(8);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<(string Kind, int Id), Image> _images = [];
    private readonly HashSet<(string Kind, int Id)> _requested = [];
    private bool _disposed;

    internal Image? Get(string kind, int id) => _images.GetValueOrDefault((kind, id));

    internal async Task LoadAsync(string kind, int id)
    {
        if (_disposed || id <= 0 || !_requested.Add((kind, id))) return;
        bool entered = false;
        try
        {
            await Gate.WaitAsync(_lifetime.Token); entered = true;
            GameAsset? asset = kind switch
            {
                "champion" => await assets.GetChampionIconAsync(id, _lifetime.Token),
                "spell" => await assets.GetSummonerSpellIconAsync(id, _lifetime.Token),
                "rune" => await assets.GetRuneIconAsync(id, _lifetime.Token),
                _ => await assets.GetItemIconAsync(id, _lifetime.Token)
            };
            if (_disposed || asset == null || asset.IsEmpty) return;
            using var stream = new MemoryStream(asset.Content);
            using var original = Image.FromStream(stream);
            _images[(kind, id)] = new Bitmap(original);
            changed();
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException or ArgumentException or InvalidOperationException) { }
        finally { if (entered) Gate.Release(); }
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _lifetime.Cancel();
        foreach (var image in _images.Values) image.Dispose();
        _images.Clear(); _lifetime.Dispose();
    }
}
