using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.GameData;
using Sdcb.SimdPaddleOCR;
using System.Buffers;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>从游戏中央截图识别增幅；独立于窗口捕获，供离线截图验证。</summary>
internal static class AugmentImageRecognizer
{
    private static readonly int[] ThreeCenters = [310, 500, 690];
    private static readonly int[] FourCenters = [213, 404, 596, 787];
    private static readonly (int Top, int Height)[] FallbackBands = [(38, 8), (32, 10), (44, 10), (28, 10), (50, 10)];

    // 只缓存上一帧的文本。不同识别方式、不同标题字符集的结果不能混用。
    private enum Pass { Detect, Title, FilteredTitle }
    private readonly record struct ImageKey(int Width, int Height, string Digest, Pass Mode);
    private readonly record struct Reading(string Text, string MatchText);
    private sealed record ScanCache(string Alphabet, PaddleOcrRunOptions TitleOptions, Dictionary<ImageKey, Reading> Readings);
    private static readonly ConditionalWeakTable<PaddleOcrAll, ScanCache> Previous = new();

    internal static string TitleAlphabet(IEnumerable<(int Id, string Name)> names)
    {
        var letters = new SortedSet<char>(" 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz:：·'!！-");
        foreach (var (_, name) in names)
            foreach (char c in name)
                if (!char.IsControl(c) && !char.IsSurrogate(c)) letters.Add(c);
        return new string(letters.ToArray());
    }

    // Keep in sync with the DX11 capture region in native/GameOverlay/overlay.cpp.
    internal static Rectangle CaptureRegion(Size game) =>
        new(game.Width * 8 / 100, game.Height * 28 / 100, game.Width * 84 / 100, game.Height * 32 / 100);

    internal static AugmentScanResult Recognize(Bitmap screenshot, Size game, PaddleOcrAll engine,
        (int Id, string Name)[] names, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Previous.TryGetValue(engine, out var previousScan);
        string alphabet = TitleAlphabet(names);
        if (previousScan?.Alphabet != alphabet) previousScan = null;
        var titleOptions = previousScan?.TitleOptions ?? new PaddleOcrRunOptions
        {
            CharacterFilter = new PaddleOcrCharacterFilter(allowed: alphabet)
        };
        var readings = new Dictionary<ImageKey, Reading>();
        var matchCache = new Dictionary<string, AugmentNameMatch?>(StringComparer.Ordinal);
        var catalog = new AugmentNameMatcher.PreparedNames(names);
        var region = CaptureRegion(game);
        // An overlay already loaded in the game can still return the old capture.
        int captureLeft = screenshot.Width == game.Width * 2 / 3 ? game.Width / 6 : region.X;
        var three = Probe(ThreeCenters);
        var chosen = three;
        var threeEvidence = Evidence(three);
        if (threeEvidence.Exact < three.Length)
        {
            var four = Probe(FourCenters);
            var fourEvidence = Evidence(four);
            // If the title moved or wrapped, test a taller title band before
            // descriptions and other game text can influence the layout choice.
            if (Math.Max(threeEvidence.Exact, fourEvidence.Exact) < 2 || threeEvidence == fourEvidence)
            {
                foreach (var card in three.Concat(four))
                    if (!HasExactMatch(card)) ReadBand(card, 15, 38, 7, titleOnly: true);
                threeEvidence = Evidence(three);
                fourEvidence = Evidence(four);
            }
            // Compare distinct matches, prioritizing exact titles. Keep the
            // original three-card layout when the evidence is inconclusive.
            if ((fourEvidence.Exact > 0 || fourEvidence.Matches >= 2) &&
                fourEvidence.CompareTo(threeEvidence) > 0)
                chosen = four;
        }

        var ids = new HashSet<int>();
        var cards = new List<AugmentCardScan>(chosen.Length);
        foreach (var card in chosen)
        {
            foreach ((int top, int height) in FallbackBands)
            {
                if (HasExactMatch(card, ids)) break;
                ReadBand(card, chosen.Length == 4 ? 16 : 19, top, height, titleOnly: false, ids);
            }
            var ranked = Rank(card, ids);
            var best = Resolve(ranked, card);
            cards.Add(new(cards.Count, best?.Id, string.Join("\n", card.Readings),
                ranked.Select(c => new AugmentScanCandidate(c.Id, c.Score)).ToArray()));
            if (best != null) ids.Add(best.Id);
        }

        var orderedIds = cards.Where(card => card.Id.HasValue).Select(card => card.Id!.Value).ToArray();
        string text = string.Join("\n---\n", cards.Select(card => card.Text));
        var result = orderedIds.Length == 0
            ? new AugmentScanResult(orderedIds, "没有识别到增幅选项；请在增幅卡片完整显示时重试。", text)
            : new AugmentScanResult(orderedIds, $"已识别 {orderedIds.Length} 个增幅选项。", text);
        cancellationToken.ThrowIfCancellationRequested();
        Previous.AddOrUpdate(engine, new ScanCache(alphabet, titleOptions, readings));
        return result with { Cards = cards };

        CardReading[] Probe(int[] centers) => centers.Select(center =>
        {
            var card = new CardReading(center);
            ReadBand(card, 15, 40, 3, titleOnly: true);
            return card;
        }).ToArray();

        (int Exact, int Matches) Evidence(CardReading[] layout)
        {
            var matches = layout.Select(c => Resolve(Rank(c), c)).OfType<AugmentNameMatch>()
                .GroupBy(match => match.Id).Select(group => group.Max(match => match.Score)).ToArray();
            return (matches.Count(score => score == 1), matches.Length);
        }

        void ReadBand(CardReading card, int widthPercent, int topPercent, int heightPercent, bool titleOnly,
            HashSet<int>? excluded = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int width = game.Width * widthPercent / 100;
            int left = game.Width * card.Center / 1000 - captureLeft - width / 2;
            int top = game.Height * topPercent / 100 - region.Y;
            // Clip at the capture boundary without moving the crop into its neighbor.
            var crop = Rectangle.Intersect(new Rectangle(left, top, width, game.Height * heightPercent / 100),
                new Rectangle(Point.Empty, screenshot.Size));
            if (crop.Width <= 0 || crop.Height <= 0) return;
            using var scaled = Scale(screenshot, crop, game.Height);
            int w = scaled.Width, h = scaled.Height;
            byte[] pixels = RentPixels(scaled, out int stride);
            byte[]? contrast = null;
            try
            {
                Read(card, pixels, w, h, stride);
                if (HasExactMatch(card, excluded)) return;
                if (!titleOnly) contrast = ArrayPool<byte>.Shared.Rent(stride * h);
                PrepareTitles(pixels, contrast, w, h, stride);
                if (contrast != null)
                {
                    Read(card, contrast, w, h, stride);
                    if (HasExactMatch(card, excluded)) return;
                }
                Read(card, pixels, w, h, stride);
                // Tiny 可能漏掉很短的标题。仅在窄标题带上跳过检测，直接用 Small 识别一行。
                if (titleOnly && heightPercent == 3 && !HasExactMatch(card, excluded))
                    RecoverTitle(card, scaled, pixels, w, h, stride);
            }
            finally
            {
                if (contrast != null) ArrayPool<byte>.Shared.Return(contrast);
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }

        Reading RecognizePixels(byte[] pixels, int width, int height, int stride, Pass mode, out ImageKey key)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = pixels.AsSpan(0, stride * height);
            key = new ImageKey(width, height, Convert.ToHexString(SHA256.HashData(input)), mode);
            if (readings.TryGetValue(key, out var reading)) return reading;
            if (previousScan == null || !previousScan.Readings.TryGetValue(key, out reading))
            {
                if (mode == Pass.Detect)
                {
                    var ocr = engine.Run(input, width, height, stride, ImagePixelFormat.Bgr24);
                    reading = new(ocr.Text, string.Join("\n", ocr.Lines
                        .Where(line => line.RecognitionScore >= 0.7f).Select(line => line.Text)));
                }
                else
                {
                    var line = mode == Pass.FilteredTitle
                        ? engine.Recognizer.Recognize(input, width, height, stride, ImagePixelFormat.Bgr24, titleOptions)
                        : engine.Recognizer.Recognize(input, width, height, stride, ImagePixelFormat.Bgr24);
                    reading = new(line.Text, line.Score >= 0.8f ? line.Text : "");
                }
            }
            readings.Add(key, reading);
            cancellationToken.ThrowIfCancellationRequested();
            return reading;
        }

        AugmentNameMatch? Match(Reading reading)
        {
            if (string.IsNullOrWhiteSpace(reading.MatchText)) return null;
            if (!matchCache.TryGetValue(reading.MatchText, out var candidate))
            {
                candidate = catalog.MatchCard(reading.MatchText);
                matchCache.Add(reading.MatchText, candidate);
            }
            return candidate;
        }

        void RecoverTitle(CardReading card, Bitmap original, byte[] binary, int width, int height, int stride)
        {
            var filtered = RecognizePixels(binary, width, height, stride, Pass.FilteredTitle, out _);
            if (Match(filtered) is not { Score: 1 } proposed) return;
            // 白名单会重新归一化分数，必须有未过滤的读数支持同一个名称。
            if (!card.Candidates.ContainsKey(proposed.Id))
            {
                byte[] raw = RentPixels(original, out int rawStride);
                try
                {
                    var plain = RecognizePixels(raw, width, height, rawStride, Pass.Title, out _);
                    if (Match(plain) is not { Score: 1 } verified || verified.Id != proposed.Id) return;
                }
                finally { ArrayPool<byte>.Shared.Return(raw); }
            }
            card.Readings.Add(filtered.Text);
            card.Candidates[proposed.Id] = proposed;
        }

        void Read(CardReading card, byte[] pixels, int width, int height, int stride)
        {
            var reading = RecognizePixels(pixels, width, height, stride, Pass.Detect, out var key);
            // 保留旧的校正文本顺序，但同一幅图重复命中不能充当短名称的二次确认。
            card.Readings.Add(reading.Text);
            var candidate = Match(reading);
            if (candidate == null || !card.Evidence.Add(key)) return;
            card.Support[candidate.Id] = card.Support.GetValueOrDefault(candidate.Id) + 1;
            if (!card.Candidates.TryGetValue(candidate.Id, out var previous) || candidate.Score > previous.Score)
                card.Candidates[candidate.Id] = candidate;
        }

        static AugmentNameMatch[] Rank(CardReading card, HashSet<int>? excluded = null) => card.Candidates.Values
            .Where(match => excluded?.Contains(match.Id) != true).OrderByDescending(match => match.Score).Take(2).ToArray();
        static bool HasExactMatch(CardReading card, HashSet<int>? excluded = null)
        {
            foreach (var candidate in card.Candidates.Values)
                if (candidate.Score == 1 && excluded?.Contains(candidate.Id) != true) return true;
            return false;
        }

        AugmentNameMatch? Resolve(AugmentNameMatch[] ranked, CardReading card)
        {
            if (ranked.Length > 1 && ranked[0].Score - ranked[1].Score < 0.08) return null;
            var best = ranked.FirstOrDefault();
            // A fuzzy short title must be reproduced by at least two OCR passes.
            if (best is { Score: < 1 } && card.Support.GetValueOrDefault(best.Id) < 2 &&
                names.Any(item => item.Id == best.Id && item.Name.Count(char.IsLetterOrDigit) <= 3)) return null;
            return best;
        }
    }

    private sealed class CardReading(int center)
    {
        internal int Center { get; } = center;
        internal List<string> Readings { get; } = [];
        internal HashSet<ImageKey> Evidence { get; } = [];
        internal Dictionary<int, AugmentNameMatch> Candidates { get; } = [];
        internal Dictionary<int, int> Support { get; } = [];
    }

    /// <summary>直接传递 BGR 像素，避免 PNG 编码及外部文件依赖。</summary>
    internal static PaddleOcrResult ReadImage(Bitmap image, PaddleOcrAll engine)
    {
        byte[] pixels = RentPixels(image, out int stride);
        try
        {
            return engine.Run(pixels.AsSpan(0, stride * image.Height), image.Width, image.Height, stride, ImagePixelFormat.Bgr24);
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    private static byte[] RentPixels(Bitmap image, out int stride)
    {
        int width = image.Width, height = image.Height;
        int rowBytes = checked(width * 3);
        stride = checked(rowBytes + 3) & ~3;
        int length = checked(stride * height);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                if (data.Stride == rowBytes && stride == rowBytes)
                    Marshal.Copy(data.Scan0, pixels, 0, length);
                else
                {
                    // Normalize negative strides and exclude uninitialized GDI padding from the key.
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, rowBytes);
                        pixels.AsSpan(y * stride + rowBytes, stride - rowBytes).Clear();
                    }
                }
            }
            finally { image.UnlockBits(data); }
            return pixels;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(pixels);
            throw;
        }
    }

    private static Bitmap Scale(Bitmap screenshot, Rectangle crop, int gameHeight)
    {
        double scale = gameHeight < 900 ? 3 : gameHeight < 1800 ? 2 : 1;
        // 只缩放卡片区域，限制高分辨率和超宽屏下的临时位图，尤其是 32 位工作进程。
        double limit = Environment.Is64BitProcess ? 1440 : 960;
        scale = Math.Min(scale, limit / Math.Max(crop.Width, crop.Height));
        var result = new Bitmap(Math.Max(1, (int)Math.Round(crop.Width * scale)),
            Math.Max(1, (int)Math.Round(crop.Height * scale)), PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(screenshot, new Rectangle(0, 0, result.Width, result.Height), crop, GraphicsUnit.Pixel);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    // The original pass has finished. Produce both variants from the same BGR
    // luminance, overwriting the original with the thresholded pass.
    private static void PrepareTitles(byte[] pixels, byte[]? contrast, int width, int height, int stride)
    {
        for (int y = 0; y < height; y++)
        {
            int end = y * stride + width * 3;
            for (int i = y * stride; i < end; i += 3)
            {
                int luminance = (pixels[i + 2] * 299 + pixels[i + 1] * 587 + pixels[i] * 114) / 1000;
                if (contrast != null)
                    contrast[i] = contrast[i + 1] = contrast[i + 2] = (byte)(255 - Math.Clamp((luminance - 65) * 255 / 150, 0, 255));
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(luminance >= 150 ? 0 : 255);
            }
            if (contrast != null) contrast.AsSpan(end, stride - width * 3).Clear();
        }
    }
}
