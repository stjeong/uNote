namespace uNote;

/// <summary>Asks for the fonts of the editors: one for the text, one for Hangul, and the size.</summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class FontForm : Form
{
    private const string Automatic = "(자동)";

    private readonly ComboBox _western = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Anchor = AnchorStyles.Left };
    private readonly ComboBox _hangul = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Anchor = AnchorStyles.Left };
    private readonly NumericUpDown _size = new()
    {
        Minimum = (decimal)EditorFont.MinSize,
        Maximum = (decimal)EditorFont.MaxSize,
        DecimalPlaces = 0,
        Width = 70,
        Anchor = AnchorStyles.Left,
    };
    private readonly Label _westernSample = new() { Text = "The quick brown fox 0123456789 {}[]();", AutoSize = true, Margin = new Padding(6, 6, 6, 0) };
    private readonly Label _hangulSample = new() { Text = "다람쥐 헌 쳇바퀴에 타고파 가나다라", AutoSize = true, Margin = new Padding(6, 2, 6, 6) };

    public FontForm()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "글꼴";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(16, 14, 16, 12);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        // The font that is chosen stays in the list even if it is not installed (any more).
        List<string> western = EditorFont.AllFonts();
        if (!western.Contains(EditorFont.Western, StringComparer.OrdinalIgnoreCase))
            western.Insert(0, EditorFont.Western);
        _western.Items.AddRange(western.ToArray<object>());
        _western.SelectedIndex = Math.Max(0, western.FindIndex(name => name.Equals(EditorFont.Western, StringComparison.OrdinalIgnoreCase)));

        List<string> hangul = EditorFont.HangulFonts();
        if (EditorFont.Hangul.Length > 0 && !hangul.Contains(EditorFont.Hangul, StringComparer.OrdinalIgnoreCase))
            hangul.Insert(0, EditorFont.Hangul);
        hangul.Insert(0, Automatic);
        _hangul.Items.AddRange(hangul.ToArray<object>());
        _hangul.SelectedIndex = EditorFont.Hangul.Length == 0 ? 0
            : Math.Max(0, hangul.FindIndex(name => name.Equals(EditorFont.Hangul, StringComparison.OrdinalIgnoreCase)));

        _size.Value = Math.Clamp((decimal)Math.Round(EditorFont.Size), _size.Minimum, _size.Maximum);

        // The samples keep their place whatever the size: a tall font is cut off, the window does not grow.
        var samples = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BorderStyle = BorderStyle.FixedSingle,
            Height = 96,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(3, 10, 3, 0),
        };
        samples.Controls.Add(_westernSample);
        samples.Controls.Add(_hangulSample);

        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        var reset = new Button { Text = "기본값(&D)", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        reset.Click += (_, _) =>
        {
            int index = _western.FindStringExact(EditorFont.DefaultWestern);
            if (index >= 0)
                _western.SelectedIndex = index;
            _hangul.SelectedIndex = 0;
            _size.Value = (decimal)EditorFont.DefaultSize;
        };
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 12, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(reset);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        layout.Controls.Add(Caption("영문 글꼴(&E):"), 0, 0);
        layout.Controls.Add(_western, 1, 0);
        layout.Controls.Add(Caption("한글 글꼴(&H):"), 0, 1);
        layout.Controls.Add(_hangul, 1, 1);
        layout.Controls.Add(Caption("크기(&S):"), 0, 2);
        layout.Controls.Add(_size, 1, 2);
        layout.Controls.Add(samples, 0, 3);
        layout.SetColumnSpan(samples, 2);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;

        _western.SelectedIndexChanged += (_, _) => ShowSamples();
        _hangul.SelectedIndexChanged += (_, _) => ShowSamples();
        _size.ValueChanged += (_, _) => ShowSamples();
        ShowSamples();
    }

    public string Western => _western.SelectedItem as string ?? EditorFont.DefaultWestern;

    /// <summary>Empty for the automatic choice.</summary>
    public string Hangul => _hangul.SelectedIndex <= 0 ? "" : _hangul.SelectedItem as string ?? "";

    public float Points => (float)_size.Value;

    private Font? _westernFont, _hangulFont;

    private void ShowSamples()
    {
        Font? oldWestern = _westernFont, oldHangul = _hangulFont;
        _westernSample.Font = _westernFont = new Font(Western, Points);
        _hangulSample.Font = _hangulFont = new Font(Hangul.Length > 0 ? Hangul : EditorFont.SystemHangul, Points);
        oldWestern?.Dispose();
        oldHangul?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _westernFont?.Dispose();
            _hangulFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) };
}
