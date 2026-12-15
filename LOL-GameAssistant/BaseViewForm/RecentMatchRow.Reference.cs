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
        Disposed += (_, _) => { modeFont.Dispose(); kdaFont.Dispose(); durationFont.Dispose(); };
        Height = ClassicRowHeight;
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
        int right = ClientSize.Width - 8;
        lblResult.SetBounds(8, 9, 34, 24);
        picChampion.SetBounds(44, 7, 28, 28);
        lblChampion.SetBounds(78, 1, Math.Max(20, right - 206), 20);
        lblMode.Visible = true;
        lblMode.SetBounds(78, 21, lblChampion.Width, 19);
        lblKda.SetBounds(right - 124, 1, 78, 20);
        lblDuration.SetBounds(right - 44, 1, 34, 20);
        lblDate.Visible = false;
        _detailArrow?.SetBounds(right - 10, 9, 16, 24);
    }
}