using LOL_GameAssistant.Application.GameData;
using LOL_GameAssistant.Domain.MatchAnalysis;
using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LOL_GameAssistant.Infrastructure.GameData;

// 仅使用父进程重定向的匿名管道。消息头和结果有长度上限，画面逐行传输，不写磁盘。
internal static class GameOcrWorker
{
    internal const string Switch = "--game-ocr-worker";
    internal const string WorkerEnvironment = "SC_ASSISTANT_GAME_OCR_WORKER";

    // 子进程参数异常时只能退出。绝不能进入主窗口启动流程并通知现有助手退出。
    internal static bool TryRunWorker(string[] args, out int exitCode)
    {
        exitCode = 2;
        if (Environment.GetEnvironmentVariable(WorkerEnvironment) != "1" &&
            !args.Contains(Switch, StringComparer.OrdinalIgnoreCase)) return false;
        if (args is [Switch]) exitCode = Run();
        return true;
    }
    internal enum Operation { Warmup, Augments, ChatWidth }
    internal sealed record Label(int Id, string Name);
    internal sealed record Request(Operation Action, int Width = 0, int Height = 0, int GameWidth = 0,
        int GameHeight = 0, Label[]? Labels = null, string? Probe = null);
    internal sealed record Response(AugmentScanResult? Scan = null, GameChatLineWidths? Widths = null,
        string? Error = null, string? Detail = null);

    private const int MaxMessageBytes = 1024 * 1024;

    internal static void Write<T>(Stream stream, T value)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
        if (data.Length > MaxMessageBytes) throw new InvalidDataException("OCR 消息过大。");
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
        stream.Write(length);
        stream.Write(data);
    }

    internal static T Read<T>(Stream stream)
    {
        Span<byte> length = stackalloc byte[4];
        stream.ReadExactly(length);
        int size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is <= 0 or > MaxMessageBytes) throw new InvalidDataException("OCR 消息长度异常。");
        byte[] data = new byte[size];
        stream.ReadExactly(data);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("OCR 消息为空。");
    }

    internal static void Validate(Request request)
    {
        if (request.Action == Operation.Warmup) return;
        if (request.Width is < 1 or > 8192 || request.Height is < 1 or > 8192 ||
            (long)request.Width * request.Height > 8192L * 4320)
            throw new InvalidDataException("OCR 图像尺寸异常。");
        if (request.Action == Operation.Augments && request.GameWidth is >= 1 and <= 16384 &&
            request.GameHeight is >= 1 and <= 16384 && request.Labels is { Length: > 0 and <= 16384 }) return;
        if (request.Action == Operation.ChatWidth && request.Probe is { Length: > 0 and <= 512 }) return;
        throw new InvalidDataException("OCR 请求无效。");
    }

    // DX11 帧的最后一字节可能是 0。直接丢弃该字节，按原有 BGR24 管道协议逐行传输。
    internal static Action<Stream> PrepareOverlayWriter(GameOverlayPixels frame)
    {
        int width = frame.Size.Width, height = frame.Size.Height;
        if (width is < 1 or > 8192 || height is < 1 or > 8192 ||
            (long)width * height * 4 != frame.Bgrx.Length || frame.Bgrx.Length > NativeGameOverlayBridge.PixelCapacity)
            throw new AugmentScanException("[OCR-02] 游戏帧字节长度与尺寸不匹配，请重试。");
        // 在启动进程和发送请求头之前完成检查，防止子进程一直等待不完整的画面。
        return pipe =>
        {
            byte[] row = new byte[width * 3];
            int offset = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < row.Length; x += 3, offset += 4)
                {
                    row[x] = frame.Bgrx[offset];
                    row[x + 1] = frame.Bgrx[offset + 1];
                    row[x + 2] = frame.Bgrx[offset + 2];
                }
                pipe.Write(row);
            }
        };
    }

    internal static void TransferBitmap(Stream pipe, Bitmap image, bool sending)
    {
        // Both sides use packed BGR rows. Do not send scan-line padding or allocate a second full frame.
        byte[] row = new byte[checked(image.Width * 3)];
        int height = image.Height;
        var bits = image.LockBits(new Rectangle(Point.Empty, image.Size),
            sending ? ImageLockMode.ReadOnly : ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            if (bits.Scan0 == 0 || Math.Abs((long)bits.Stride) < row.Length)
                throw new InvalidDataException("OCR 位图行宽无效。");
            for (int i = 0; i < height; i++)
            {
                nint address = bits.Scan0 + i * bits.Stride;
                if (sending)
                {
                    Marshal.Copy(address, row, 0, row.Length);
                    pipe.Write(row);
                }
                else
                {
                    pipe.ReadExactly(row);
                    Marshal.Copy(row, 0, address, row.Length);
                }
            }
        }
        finally { image.UnlockBits(bits); }
    }

    internal static int Run()
    {
        try
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            using var input = new BufferedStream(Console.OpenStandardInput(), 65536);
            using var output = new BufferedStream(Console.OpenStandardOutput(), 65536);
            Console.SetOut(TextWriter.Null);
            using var engine = new AugmentOcrEngine();
            while (true)
            {
                Request request = Read<Request>(input);
                Validate(request);
                var response = ProcessRequest(request, input, engine);
                Write(output, response);
                output.Flush();
                if (response.Error != null) return 1;
            }
        }
        catch (EndOfStreamException) { return 0; } // The parent closed its input pipe.
        catch (Exception) { return 2; } // Never fall through to application startup.
    }

    private static Response ProcessRequest(Request request, Stream input, AugmentOcrEngine engine)
    {
        bool loading = false;
        try
        {
            using var image = request.Action == Operation.Warmup ? null :
                new Bitmap(request.Width, request.Height, PixelFormat.Format24bppRgb);
            if (image != null) TransferBitmap(input, image, sending: false);
            loading = true;
            var model = engine.GetOrCreate();
            loading = false;
            if (image == null) return new();
            if (request.Action == Operation.ChatWidth)
            {
                var lines = AugmentImageRecognizer.ReadImage(image, model).Lines
                    .Where(line => line.RecognitionScore >= .85f)
                    .OrderBy(line => Math.Min(Math.Min(line.Box.Y1, line.Box.Y2), Math.Min(line.Box.Y3, line.Box.Y4)))
                    .Select(line => line.Text).ToArray();
                // Only the measured widths leave the worker, never the text of game chat.
                return new(Widths: GameChatWidthCalibration.Measure(request.Probe!, lines));
            }
            var names = request.Labels!.Select(x => (x.Id, x.Name)).ToArray();
            return new(Scan: AugmentImageRecognizer.Recognize(image,
                new Size(request.GameWidth, request.GameHeight), model, names));
        }
        catch (Exception ex)
        {
            var cause = ex.GetBaseException();
            string error = loading ? "[OCR-03] 模型加载失败，请在下载中心校验并修复模型。"
                : "[OCR-04] 文字识别失败，请重试。";
            if (cause is OutOfMemoryException)
                error = Environment.Is64BitProcess ? "[OCR-04] 识别内存不足，请关闭其他程序后重试。"
                    : "[OCR-04] 32 位识别进程内存不足，请改用 x64 完整便携包。";
            return new(Error: error, Detail: $"{cause.GetType().Name} 0x{cause.HResult:X8} · {cause.StackTrace}");
        }
    }
}
