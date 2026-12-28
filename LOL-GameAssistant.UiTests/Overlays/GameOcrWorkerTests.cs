using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Infrastructure.GameData;
using System.Drawing.Imaging;
using Xunit;

namespace LOL_GameAssistant.UiTests;

public sealed class GameOcrWorkerTests
{
    [Fact]
    public void AFramePreservesOddWidthRowsAndDoesNotConsumeTheNextRequest()
    {
        using var pipe = new MemoryStream();
        using var frame = new Bitmap(7, 3, PixelFormat.Format32bppRgb);
        frame.SetPixel(6, 0, Color.Red);
        frame.SetPixel(0, 2, Color.Blue);
        var request = new GameOcrWorker.Request(GameOcrWorker.Operation.Augments, 7, 3, 10, 8,
            [new(1001, "增幅一")]);
        GameOcrWorker.Write(pipe, request);
        GameOcrWorker.TransferBitmap(pipe, frame, sending: true);
        GameOcrWorker.Write(pipe, new GameOcrWorker.Request(GameOcrWorker.Operation.Warmup));
        pipe.Position = 0;
        var received = GameOcrWorker.Read<GameOcrWorker.Request>(pipe);
        GameOcrWorker.Validate(received);
        Assert.Equal("增幅一", Assert.Single(received.Labels!).Name);
        using var image = new Bitmap(received.Width, received.Height, PixelFormat.Format24bppRgb);
        GameOcrWorker.TransferBitmap(pipe, image, sending: false);
        Assert.Equal(Color.Red.ToArgb(), image.GetPixel(6, 0).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), image.GetPixel(0, 2).ToArgb());
        Assert.Equal(GameOcrWorker.Operation.Warmup, GameOcrWorker.Read<GameOcrWorker.Request>(pipe).Action);
    }

    [Fact]
    public void IncompleteOrOversizeResponsesCannotBeUsedAsScanResults()
    {
        using var truncated = new MemoryStream([10, 0, 0, 0, 123, 125]);
        Assert.Throws<EndOfStreamException>(() => GameOcrWorker.Read<GameOcrWorker.Response>(truncated));
        using var oversized = new MemoryStream([255, 255, 255, 127]);
        Assert.Throws<InvalidDataException>(() => GameOcrWorker.Read<GameOcrWorker.Response>(oversized));
        Assert.Throws<InvalidDataException>(() => GameOcrWorker.Validate(
            new(GameOcrWorker.Operation.Augments, int.MaxValue, 800, 1000, 900, [new(1001, "增幅")])));
    }

    [Fact]
    public void ReplyIncludesReviewCandidatesAndCardPositions()
    {
        using var pipe = new MemoryStream();
        var scan = new AugmentScanResult([1001], "已识别")
        {
            Cards = [new(1, 1001, "候选文字", [new(1001, .92)])]
        };
        GameOcrWorker.Write(pipe, new GameOcrWorker.Response(Scan: scan));
        pipe.Position = 0;
        var received = GameOcrWorker.Read<GameOcrWorker.Response>(pipe);
        var card = Assert.Single(received.Scan!.Cards);
        Assert.Equal(1, card.Position);
        Assert.Equal("候选文字", card.Text);
        Assert.Equal(.92, Assert.Single(card.Candidates).MatchScore);
    }
}
