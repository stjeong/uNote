using System.Runtime.InteropServices;

namespace uNote;

[System.ComponentModel.DesignerCategory("Code")]
internal sealed class AboutForm : Form
{
    /// <param name="openFolder">Shows the folder that the file with the given path is in.</param>
    public AboutForm(Action<string> openFolder)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "uNote 정보";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(24, 20, 24, 16);

        // Everything is sized by its content, so the layout follows the font when the DPI changes.
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var name = new Label
        {
            Text = "uNote",
            AutoSize = true,
            Font = new Font(Font.FontFamily, Font.SizeInPoints * 1.8f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 8),
        };
        var ok = new Button
        {
            Text = "확인",
            DialogResult = DialogResult.OK,
            AutoSize = true,
            Padding = new Padding(16, 2, 16, 2),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 16, 0, 0),
        };

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        layout.Controls.Add(name);
        layout.Controls.Add(Line($"버전 {Version}"));
        layout.Controls.Add(Line("텍스트 파일과 Markdown 파일을 탭으로 여는 편집기"));
        layout.Controls.Add(Line(RuntimeInformation.FrameworkDescription));
        if (Environment.ProcessPath is { } program)
        {
            // The path of the program, looking like a link: a click shows its folder. A read-only text box,
            // as wide as the lines above and no wider: a long path is scrolled in it, and can be copied.
            var path = new TextBox
            {
                Text = program,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                TabStop = false,
                Width = 10,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(3, 0, 0, 4), // in line with the text of the labels
                Cursor = Cursors.Hand,
                Font = new Font(Font, FontStyle.Underline),
                // A read-only box only takes a text color once its background is set too.
                BackColor = BackColor,
                ForeColor = Theme.Pick(Color.FromArgb(0, 102, 204), Color.FromArgb(108, 182, 255)),
            };
            path.MouseUp += (_, e) =>
            {
                // Not after dragging over the text to select it.
                if (e.Button == MouseButtons.Left && path.SelectionLength == 0)
                    openFolder(program);
            };
            layout.Controls.Add(path);
        }
        layout.Controls.Add(ok);
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = ok;
    }

    public static string Version
    {
        get
        {
            // The product version can carry a "+commit" suffix.
            string version = Application.ProductVersion;
            int plus = version.IndexOf('+');
            return plus < 0 ? version : version[..plus];
        }
    }

    private static Label Line(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 0, 48, 4) };
}
