using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.GameData;
using Sdcb.SimdPaddleOCR;
using System.Buffers;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.GameData;

/// <summary>从游戏中央截图识别增幅；独立于窗口捕获，供离线截图验证。</summary>
internal static class AugmentImageRecognizer
{
    private static readonly int[] ThreeCenters = [310, 500, 690];
    private static readonly int[] FourCenters = [213, 404, 596, 787];
    private static readonly (int Top, int Height)[] FallbackBands = [(38, 8), (32, 10), (44, 10), (28, 10), (50, 10)];

    // Keep in sync with the DX11 capture region in native/GameOverlay/overlay.cpp.
    internal static Rectangle CaptureRegion(Size game) =>
        new(game.Width * 8 / 100, game.Height * 28 / 100, game.Width * 84 / 100, game.Height * 32 / 100);

    internal static AugmentScanResult Recognize(Bitmap screenshot, Size game, PaddleOcrAll engine,
        (int Id, string Name)[] names, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
                    if (Best(card)?.Score != 1) ReadBand(card, 15, 38, 7, titleOnly: true);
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
                if (Best(card, ids)?.Score == 1) break;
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
            Read(card, scaled);
            if (Best(card, excluded)?.Score == 1) return;
            if (!titleOnly)
            {
                using var contrast = PrepareTitle(scaled, binary: false);
                Read(card, contrast);
                if (Best(card, excluded)?.Score == 1) return;
            }
            using var threshold = PrepareTitle(scaled, binary: true);
            Read(card, threshold);
        }

        void Read(CardReading card, Bitmap image)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PaddleOcrResult reading = ReadImage(image, engine);
            cancellationToken.ThrowIfCancellationRequested();
            card.Readings.Add(reading.Text);
            string cardText = string.Join("\n", reading.Lines
                .Where(line => line.RecognitionScore >= 0.7f).Select(line => line.Text));
            var candidate = AugmentNameMatcher.MatchCard(cardText, names);
            if (candidate == null) return;
            card.Support[candidate.Id] = card.Support.GetValueOrDefault(candidate.Id) + 1;
            if (!card.Candidates.TryGetValue(candidate.Id, out var previous) || candidate.Score > previous.Score)
                card.Candidates[candidate.Id] = candidate;
        }

        static AugmentNameMatch[] Rank(CardReading card, HashSet<int>? excluded = null) => card.Candidates.Values
            .Where(match => excluded?.Contains(match.Id) != true).OrderByDescending(match => match.Score).Take(2).ToArray();
        static AugmentNameMatch? Best(CardReading card, HashSet<int>? excluded = null) => Rank(card, excluded).FirstOrDefault();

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
        internal Dictionary<int, AugmentNameMatch> Candidates { get; } = [];
        internal Dictionary<int, int> Support { get; } = [];
    }

    /// <summary>直接传递 BGR 像素，避免 PNG 编码及外部文件依赖。</summary>
    internal static PaddleOcrResult ReadImage(Bitmap image, PaddleOcrAll engine)
    {
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        byte[]? pixels = null;
        try
        {
            int stride = Math.Abs(data.Stride);
            int length = checked(stride * image.Height);
            pixels = ArrayPool<byte>.Shared.Rent(length);
            // Row copies also handle bitmaps whose storage uses a negative stride.
            for (int y = 0; y < image.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
            return engine.Run(pixels.AsSpan(0, length), image.Width, image.Height, stride, ImagePixelFormat.Bgr24);
        }
        finally
        {
            if (pixels != null) ArrayPool<byte>.Shared.Return(pixels);
            image.UnlockBits(data);
        }
    }

    private static Bitmap Scale(Bitmap screenshot, Rectangle crop, int gameHeight)
    {
        int scale = gameHeight < 900 ? 3 : 2;
        var result = new Bitmap(crop.Width * scale, crop.Height * scale, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(result);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(screenshot, new Rectangle(0, 0, result.Width, result.Height), crop, GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>调整标题图像的亮度或阈值，以减少背景对 OCR 的干扰。</summary>
    private static Bitmap PrepareTitle(Bitmap source, bool binary)
    {
        var result = source.Clone(new Rectangle(Point.Empty, source.Size), PixelFormat.Format24bppRgb);
        BitmapData data = result.LockBits(new Rectangle(Point.Empty, result.Size), ImageLockMode.ReadWrite,
            PixelFormat.Format24bppRgb);
        try
        {
            byte[] row = new byte[result.Width * 3];
            for (int y = 0; y < result.Height; y++)
            {
                IntPtr address = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(address, row, 0, row.Length);
                for (int x = 0; x < row.Length; x += 3)
                {
                    int luminance = (row[x + 2] * 299 + row[x + 1] * 587 + row[x] * 114) / 1000;
                    byte value = binary ? (byte)(luminance >= 150 ? 0 : 255)
                        : (byte)(255 - Math.Clamp((luminance - 65) * 255 / 150, 0, 255));
                    row[x] = row[x + 1] = row[x + 2] = value;
                }
                Marshal.Copy(row, 0, address, row.Length);
            }
        }
        finally { result.UnlockBits(data); }
        return result;
    }
}