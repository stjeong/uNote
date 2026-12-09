using System.Text;

namespace uNote;

/// <summary>
/// The find window. It stays open next to the main window and works on its current tab: on the text
/// of an editor, with replacing, or on the bytes of a hex dump, in the encoding chosen.
/// </summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class FindForm : Form
{
    private readonly Func<object?> _target;
    private readonly TextBox _findBox = new() { Width = 280, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly TextBox _replaceBox = new() { Width = 280, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Label _replaceLabel = NewLabel("바꿀 내용(&I):");
    private readonly CheckBox _matchCase = new() { Text = "대/소문자 구분(&C)", AutoSize = true };
    private readonly CheckBox _wholeWord = new() { Text = "단어 단위로(&W)", AutoSize = true };
    private readonly RadioButton _ascii = new() { Text = "ASCII", AutoSize = true };
    private readonly RadioButton _utf8 = new() { Text = "UTF-8", AutoSize = true, Checked = true };
    private readonly RadioButton _utf16 = new() { Text = "UTF-16", AutoSize = true };
    private readonly Label _encodingLabel = NewLabel("인코딩:");
    private readonly FlowLayoutPanel _encodings = new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        Margin = Padding.Empty,
    };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText };
    private readonly Button _replace;
    private readonly Button _replaceAll;
    private CancellationTokenSource? _search;

    /// <param name="target">
    /// Gives what the current tab can search: an <see cref="EditorBox"/>, a <see cref="HexPage"/>, or null.
    /// </param>
    public FindForm(Func<object?> target)
    {
        _target = target;

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.Manual;
        Padding = new Padding(12);

        // Everything is sized by its content, so the layout follows the font when the DPI changes.
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        Button findNext = NewButton("다음 찾기(&F)", () => Find(backward: false));
        Button findPrevious = NewButton("이전 찾기(&P)", () => Find(backward: true));
        _replace = NewButton("바꾸기(&R)", Replace);
        _replaceAll = NewButton("모두 바꾸기(&A)", ReplaceAll);
        Button close = NewButton("닫기", Hide);
        _encodings.Controls.AddRange(new Control[] { _ascii, _utf8, _utf16 });

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 6,
            Dock = DockStyle.Fill,
        };
        for (int column = 0; column < 3; column++)
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 6; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(NewLabel("찾을 내용(&N):"), 0, 0);
        layout.Controls.Add(_findBox, 1, 0);
        layout.Controls.Add(findNext, 2, 0);
        layout.Controls.Add(_replaceLabel, 0, 1);
        layout.Controls.Add(_replaceBox, 1, 1);
        layout.Controls.Add(findPrevious, 2, 1);
        layout.Controls.Add(_matchCase, 1, 2);
        layout.Controls.Add(_replace, 2, 2);
        layout.Controls.Add(_wholeWord, 1, 3);
        layout.Controls.Add(_replaceAll, 2, 3);
        layout.Controls.Add(_encodingLabel, 0, 4);
        layout.Controls.Add(_encodings, 1, 4);
        layout.Controls.Add(_status, 0, 5);
        layout.SetColumnSpan(_status, 2);
        layout.Controls.Add(close, 2, 5);
        Controls.Add(layout);

        AcceptButton = findNext;
        _findBox.TextChanged += (_, _) => _status.Text = "";
        SetMode(hex: false);
    }

    private RichTextBoxFinds Options =>
        (_matchCase.Checked ? RichTextBoxFinds.MatchCase : RichTextBoxFinds.None) |
        (_wholeWord.Checked ? RichTextBoxFinds.WholeWord : RichTextBoxFinds.None);

    /// <summary>Whether there is something to look for.</summary>
    public bool HasText => _findBox.TextLength > 0;

    /// <summary>Shows what applies to the kind of tab: replacing for text, the encoding for a hex dump.</summary>
    private void SetMode(bool hex)
    {
        Text = hex ? "찾기" : "찾기 및 바꾸기";
        _replaceLabel.Visible = _replaceBox.Visible = _replace.Visible = _replaceAll.Visible = !hex;
        _wholeWord.Visible = !hex;
        _encodingLabel.Visible = _encodings.Visible = hex;
    }

    /// <summary>Shows the window for the current tab. Text selected in an editor becomes the text to find.</summary>
    public void Open(Form owner)
    {
        object? target = _target();
        SetMode(target is HexPage);

        if (target is EditorBox editor)
        {
            string selection = editor.SelectedText;
            if (selection.Length > 0 && !selection.Contains('\n') && !selection.Contains('\r'))
                _findBox.Text = selection;
        }

        if (!Visible)
        {
            // Near the top right corner of the main window, where it covers little of the content.
            Rectangle area = owner.RectangleToScreen(owner.ClientRectangle);
            Size size = GetPreferredSize(Size.Empty);
            Location = new Point(Math.Max(area.Left, area.Right - size.Width - 40 * DeviceDpi / 96),
                                 area.Top + 80 * DeviceDpi / 96);
            Show(owner);
        }

        Activate();
        _status.Text = "";
        _findBox.Focus();
        _findBox.SelectAll();
    }

    /// <summary>Finds the next or previous occurrence in the current tab.</summary>
    public void Find(bool backward)
    {
        object? target = Target();
        if (!HasText)
            return;

        if (target is EditorBox editor)
            _status.Text = editor.FindNext(_findBox.Text, Options, backward) ? "" : "찾는 내용이 없습니다.";
        else if (target is HexPage page)
            FindBytes(page, backward);
    }

    private async void FindBytes(HexPage page, bool backward)
    {
        // One search at a time: a large file takes a while.
        if (_search is not null)
            return;

        byte[] lower, upper;
        try
        {
            Encoding encoding = _ascii.Checked
                ? Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                : _utf16.Checked ? new UnicodeEncoding(false, false, true) : new UTF8Encoding(false, true);
            string text = _findBox.Text;
            lower = upper = encoding.GetBytes(text);
            if (!_matchCase.Checked)
            {
                byte[] low = encoding.GetBytes(text.ToLowerInvariant());
                byte[] up = encoding.GetBytes(text.ToUpperInvariant());
                if (low.Length == lower.Length && up.Length == lower.Length)
                {
                    lower = low;
                    upper = up;
                }
            }
        }
        catch (EncoderFallbackException)
        {
            _status.Text = _ascii.Checked ? "ASCII로 나타낼 수 없는 문자가 있습니다." : "인코딩할 수 없는 문자가 있습니다.";
            return;
        }

        page.ShowDump();
        var search = new CancellationTokenSource();
        _search = search;
        _status.Text = "찾는 중...";
        try
        {
            long found = await page.View.FindAsync(lower, upper, backward, search.Token);
            _status.Text = found < 0 ? "찾는 내용이 없습니다." : $"오프셋 {found:X8}h";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "찾기를 취소했습니다.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            _search = null;
            search.Dispose();
        }
    }

    private void Replace()
    {
        if (Target() is not EditorBox editor || !HasText)
            return;

        // The first click only finds; the next one replaces what was found.
        if (editor.SelectionMatches(_findBox.Text, Options))
            editor.SelectedText = _replaceBox.Text;
        Find(backward: false);
    }

    private void ReplaceAll()
    {
        if (Target() is not EditorBox editor || !HasText)
            return;

        int count = editor.ReplaceAll(_findBox.Text, _replaceBox.Text, Options);
        _status.Text = count == 0 ? "찾는 내용이 없습니다." : $"{count:N0}개를 바꿨습니다.";
    }

    /// <summary>What the current tab can search. The window follows a change of tab.</summary>
    private object? Target()
    {
        object? target = _target();
        if (target is null)
            _status.Text = "이 탭에서는 사용할 수 없습니다.";
        else
            SetMode(target is HexPage);
        return target;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                // Stops a running search first.
                if (_search is not null)
                    _search.Cancel();
                else
                    Hide();
                return true;
            case Keys.F3:
                Find(backward: false);
                return true;
            case Keys.Shift | Keys.F3:
                Find(backward: true);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
            _search?.Cancel();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closed by the user: kept for the next time, with what was typed.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    private static Label NewLabel(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) };

    private static Button NewButton(string text, Action action)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Padding = new Padding(8, 1, 8, 1),
            Margin = new Padding(8, 2, 0, 2),
        };
        button.Click += (_, _) => action();
        return button;
    }
}
