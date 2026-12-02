namespace LOL_GameAssistant.Infrastructure.Pengu;

internal sealed class PenguLoaderConflictException(string debugger, string selectedCore, bool enabling)
    : InvalidOperationException(CreateMessage(debugger, selectedCore, enabling))
{
    internal const string Summary = "客户端加载入口已被占用";

    private static string CreateMessage(string debugger, string selectedCore, bool enabling)
    {
        string? registeredCore = PenguLoaderActivation.GetRegisteredCorePath(debugger);
        string owner = registeredCore is null ? "占用方：未知程序" : $"已注册的 Loader：\n{registeredCore}";
        string release = registeredCore is null
            ? "请在占用该入口的程序中关闭客户端加载。"
            : "请在已注册的 Loader 中关闭客户端加载。";
        string next = enabling ? "然后回到助手点击「激活客户端加载」，再重启 LOL 客户端。" : "重启 LOL 客户端后生效。";
        return $"{Summary}。\n\n{owner}\n\n助手选用的 Loader：\n{selectedCore}\n\n{release}\n{next}";
    }
}
