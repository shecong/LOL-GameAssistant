namespace LOL_GameAssistant.BaseViewForm;

internal static class ClientToolControls
{
    /// <summary>创建统一布局的工具卡片容器。</summary>
    internal static AntdUI.Panel Card(string title, int height, out FlowLayoutPanel body)
    {
        var card = new AntdUI.Panel { Height = height, Dock = DockStyle.Fill, Padding = new Padding(12), Radius = 10, BorderWidth = 1 };
        body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = false,
            Padding = new Padding(0, 5, 0, 0),
            WrapContents = true
        };
        FlowLayoutPanel cardBody = body;
        cardBody.SizeChanged += (_, _) =>
        {
            foreach (Control child in cardBody.Controls)
                if (child is AntdUI.Panel) child.Width = Math.Max(280, cardBody.ClientSize.Width - 16);
            int required = cardBody.GetPreferredSize(new Size(Math.Max(1, cardBody.ClientSize.Width), 0)).Height + 64;
            if (card.Height != required) card.Height = required;
        };
        card.SizeChanged += (_, _) =>
        {
            if (card.Parent is TableLayoutPanel table && card.Visible)
            {
                int row = table.GetRow(card);
                if (row >= 0 && row < table.RowStyles.Count)
                    table.RowStyles[row].Height = card.Height + 12;
            }
        };
        card.Controls.Add(body);
        card.Controls.Add(Title(title));
        return card;
    }

    /// <summary>创建工具区域的标题控件。</summary>
    internal static AntdUI.Label Title(string text) => new()
    {
        Dock = DockStyle.Top,
        Height = 30,
        Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
        Text = text,
        TextAlign = ContentAlignment.MiddleLeft
    };

    /// <summary>创建工具区域使用的输入控件。</summary>
    internal static AntdUI.Input Input(string placeholder, int width, string text = "") => new()
    {
        Width = width,
        Height = 32,
        Text = text,
        PlaceholderText = placeholder,
        Margin = new Padding(4)
    };

    /// <summary>选择当前业务流程所需的条目。</summary>
    internal static AntdUI.Select CreateSelect(int width) => new() { Width = width, Height = 32, Margin = new Padding(4) };

    /// <summary>向选择控件追加候选项。</summary>
    internal static void AddSelectItems(AntdUI.Select select, params string[] items) => select.Items.AddRange(items.Cast<object>().ToArray());

    /// <summary>创建输入字段对应的说明标签。</summary>
    internal static AntdUI.Label FieldLabel(string value) => new()
    {
        AutoSize = true,
        Padding = new Padding(5, 8, 2, 0),
        Text = value
    };

    /// <summary>创建次要说明文本控件。</summary>
    internal static AntdUI.Label Caption(string value, int width) => new()
    {
        Width = width,
        Height = 42,
        ForeColor = Color.DimGray,
        Text = value,
        TextAlign = ContentAlignment.MiddleLeft
    };

    /// <summary>创建工具操作按钮并设置显示文本。</summary>
    internal static AntdUI.Button Button(string text, EventHandler click)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            AutoSize = true,
            Height = 32,
            Margin = new Padding(4),
            Padding = new Padding(9, 2, 9, 2)
        };
        button.Click += click;
        return button;
    }

}
