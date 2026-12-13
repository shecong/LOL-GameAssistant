using LOL_GameAssistant.Infrastructure.Skins;
using System.Text.Json;
using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(PackAudit.Root)!, "settings.json")));
if (args.Contains("--rollback"))
{
    PackAudit.Rollback();
    return;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
string? hero = args.FirstOrDefault(x => !x.StartsWith("--"));
Console.WriteLine(PackAudit.Run(settings.RootElement.GetProperty("CslolGamePath").GetString()!,
    Console.WriteLine, null, stop.Token, args.Contains("--force"), hero, publish: args.Contains("--publish")));
