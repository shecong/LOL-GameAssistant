using LOL_GameAssistant.Bootstrap;
using LOL_GameAssistant.Helper;
using PictureBox = AntdUI.Avatar;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class SettingForm
    {
        /// <summary>加载基础配置并同步到设置控件。</summary>
        private async Task LoadBase()
        {
            var names = AppCompositionRoot.ChampionCatalog.GetAll()
                .Select(champion => (object)champion.DisplayName).ToArray();
            setting_select_jyx.Items.AddRange(names);
            setting_select_xyx.Items.AddRange(names);
            _aramBenchPriority.Items.AddRange(names);
            RestoreSelectedChampions();
        }

        /// <summary>将保存的英雄名称通过应用目录转换为稳定的英雄 ID。</summary>
        private static List<int> ResolveChampionIds(IEnumerable<string> championNames) =>
            championNames
                .Select(AppCompositionRoot.ChampionCatalog.FindIdByDisplayName)
                .OfType<int>()
                .ToList();

        /// <summary>根据已保存的英雄配置恢复选择状态。</summary>
        private void RestoreSelectedChampions()
        {
            SetSelectedTexts(setting_select_jyx, _config.BanChampions);
            SetSelectedTexts(setting_select_xyx, _config.PickChampions);
            SetSelectedTexts(_aramBenchPriority, _config.AramBenchPriorityChampions);
        }

        /// <summary>提取多选控件中选中条目的文本。</summary>
        private static List<string> GetSelectedTexts(AntdUI.SelectMultiple select)
        {
            var result = new List<string>();
            try
            {
                foreach (var item in select.SelectedValue ?? Array.Empty<object>())
                {
                    string? text = item?.ToString();
                    if (!string.IsNullOrWhiteSpace(text)) result.Add(text);
                }
            }
            catch { }
            return result;
        }

        /// <summary>根据配置文本恢复多选控件的选择。</summary>
        private static void SetSelectedTexts(AntdUI.SelectMultiple select, List<string> texts)
        {
            if (texts.Count == 0) return;
            try
            {
                select.SelectedValue = texts.ToArray();
            }
            catch { }
        }

        /// <summary>
        /// 从共享字节缓存创建当前控件独占的图片。
        /// </summary>
        private async Task<Image?> GetChampionIconAsync(int championId)
        {
            try
            {
                var asset = await AppCompositionRoot.GameAssetService.GetChampionIconAsync(championId, _lifetime.Token);
                return DecodePreviewImage(asset?.Content);
            }
            catch { return null; }
        }

        internal static Image? DecodePreviewImage(byte[]? bytes)
        {
            if (bytes is not { Length: > 0 }) return null;
            using var stream = new MemoryStream(bytes);
            using var source = Image.FromStream(stream);
            return new Bitmap(source);
        }

        /// <summary>
        /// 更新禁用英雄头像预览
        /// </summary>
        private async Task UpdateBanPreviewAsync()
        {
            await UpdatePreviewPanelAsync(flow_ban_preview, setting_select_jyx, GetBanChampionIds());
        }

        /// <summary>
        /// 更新选用英雄头像预览
        /// </summary>
        private async Task UpdatePickPreviewAsync()
        {
            await UpdatePreviewPanelAsync(flow_pick_preview, setting_select_xyx, GetPickChampionIds());
        }

        /// <summary>
        /// 通用预览面板更新
        /// </summary>
        private async Task UpdatePreviewPanelAsync(FlowLayoutPanel panel, AntdUI.SelectMultiple select, List<int> championIds)
        {
            int revision = _previewRevisions.GetValueOrDefault(panel) + 1;
            _previewRevisions[panel] = revision;
            ControlLifetime.ClearAndDispose(panel);
            if (championIds.Count == 0) return;

            var tasks = championIds.Select(async id =>
            {
                var img = await GetChampionIconAsync(id);
                return (id, img);
            }).ToList();

            var results = await Task.WhenAll(tasks);
            if (IsDisposed || panel.IsDisposed || _previewRevisions.GetValueOrDefault(panel) != revision)
            {
                foreach (var (_, image) in results) image?.Dispose();
                return;
            }
            foreach (var (id, img) in results)
            {
                if (img == null) continue;
                var name = AppCompositionRoot.ChampionCatalog.GetDisplayName(id);
                if (string.IsNullOrWhiteSpace(name)) name = "?";
                var pic = new PictureBox
                {
                    Image = img,
                    Size = new Size(32, 32),
                    ImageFit = AntdUI.TFit.Fill,
                    Margin = new Padding(2)
                };
                pic.Disposed += (_, _) => pic.Image?.Dispose();
                toolTip1.SetToolTip(pic, name);
                panel.Controls.Add(pic);
            }
        }
    }
}
