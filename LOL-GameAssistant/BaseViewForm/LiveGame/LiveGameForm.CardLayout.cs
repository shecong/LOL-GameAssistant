using LOL_GameAssistant.Application.Matches;
using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm
{
    public partial class LiveGameForm
    {
        /// <summary>
        /// 按队伍面板的实际可用宽度重排卡片：在保持最小可读宽度的前提下自动增加列数。
        /// 滚动条和卡片外边距均纳入计算，避免临界宽度下第二张卡片错误换行。
        /// </summary>
        private bool _cardLayoutPosted;

        private void QueuePlayerCardLayout()
        {
            if (_changingTeams || _layingOutPlayerCards || _cardLayoutPosted ||
                DisplayLayout != LOL_GameAssistant.Domain.Settings.LiveGameLayout.Classic ||
                !IsHandleCreated || Disposing || !PageActivity.IsActive(this)) return;
            _cardLayoutPosted = true;
            BeginInvoke(() =>
            {
                _cardLayoutPosted = false;
                if (PageActivity.IsActive(this)) LayoutPlayerCards();
            });
        }

        protected override void SetVisibleCore(bool value)
        {
            long started = !value ? HistoryTiming.Start() : 0;
            try { base.SetVisibleCore(value); }
            finally { HistoryTiming.End(started, "ui", "roster-hide"); }
        }

        private void LayoutPlayerCards()
        {
            if (IsDisposed || _changingTeams || _layingOutPlayerCards || DisplayLayout != LOL_GameAssistant.Domain.Settings.LiveGameLayout.Classic) return;
            _layingOutPlayerCards = true;
            long started = HistoryTiming.Start();
            try
            {
                ResizePlayerCards(panelTeam1);
                ResizePlayerCards(panelTeam2);
            }
            finally
            {
                _layingOutPlayerCards = false;
                HistoryTiming.End(started, "ui", "classic-reflow");
            }
        }

        /// <summary>按队伍区域的可用空间调整玩家卡片。</summary>
        private void ResizePlayerCards(FlowLayoutPanel panel)
        {
            var cards = panel.Controls.OfType<LivePlayerForm>().ToList();
            if (cards.Count == 0 || panel.ClientSize.Width <= 0) return;

            int width = CalculatePlayerCardWidth(panel, cards.Count);
            int height = LivePlayerForm.ClassicHeightFor(panel, _classicVisibleRows);
            if (panel.FlowDirection == FlowDirection.LeftToRight && panel.WrapContents &&
                cards.All(c => c.ClassicVisibleRows == _classicVisibleRows &&
                    c.Width == width && c.Height == height && !panel.GetFlowBreak(c))) return;
            panel.SuspendLayout();
            try
            {
                panel.FlowDirection = FlowDirection.LeftToRight;
                panel.WrapContents = true;
                foreach (var card in cards)
                {
                    if (panel.GetFlowBreak(card)) panel.SetFlowBreak(card, false);
                    card.ClassicVisibleRows = _classicVisibleRows;
                    card.Size = new Size(width, height);
                }
            }
            finally
            {
                panel.ResumeLayout(true);
            }
        }

        /// <summary>计算玩家卡片在当前容器中的目标宽度。</summary>
        private static int CalculatePlayerCardWidth(FlowLayoutPanel panel, int cardCount)
        {
            int contentWidth = Math.Min(panel.ClientSize.Width, panel.Parent?.ClientSize.Width ?? panel.ClientSize.Width) - panel.Padding.Horizontal;
            int minimumWidth = WindowLayout.Px(panel, PlayerCardMinimumWidth);
            if (contentWidth <= 0) return minimumWidth;

            int margin = panel.Controls.OfType<LivePlayerForm>().Select(card => card.Margin.Horizontal)
                .DefaultIfEmpty(WindowLayout.Px(panel, PlayerCardHorizontalMargin)).Max();
            // InstallViewport 将系统滚动条放在父视口之外，不能再从视口宽度里扣一次。
            for (int columns = cardCount; columns >= 2; columns--)
            {
                int width = (contentWidth - columns * margin - 2) / columns;
                if (width >= minimumWidth) return Math.Min(WindowLayout.Px(panel, PlayerCardPreferredWidth), width);
            }

            // 单列时让卡片填充所在队列，避免旧逻辑在窗口变宽后仍停留在固定 450px。
            int singleColumnWidth = contentWidth - margin - 2;
            return Math.Max(1, Math.Min(WindowLayout.Px(panel, PlayerCardSingleColumnMaxWidth), singleColumnWidth));
        }
    }
}
