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
            RowCount = 8,
            Dock = DockStyle.Fill,
        };
        for (int column = 0; column < 3; column++)
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 8; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // The buttons are a column of their own, so that rows hidden on the left leave no gaps in it.
        var buttons = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = Padding.Empty,
        };
        buttons.Controls.AddRange(new Control[] { findNext, findPrevious, _replace, _replaceAll, close });

        // For an editor the text box has a label; for a hex dump, the radio button that chooses it.
        var findCaption = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
        };
        findCaption.Controls.Add(_findLabel);
        findCaption.Controls.Add(_textSource);

        layout.Controls.Add(findCaption, 0, 0);
        layout.Controls.Add(_findBox, 1, 0);
        layout.Controls.Add(_bytes, 1, 1);
        layout.Controls.Add(_hexSource, 0, 2);
        layout.Controls.Add(_hexBox, 1, 2);
        layout.Controls.Add(_replaceLabel, 0, 3);
        layout.Controls.Add(_replaceBox, 1, 3);
        layout.Controls.Add(_matchCase, 1, 4);
        layout.Controls.Add(_wholeWord, 1, 5);
        layout.Controls.Add(_encodingLabel, 0, 6);
        layout.Controls.Add(_encodings, 1, 6);
        layout.Controls.Add(_status, 0, 7);
        layout.SetColumnSpan(_status, 2);
        layout.Controls.Add(buttons, 2, 0);
        layout.SetRowSpan(buttons, 8);
        Controls.Add(layout);

        AcceptButton = findNext;
        _findBox.TextChanged += (_, _) =>
        {
            _status.Text = "";
            ShowBytes();
        };
        _hexBox.TextChanged += (_, _) => _status.Text = "";

        // The two radio buttons have different parents, so each is told about the other.
        _textSource.CheckedChanged += (_, _) =>
        {
            _hexSource.Checked = !_textSource.Checked;
            ApplySource();
        };
        _hexSource.CheckedChanged += (_, _) => _textSource.Checked = !_hexSource.Checked;

        // Typing into a box chooses it.
        _findBox.Enter += (_, _) => _textSource.Checked = true;
        _hexBox.Enter += (_, _) => _hexSource.Checked = true;
        foreach (RadioButton encoding in new[] { _ascii, _utf8, _utf16 })
            encoding.CheckedChanged += (_, _) => ShowBytes();
        _findBox.SizeChanged += (_, _) => LimitBytes();
        LimitBytes();
        SetMode(hex: false);
    }

    // What a hex dump is searched for: the text, encoded, or the bytes typed as hex digits.
    private readonly Label _findLabel = NewLabel("찾을 내용(&N):");
    private readonly RadioButton _textSource = new() { Text = "텍스트(&N):", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 6, 0) };
    private readonly RadioButton _hexSource = new() { Text = "HEX 덤프(&X):", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) };
    private readonly TextBox _hexBox = new()
    {
        Width = 280,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Font = new Font("Consolas", 9f),
        CharacterCasing = CharacterCasing.Upper,
    };
    private bool _hexMode;

    /// <summary>Whether the bytes typed as hex digits are what is searched for.</summary>
    private bool HexSource => _hexMode && _hexSource.Checked;

    /// <summary>Case and encoding only apply to text.</summary>
    private void ApplySource()
    {
        _matchCase.Enabled = _encodings.Enabled = _encodingLabel.Enabled = !HexSource;
    }

    /// <summary>
    /// The bytes written as hex digits: "4D 5A", "4D5A" or "0x4D, 0x5A". Null if that is not what the text is.
    /// </summary>
    private static byte[]? ParseHex(string text)
    {
        var digits = new StringBuilder(text.Length);
        foreach (char c in text.Replace("0X", "", StringComparison.OrdinalIgnoreCase))
        {
            if (char.IsWhiteSpace(c) || c is ',' or '-')
                continue;
            if (!char.IsAsciiHexDigit(c))
                return null;
            digits.Append(c);
        }
        return digits.Length == 0 || digits.Length % 2 != 0 ? null : Convert.FromHexString(digits.ToString());
    }

    /// <summary>The line of bytes wraps at the width of the text box, and shows four lines at most.</summary>
    private void LimitBytes()
    {
        _bytes.MaximumSize = new Size(_findBox.Width, _bytes.Font.Height * 4);
    }

    // The bytes that the text to find stands for in the chosen encoding, as hex. Only for a hex dump.
    private readonly Label _bytes = new()
    {
        AutoSize = true,
        AutoEllipsis = true,
        Anchor = AnchorStyles.Left,
        Font = new Font("Consolas", 9f),
        ForeColor = SystemColors.GrayText,
        UseMnemonic = false,
    };

    private Encoding SelectedEncoding() =>
        _ascii.Checked ? Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        : _utf16.Checked ? new UnicodeEncoding(false, false, true)
        : new UTF8Encoding(false, true);

    private void ShowBytes()
    {
        try
        {
            _bytes.Text = BitConverter.ToString(SelectedEncoding().GetBytes(_findBox.Text)).Replace('-', ' ');
        }
        catch (EncoderFallbackException)
        {
            _bytes.Text = _ascii.Checked ? "(ASCII로 나타낼 수 없는 문자가 있습니다)" : "(인코딩할 수 없는 문자가 있습니다)";
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        // The font changes with the DPI: the limit on the lines of bytes follows it.
        base.OnFontChanged(e);
        LimitBytes();
    }

    private RichTextBoxFinds Options =>
        (_matchCase.Checked ? RichTextBoxFinds.MatchCase : RichTextBoxFinds.None) |
        (_wholeWord.Checked ? RichTextBoxFinds.WholeWord : RichTextBoxFinds.None);

    /// <summary>Whether there is something to look for.</summary>
    public bool HasText => (HexSource ? _hexBox : _findBox).TextLength > 0;

    /// <summary>Shows what applies to the kind of tab: replacing for text, the encoding for a hex dump.</summary>
    private void SetMode(bool hex)
    {
        Text = hex ? "찾기" : "찾기 및 바꾸기";
        _replaceLabel.Visible = _replaceBox.Visible = _replace.Visible = _replaceAll.Visible = !hex;
        _wholeWord.Visible = !hex;
        _encodingLabel.Visible = _encodings.Visible = _bytes.Visible = hex;
        _textSource.Visible = _hexSource.Visible = _hexBox.Visible = hex;
        _findLabel.Visible = !hex;
        _hexMode = hex;
        ApplySource();
        ShowBytes();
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
        TextBox box = HexSource ? _hexBox : _findBox;
        box.Focus();
        box.SelectAll();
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
        if (HexSource)
        {
            if (ParseHex(_hexBox.Text) is not { } bytes)
            {
                _status.Text = "HEX 값이 올바르지 않습니다. (예: 4D 5A)";
                return;
            }
            lower = upper = bytes;
        }
        else try
        {
            Encoding encoding = SelectedEncoding();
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
