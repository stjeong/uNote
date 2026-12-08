using System.Runtime.InteropServices;

namespace uNote;

[System.ComponentModel.DesignerCategory("Code")]
internal sealed class AboutForm : Form
{
    public AboutForm()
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
