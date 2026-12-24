using LOL_GameAssistant.Application.ClientFeatures;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

internal sealed class ReplayManagerForm : BorderlessAntdWindow
{
    internal ReplayManagerForm(long gameId, IClientFeatureService features)
    {
        Text = $"对局回放 · {gameId}";
        Size = new Size(570, 300);
        MinimumSize = new Size(450, 250);
        StartPosition = FormStartPosition.CenterParent;
        Controls.Add(new ReplayDownloadControl(gameId, features) { Padding = new Padding(16) });
        AntdWindowChrome.AddHeader(this);
        UiTheme.Apply(this);
    }
}
