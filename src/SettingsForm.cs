namespace uNote;

/// <summary>The settings of the program: whether Explorer offers it for text files, and whether the editors keep the input method at half width.</summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class SettingsForm : Form
{
    private readonly CheckBox _associate = new()
    {
        Text = "탐색기에서 텍스트 파일의 연결 프로그램으로 등록(&R)",
        AutoSize = true,
        Margin = new Padding(3, 3, 3, 2),
    };

    private readonly CheckBox _noFullWidth = new()
    {
        Text = "전각 문자 사용 안함(&F)",
        AutoSize = true,
        Margin = new Padding(3, 12, 3, 2),
    };

    public SettingsForm()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(16, 14, 16, 12);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _associate.Checked = FileAssociation.IsRegistered;
        var note = new Label
        {
            Text = $"대상: {string.Join(", ", FileAssociation.Extensions)}\n" +
                   "탐색기의 \"연결 프로그램\"에서 uNote를 고를 수 있게 됩니다.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(21, 0, 3, 3),
        };

        _noFullWidth.Checked = Options.NoFullWidth;
        var widthNote = new Label
        {
            Text = "편집기에서 입력기가 전자(전각)로 바뀌면 반자로 되돌립니다.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(21, 0, 3, 3),
        };

        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 14, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        layout.Controls.Add(_associate, 0, 0);
        layout.Controls.Add(note, 0, 1);
        layout.Controls.Add(_noFullWidth, 0, 2);
        layout.Controls.Add(widthNote, 0, 3);
        layout.Controls.Add(buttons, 0, 4);
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    /// <summary>Whether the program is to be registered for text files.</summary>
    public bool Associate => _associate.Checked;

    /// <summary>Whether the editors are to put the input method back to half width.</summary>
    public bool NoFullWidth => _noFullWidth.Checked;
}
