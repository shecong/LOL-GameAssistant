using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        /// <summary>创建快捷喊话配置区域。</summary>
        private Control CreateShoutSegment()
        {
            _quickShoutForm = new QuickShoutForm(AppCompositionRoot.QuickShoutService,
                (phrase, sendToAll, useClipboard, perCharacter, interval) =>
                    Program.GameMain.SendQuickShoutToGameAsync(phrase, sendToAll, useClipboard,
                        perCharacter, interval),
                (phrases, sendToAll, useClipboard, perCharacter, interval) =>
                    Program.GameMain.SendQuickShoutBatchToGameAsync(phrases, sendToAll, useClipboard,
                        perCharacter, interval),
                () => Program.GameMain.TestGameChatOpenAsync(),
                SaveShoutSettings, PersistValue, _calibrateGameChatWidth);
            _quickShoutForm.LoadSettings(_settingsStore.Load());
            return _quickShoutForm;
        }

        /// <summary>从配置的喊话文案中随机选择并发送到游戏。</summary>
        public Task SendRandomQuickShoutToGameAsync(bool custom) =>
            ((QuickShoutForm)EnsureSettingsSegment(3)).SendRandomToGameAsync(custom);

        /// <summary>将当前选中的喊话文案发送到游戏。</summary>
        public Task SendSelectedQuickShoutToGameAsync() =>
            ((QuickShoutForm)EnsureSettingsSegment(3)).SendSelectedBatchToGameAsync();

        /// <summary>保存快捷喊话界面当前选项。</summary>
        private void SaveShoutSettings()
        {
            if (_isLoading || _quickShoutForm is null) return;
            _config = _settingsStore.Update(settings =>
            {
                _quickShoutForm.WriteSettings(settings);
                if (WindowHoldController.HasGameHotkeyConflict(settings))
                    throw new InvalidOperationException("已启用的喊话、KDA 快捷键不能重复或与按住置顶键、对局面板快捷键相同。");
            });
            RefreshFeatureSwitchboard();
            Program.GameMain?.ConfigureQuickShoutHotkeys(_config);
        }
    }
}
