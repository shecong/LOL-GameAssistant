using LOL_GameAssistant.Helper;

namespace LOL_GameAssistant.BaseViewForm;

public partial class RecentMatchRow
{
    internal const int ClassicRowHeight = 42;
    private bool _referenceLayout;
    private bool _workspaceLayout;
    private AntdUI.Label? _detailArrow;

    internal void UseReferenceLayout()
    {
        if (_referenceLayout) return;
        _referenceLayout = true;
        // Typography belongs to the layout mode, not its geometry. Reassigning a
        // Font raises FontChanged and recursively invalidates the row's layout.
        var modeFont = new Font(UiMetrics.FontFamily, 8F);
        var kdaFont = new Font(UiMetrics.FontFamily, 9F, FontStyle.Bold);
        var durationFont = new Font(UiMetrics.FontFamily, 7.5F);
        lblMode.Font = modeFont;
        lblKda.Font = kdaFont;
        lblDuration.Font = durationFont;
        lblChampion.TextMultiLine = lblMode.TextMultiLine = false;
        lblChampion.AutoEllipsis = lblMode.AutoEllipsis = true;
        Disposed += (_, _) => { modeFont.Dispose(); kdaFont.Dispose(); durationFont.Dispose(); };
        Height = WindowLayout.Px(this, ClassicRowHeight);
        Margin = new Padding(0, 0, 0, 3);
        _detailArrow = new AntdUI.Label
        {
            Text = "›",
            AutoSize = false,
            Cursor = Cursors.Hand,
            BackColor = Color.Transparent,
            Font = new Font(UiMetrics.FontFamily, 14F)
        };
        _detailArrow.Click += (_, _) => OpenDetail();
        Controls.Add(_detailArrow);
        LayoutRow();
    }

    internal void UseWorkspaceLayout()
    {
        UseReferenceLayout();
        _workspaceLayout = true;
        Height = 72;
        LayoutRow();
    }

    private void LayoutWorkspaceRow()
    {
        int w = ClientSize.Width, y = (ContentHeight - 30) / 2;
        bool date = w >= 600;
        picChampion.SetBounds(10, y, 30, 30);
        lblChampion.SetBounds(48, y, Math.Max(25, (int)(w * .27) - 52), 30);
        lblResult.SetBounds((int)(w * .27), y, (int)(w * .10), 30);
        lblKda.SetBounds((int)(w * .38), y, (int)(w * .18), 30);
        lblMode.Visible = true;
        lblMode.SetBounds((int)(w * .57), y, (int)(w * (date ? .17 : .22)), 30);
        lblDuration.SetBounds((int)(w * (date ? .75 : .81)), y, (int)(w * .10), 30);
        lblDate.Visible = date;
        lblDate.SetBounds((int)(w * .85), y, Math.Max(1, (int)(w * .15) - 20), 30);
        _detailArrow?.SetBounds(w - 18, y, 16, 30);
    }

    private void LayoutReferenceRow()
    {
        int Px(int value) => WindowLayout.Px(this, value);
        int right = ClientSize.Width - Px(8);
        lblResult.SetBounds(Px(8), Px(9), Px(34), Px(24));
        picChampion.SetBounds(Px(44), Px(7), Px(28), Px(28));
        bool narrow = right < Px(300);
        int kdaLeft = right - Px(narrow ? 108 : 124);
        lblChampion.SetBounds(Px(78), Px(1), Math.Max(1, kdaLeft - Px(82)), Px(20));
        lblMode.Visible = true;
        int modeRight = Honors.Labels.Count == 0 ? right - Px(12) : right - Px(128);
        lblMode.SetBounds(Px(78), Px(21), Math.Max(1, modeRight - Px(78)), Px(19));
        lblKda.SetBounds(kdaLeft, Px(1), Px(narrow ? 62 : 78), Px(20));
        lblDuration.SetBounds(right - Px(44), Px(1), Px(34), Px(20));
        lblDate.Visible = false;
        _detailArrow?.SetBounds(right - Px(10), Px(9), Px(16), Px(24));
        _honorBadges.SetBounds(ClientSize.Width - Px(132), Px(21), Px(112), Px(20));
    }
}
