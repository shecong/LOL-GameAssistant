using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.Infrastructure.Settings;

internal sealed class WallpaperFiles(string settingsPath)
{
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private readonly string _directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "wallpapers");

    internal static Bitmap Decode(Stream source)
    {
        if (source.Length > MaxFileBytes)
            throw new InvalidOperationException(UiLanguage.T("请选择不超过 20 MB 的图片。"));
        using var image = Image.FromStream(source, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.Width > 12000 || image.Height > 12000 || (long)image.Width * image.Height > 40_000_000)
            throw new InvalidOperationException(UiLanguage.T("图片尺寸过大，请先缩小图片。"));

        double scale = Math.Min(1d, 2560d / Math.Max(image.Width, image.Height));
        var normalized = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
        try
        {
            using var graphics = Graphics.FromImage(normalized);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(image, 0, 0, normalized.Width, normalized.Height);
            return normalized;
        }
        catch
        {
            normalized.Dispose();
            throw;
        }
    }

    internal string Save(Image image)
    {
        using var output = new MemoryStream();
        image.Save(output, ImageFormat.Png);
        byte[] bytes = output.ToArray();
        string id = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string path = Path.Combine(_directory, id + ".png");
        Directory.CreateDirectory(_directory);
        string pending = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(pending, bytes);
            File.Move(pending, path, overwrite: true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        return id;
    }

    internal Bitmap? Load(string id)
    {
        if (GetPath(id) is not { } path) return null;
        try
        {
            using var stream = File.OpenRead(path);
            using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (image.Width > 2560 || image.Height > 2560) return null;
            return new Bitmap(image);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            RuntimeDiagnostics.WriteException(error);
            return null;
        }
    }

    internal void Remove(string id)
    {
        if (GetPath(id) is not { } path || !Directory.Exists(_directory)) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RuntimeDiagnostics.WriteException(error);
        }
    }

    private string? GetPath(string id) => id.Length == 64 && id.All(Uri.IsHexDigit)
        ? Path.Combine(_directory, id + ".png")
        : null;
}
