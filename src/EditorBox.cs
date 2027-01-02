using System.Runtime.InteropServices;

namespace uNote;

/// <summary>
/// What a search of an editor did. Forward it looked from the character at <paramref name="From"/> on,
/// backward at what ends before it; if <paramref name="Wrapped"/>, it went on from the other end of the text.
/// </summary>
/// <param name="Found">Character index of the match, or -1.</param>
internal readonly record struct TextFindResult(int Found, int From, bool Wrapped);

/// <summary>
/// Plain text editor. With <see cref="MarkdownMode"/> on, the same text is shown with
/// Markdown formatting applied and stays editable; the text is always the Markdown source.
/// </summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class EditorBox : RichTextBox
{
    private readonly System.Windows.Forms.Timer _restyleTimer = new() { Interval = 200 };
    private int _quiet;          // > 0 while text/format changes are ours, not the user's
    private bool _markdownMode;
    private ITextDocument? _document;

    /// <summary>Raised when the user changes the text.</summary>
    public event EventHandler? Edited;

    public EditorBox()
    {
        Font = new Font(EditorFont.Western, EditorFont.Size);
        BorderStyle = BorderStyle.None;
        Dock = DockStyle.Fill;
        DetectUrls = false;
        AcceptsTab = true;
        HideSelection = false;
        ScrollBars = RichTextBoxScrollBars.Both;

        // The menu of the right mouse button: what is selected is copied, or all the text is selected.
        var menu = new ContextMenuStrip();
        var copy = new ToolStripMenuItem("복사(&C)", null, (_, _) => Copy()) { ShortcutKeyDisplayString = "Ctrl+C" };
        var selectAll = new ToolStripMenuItem("전체 선택(&A)", null, (_, _) => SelectAll()) { ShortcutKeyDisplayString = "Ctrl+A" };
        menu.Items.Add(copy);
        menu.Items.Add(selectAll);
        menu.Opening += (_, _) =>
        {
            copy.Enabled = SelectionLength > 0;
            selectAll.Enabled = TextLength > 0;
        };
        ContextMenuStrip = menu;

        _restyleTimer.Tick += (_, _) =>
        {
            // Changing the selection would break an IME composition (e.g. Hangul). Try again next tick.
            if (!IsComposing())
                Restyle();
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool MarkdownMode
    {
        get => _markdownMode;
        set
        {
            if (_markdownMode == value)
                return;
            _markdownMode = value;
            Restyle();
        }
    }

    private int _zoomPercent = 100;

    /// <summary>How large the text is shown, in percent of its size.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int ZoomPercent
    {
        get => _zoomPercent;
        set
        {
            _zoomPercent = Math.Clamp(value, MinZoom, MaxZoom);
            EnsureZoom();
        }
    }

    public const int MinZoom = 20, MaxZoom = 500;

    /// <summary>The wheel was turned with Ctrl held down: 1 to make the text larger, -1 smaller.</summary>
    public event Action<int>? ZoomWheel;

    /// <summary>
    /// Sets the zoom of the control if it is another one than asked for: the control goes back to the
    /// normal size by itself when its text is replaced.
    /// </summary>
    private void EnsureZoom()
    {
        if (!IsHandleCreated || IsDisposed)
            return;

        SendMessage(Handle, EM_GETZOOM, out IntPtr numerator, out IntPtr denominator);
        // 0/0 is the normal size.
        long now = denominator == 0 ? 100 : (long)numerator * 100 / denominator;
        if (now != _zoomPercent)
            SendMessage(Handle, EM_SETZOOM, _zoomPercent, 100);
    }

    /// <summary>Replaces the whole text without marking it as edited. Line breaks must be '\n'.</summary>
    public void LoadText(string text)
    {
        AssociateHangulFont();
        _quiet++;
        try
        {
            Text = text;
        }
        finally
        {
            _quiet--;
        }

        if (IsHandleCreated)
        {
            ClearUndo();
            Select(0, 0);
            Restyle();
        }
    }

    /// <summary>
    /// Replaces the whole text like <see cref="LoadText"/>, but leaves the caret, the selection and the
    /// scroll position where they were (as far as the new text reaches).
    /// </summary>
    public void ReloadText(string text)
    {
        if (!IsHandleCreated)
        {
            LoadText(text);
            return;
        }

        AssociateHangulFont();
        int start = SelectionStart;
        int length = SelectionLength;
        Point scroll = default;
        SendMessage(Handle, EM_GETSCROLLPOS, 0, ref scroll);
        SendMessage(Handle, WM_SETREDRAW, 0, 0);
        try
        {
            LoadText(text);
            start = Math.Min(start, TextLength);
            Select(start, Math.Min(length, TextLength - start));
            SendMessage(Handle, EM_SETSCROLLPOS, 0, ref scroll);
        }
        finally
        {
            SendMessage(Handle, WM_SETREDRAW, 1, 0);
            Invalidate();
        }
    }

    private int[]? _lineStarts;
    private int _lineStartsVersion = -1;

    /// <summary>The character index each line of the text starts at. A line here ends at a line break, however it is wrapped.</summary>
    private int[] LineStarts()
    {
        if (_lineStarts is null || _lineStartsVersion != TextVersion)
        {
            string text = Text;
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    starts.Add(i + 1);
            }
            _lineStarts = starts.ToArray();
            _lineStartsVersion = TextVersion;
        }
        return _lineStarts;
    }

    /// <summary>Number of lines of the text, not counting wrapping.</summary>
    public int TextLineCount => LineStarts().Length;

    /// <summary>Top and bottom of a line in client pixels.</summary>
    private (int Top, int Bottom) LineSpan(int[] starts, int line)
    {
        int top = GetPositionFromCharIndex(starts[line]).Y;
        int bottom = line + 1 < starts.Length ? GetPositionFromCharIndex(starts[line + 1]).Y : top + Font.Height;
        return (top, Math.Max(bottom, top + 1));
    }

    /// <summary>
    /// The line at the top edge of the view, counted from 0, with the part of it that is scrolled out as the
    /// fraction: 12.5 means half of line 12 is above the edge.
    /// </summary>
    public double TopLine
    {
        get
        {
            if (!IsHandleCreated)
                return 0;

            int[] starts = LineStarts();
            int line = Array.BinarySearch(starts, GetCharIndexFromPosition(new Point(1, 1)));
            if (line < 0)
                line = ~line - 1;
            line = Math.Clamp(line, 0, starts.Length - 1);

            (int top, int bottom) = LineSpan(starts, line);
            return line + Math.Clamp((double)-top / (bottom - top), 0, 1);
        }
    }

    /// <summary>Scrolls so that the line, given as by <see cref="TopLine"/>, is at the top edge of the view.</summary>
    public void ScrollToLine(double line)
    {
        if (!IsHandleCreated)
            return;

        int[] starts = LineStarts();
        int index = Math.Clamp((int)line, 0, starts.Length - 1);
        (int top, int bottom) = LineSpan(starts, index);
        int delta = (int)Math.Round(top + Math.Clamp(line - index, 0, 1) * (bottom - top));

        Point scroll = default;
        SendMessage(Handle, EM_GETSCROLLPOS, 0, ref scroll);
        scroll.Y = Math.Max(0, scroll.Y + delta);
        SendMessage(Handle, EM_SETSCROLLPOS, 0, ref scroll);
    }

    public void SetWordWrap(bool wrap)
    {
        if (WordWrap == wrap)
            return;

        // Recreates the window; OnHandleCreated applies the formatting again.
        _quiet++;
        try
        {
            WordWrap = wrap;
        }
        finally
        {
            _quiet--;
        }
    }

    /// <summary>
    /// Selects the next (or previous) place where the text occurs, starting from the selection and
    /// going around the end of the text. Returns false if it occurs nowhere.
    /// </summary>
    public TextFindResult FindNext(string text, RichTextBoxFinds options, bool backward)
    {
        if (text.Length == 0)
            return new TextFindResult(-1, 0, true);

        int index, from;
        bool wrapped = false;
        if (backward)
        {
            from = SelectionStart;
            index = from > 0 ? Find(text, 0, from, options | RichTextBoxFinds.Reverse) : -1;
            if (index < 0)
            {
                wrapped = true;
                index = Find(text, 0, TextLength, options | RichTextBoxFinds.Reverse);
            }
        }
        else
        {
            from = SelectionStart + SelectionLength;
            index = from < TextLength ? Find(text, from, options) : -1;
            if (index < 0)
            {
                wrapped = true;
                index = Find(text, 0, options);
            }
        }

        if (index >= 0)
            ScrollToCaret();
        return new TextFindResult(index, from, wrapped);
    }

    /// <summary>Goes up with every change of the text, so that what was found before can be told to be out of date.</summary>
    public int TextVersion { get; private set; }

    /// <summary>Whether the selection is an occurrence of the text.</summary>
    public bool SelectionMatches(string text, RichTextBoxFinds options)
    {
        if (text.Length == 0 || SelectionLength != text.Length)
            return false;

        int start = SelectionStart;
        int index = Find(text, start, start + text.Length, options | RichTextBoxFinds.NoHighlight);
        return index == start;
    }

    /// <summary>Replaces every occurrence of the text. Returns how many were replaced.</summary>
    public int ReplaceAll(string text, string replacement, RichTextBoxFinds options)
    {
        if (text.Length == 0 || ReadOnly)
            return 0;

        int count = 0;
        var scroll = new Point();
        SendMessage(Handle, EM_GETSCROLLPOS, 0, ref scroll);
        SendMessage(Handle, WM_SETREDRAW, 0, 0);
        _quiet++;
        try
        {
            int from = 0;
            while (from <= TextLength)
            {
                int index = Find(text, from, options);
                if (index < 0)
                    break;
                SelectedText = replacement;
                from = index + replacement.Length;
                count++;
            }
        }
        finally
        {
            _quiet--;
            SendMessage(Handle, EM_SETSCROLLPOS, 0, ref scroll);
            SendMessage(Handle, WM_SETREDRAW, 1, 0);
            Invalidate();
        }

        if (count > 0)
        {
            // Reported once for all the changes.
            if (_markdownMode)
                Restyle();
            Edited?.Invoke(this, EventArgs.Empty);
        }
        return count;
    }

    /// <summary>
    /// Cuts the selection. Without one, the line that the caret is in is cut, with its line break: it is
    /// gone from the text and in the clipboard.
    /// </summary>
    public void CutOrLine()
    {
        if (ReadOnly)
            return;
        if (SelectionLength > 0)
        {
            Cut();
            return;
        }

        // The line as it is in the text, which a line of the screen is only a part of while lines are wrapped.
        string text = Text;
        int caret = Math.Min(SelectionStart, text.Length);
        int start = caret > 0 ? text.LastIndexOf('\n', caret - 1) + 1 : 0;
        int end = text.IndexOf('\n', caret);
        string line = text[start..(end < 0 ? text.Length : end)];
        if (end >= 0)
            end++;
        else
        {
            // The last line: the line break in front of it goes with it.
            end = text.Length;
            if (start > 0 && line.Length > 0)
                start--;
        }
        if (end == start)
            return;

        try
        {
            Clipboard.SetText(line + "\r\n");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program holds the clipboard: the line stays where it is.
            return;
        }
        Select(start, end - start);
        SelectedText = "";
    }

    public void PastePlain()
    {
        if (!ReadOnly && Clipboard.ContainsText())
            Paste(DataFormats.GetFormat(DataFormats.UnicodeText));
    }

    /// <summary>
    /// Applies the formatting for the current mode to the whole text. Sizes are derived from
    /// <see cref="Control.Font"/>, so this is also what follows a font or DPI change.
    /// </summary>
    public void Restyle()
    {
        _restyleTimer.Stop();
        if (!IsHandleCreated || IsDisposed)
            return;

        string? hangulFace = AssociateHangulFont();
        float basePoints = Font.SizeInPoints;
        // The text is in the font chosen for the editor, with or without Markdown formatting. Code in
        // Markdown stays in a font with letters of one width, if the chosen one is not such a font.
        string baseFace = Font.Name;
        string monoFace = EditorFont.IsFixedWidth(Font) ? baseFace : EditorFont.DefaultWestern;
        List<StyleSpan>? spans = _markdownMode ? MarkdownStyler.Parse(Text) : null;

        var selection = new CHARRANGE();
        var scroll = new Point();
        SendMessage(Handle, EM_EXGETSEL, 0, ref selection);
        SendMessage(Handle, EM_GETSCROLLPOS, 0, ref scroll);
        IntPtr eventMask = SendMessage(Handle, EM_SETEVENTMASK, 0, 0);
        SendMessage(Handle, WM_SETREDRAW, 0, 0);
        SuspendUndo(true);
        _quiet++;
        try
        {
            if (hangulFace is not null)
            {
                // The control only shows Hangul in the font named to it from then on: what is there keeps
                // its font. So all the text gets the font for Hangul first. The font set next, which has
                // no Hangul, then takes over everything but the Hangul.
                CHARFORMAT2 hangul = NewFormat();
                hangul.dwMask = CFM_FACE | CFM_CHARSET;
                hangul.bCharSet = HANGEUL_CHARSET;
                hangul.szFaceName = hangulFace.Length > 31 ? hangulFace[..31] : hangulFace;
                SendMessage(Handle, EM_SETCHARFORMAT, SCF_ALL, ref hangul);
            }

            CHARFORMAT2 all = NewFormat();
            all.dwMask = CFM_BOLD | CFM_ITALIC | CFM_UNDERLINE | CFM_STRIKEOUT |
                         CFM_SIZE | CFM_FACE | CFM_CHARSET | CFM_COLOR | CFM_BACKCOLOR;
            all.dwEffects = CFE_AUTOCOLOR | CFE_AUTOBACKCOLOR;
            if (Theme.Dark)
            {
                // The automatic color is the text color of Windows, which stays dark: the one of the
                // dark theme is set instead.
                all.dwEffects = CFE_AUTOBACKCOLOR;
                all.crTextColor = ColorTranslator.ToWin32(ForeColor);
            }
            all.yHeight = Twips(basePoints);
            all.szFaceName = baseFace;
            all.bCharSet = DEFAULT_CHARSET;
            SendMessage(Handle, EM_SETCHARFORMAT, SCF_ALL, ref all);

            if (spans is not null)
            {
                foreach (StyleSpan span in spans)
                {
                    var range = new CHARRANGE { cpMin = span.Start, cpMax = span.Start + span.Length };
                    CHARFORMAT2 format = ToFormat(span.Style, basePoints, monoFace);
                    SendMessage(Handle, EM_EXSETSEL, 0, ref range);
                    SendMessage(Handle, EM_SETCHARFORMAT, SCF_SELECTION, ref format);
                }
            }
        }
        finally
        {
            _quiet--;
            SuspendUndo(false);
            SendMessage(Handle, EM_EXSETSEL, 0, ref selection);
            SendMessage(Handle, EM_SETSCROLLPOS, 0, ref scroll);
            SendMessage(Handle, WM_SETREDRAW, 1, 0);
            SendMessage(Handle, EM_SETEVENTMASK, 0, eventMask);
            Invalidate();
        }
    }

    // The other places in the text that read the same as the selection are marked while it lasts.
    // They are painted over the text, so the text and its formatting are not touched.
    private readonly System.Windows.Forms.Timer _markTimer = new() { Interval = 200 };
    private string? _marked;
    private const int MaxMarkLength = 200;
    private const int MaxMarkRange = 200_000;
    private const int MaxMarks = 2000;
    private const int WM_PAINT = 0x000F;
    private const int EM_GETTEXTRANGE = 0x044B;

    /// <summary>The selected text if it is something to look for: within one line, and not only blanks.</summary>
    private string? MarkCandidate()
    {
        int length = SelectionLength;
        if (length < 1 || length > MaxMarkLength)
            return null;

        string selected = SelectedText;
        return string.IsNullOrWhiteSpace(selected) || selected.Contains('\n') || selected.Contains('\r') ? null : selected;
    }

    protected override void OnSelectionChanged(EventArgs e)
    {
        base.OnSelectionChanged(e);
        if (_markTimer.Tag is null)
        {
            _markTimer.Tag = this;
            _markTimer.Tick += (_, _) => UpdateMarks();
        }

        // Without a selection the marks go at once. A new selection is marked when it has settled,
        // not at every step of dragging the mouse over the text.
        _markTimer.Stop();
        if (SelectionLength == 0)
            UpdateMarks();
        else
            _markTimer.Start();
    }

    private void UpdateMarks()
    {
        _markTimer.Stop();
        if (!IsHandleCreated || IsDisposed)
            return;

        string? candidate = MarkCandidate();
        if (candidate != _marked)
        {
            _marked = candidate;
            Invalidate();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEWHEEL && ((long)m.WParam & MK_CONTROL) != 0)
        {
            // Not zoomed by the control itself, in steps of its own: the window does it, and shows the size.
            int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
            if (delta != 0)
                ZoomWheel?.Invoke(Math.Sign(delta));
            return;
        }
        if (m.Msg == WM_PAINT && _marked is not null && IsHandleCreated)
        {
            // What is about to be painted: the marks are drawn only there. Elsewhere they are on the
            // screen already, and drawing them again would make them darker.
            Rectangle update = GetUpdateRect(Handle, out RECT rect, false) && rect.Right > rect.Left && rect.Bottom > rect.Top
                ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
                : ClientRectangle;
            base.WndProc(ref m);
            DrawMarks(update);
            return;
        }
        base.WndProc(ref m);

        // The input method is not left at full width: see Options.NoFullWidth. Looked at when the editor
        // gets the keyboard, and when the mode of the input method changes, by a key or by a program.
        if (m.Msg == WM_SETFOCUS || (m.Msg == WM_IME_NOTIFY && (int)m.WParam == IMN_SETCONVERSIONMODE))
            LeaveFullWidth();
    }

    /// <summary>Puts the input method of the editor back to half width, if it is at full width and the setting says so.</summary>
    public void LeaveFullWidth()
    {
        if (!Options.NoFullWidth || !IsHandleCreated)
            return;
        IntPtr context = ImmGetContext(Handle);
        if (context == IntPtr.Zero)
            return;
        try
        {
            if (ImmGetConversionStatus(context, out int conversion, out int sentence) && (conversion & IME_CMODE_FULLSHAPE) != 0)
                ImmSetConversionStatus(context, conversion & ~IME_CMODE_FULLSHAPE, sentence);
        }
        finally
        {
            ImmReleaseContext(Handle, context);
        }
    }

    private const int WM_SETFOCUS = 0x0007;
    private const int WM_IME_NOTIFY = 0x0282;
    private const int IMN_SETCONVERSIONMODE = 0x0006;
    private const int IME_CMODE_FULLSHAPE = 0x0008;

    [DllImport("imm32.dll")]
    private static extern bool ImmGetConversionStatus(IntPtr hIMC, out int conversion, out int sentence);

    [DllImport("imm32.dll")]
    private static extern bool ImmSetConversionStatus(IntPtr hIMC, int conversion, int sentence);

    private void DrawMarks(Rectangle clip)
    {
        if (_marked is not { } needle || TextLength == 0)
            return;

        // Only the text that is in view is searched.
        int first = GetCharIndexFromPosition(new Point(0, Math.Max(0, clip.Top)));
        int last = GetCharIndexFromPosition(new Point(Math.Max(0, ClientSize.Width - 1), Math.Min(ClientSize.Height - 1, clip.Bottom)));
        int from = Math.Max(0, first - needle.Length);
        int to = Math.Min(TextLength, last + needle.Length + 1);
        if (to - from < needle.Length || to - from > MaxMarkRange)
            return;

        string text = GetTextRange(from, to);
        int selected = SelectionStart;
        var lineHeights = new Dictionary<int, int>();
        using Graphics graphics = CreateGraphics();
        graphics.SetClip(clip);
        using var brush = new SolidBrush(Theme.Pick(Color.FromArgb(80, 255, 190, 0), Color.FromArgb(90, 255, 215, 90)));

        int count = 0;
        for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0 && count < MaxMarks;
             at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            int index = from + at;
            // The selection itself shows as selected.
            if (index == selected)
                continue;

            count++;
            Point start = GetPositionFromCharIndex(index);
            Point end = GetPositionFromCharIndex(index + needle.Length);
            if (start.Y == end.Y && end.X > start.X)
            {
                var mark = new Rectangle(start.X, start.Y, end.X - start.X, LineHeightAt(index, start.Y, lineHeights));
                if (mark.IntersectsWith(clip))
                    graphics.FillRectangle(brush, mark);
                continue;
            }

            // Wrapped onto the next line: character by character.
            for (int i = 0; i < needle.Length; i++)
            {
                Point left = GetPositionFromCharIndex(index + i);
                Point right = GetPositionFromCharIndex(index + i + 1);
                if (left.Y == right.Y && right.X > left.X)
                    graphics.FillRectangle(brush, left.X, left.Y, right.X - left.X, LineHeightAt(index + i, left.Y, lineHeights));
            }
        }
    }

    /// <summary>From the top of a character down to the next line, which is what a mark covers.</summary>
    private int LineHeightAt(int index, int top, Dictionary<int, int> known)
    {
        int line = GetLineFromCharIndex(index);
        if (!known.TryGetValue(line, out int bottom))
        {
            int next = GetFirstCharIndexFromLine(line + 1);
            bottom = next >= 0 ? GetPositionFromCharIndex(next).Y : int.MinValue;
            known[line] = bottom;
        }
        return bottom > top ? bottom - top : Font.Height;
    }

    private string GetTextRange(int from, int to)
    {
        IntPtr buffer = Marshal.AllocHGlobal((to - from + 1) * sizeof(char));
        try
        {
            var range = new TEXTRANGE { chrg = new CHARRANGE { cpMin = from, cpMax = to }, lpstrText = buffer };
            int length = (int)SendMessage(Handle, EM_GETTEXTRANGE, 0, ref range);
            return length <= 0 ? "" : Marshal.PtrToStringUni(buffer, length);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TEXTRANGE
    {
        public CHARRANGE chrg;
        public IntPtr lpstrText;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetUpdateRect(IntPtr hWnd, out RECT rect, bool erase);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref TEXTRANGE lParam);

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        TextVersion++;
        EnsureZoom();
        if (_quiet > 0)
            return;

        if (_markdownMode)
        {
            _restyleTimer.Stop();
            _restyleTimer.Start();
        }
        Edited?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        // Before the text is put into the new window: Hangul is shown in the font that is named by then.
        _hangulAssociated = false;
        AssociateHangulFont();

        _quiet++;
        try
        {
            base.OnHandleCreated(e);
        }
        finally
        {
            _quiet--;
        }

        // The rich edit control registers itself as a drop target and would refuse files. Without
        // that, a drop goes on to the nearest parent that accepts it: the main form opens the files.
        RevokeDragDrop(Handle);

        EnsureZoom();

        // A new window has lost all character formatting.
        if (_markdownMode)
            BeginInvoke(Restyle);
    }

    private bool _hangulAssociated;

    /// <summary>
    /// Tells the control which font to show Hangul in. It picks a font by itself for the text that the
    /// font of the editor does not have: this names the one for Hangul.
    /// </summary>
    /// <returns>The font that Hangul is to be shown in. Null: the choice of the control stands.</returns>
    private string? AssociateHangulFont()
    {
        if (!IsHandleCreated)
            return null;

        // The font for Latin letters, too. Left to itself the control shows them in a font of its own
        // (Calibri) where they follow Hangul: in a text that begins with Hangul, that is all of them.
        CHARFORMAT2 latin = NewFormat();
        latin.dwMask = CFM_FACE | CFM_CHARSET;
        latin.bCharSet = ANSI_CHARSET;
        latin.szFaceName = Font.Name.Length > 31 ? Font.Name[..31] : Font.Name;
        SendMessage(Handle, EM_SETCHARFORMAT, SCF_ASSOCIATEFONT, ref latin);

        // Without a choice the control is left alone, unless it was told another font before.
        string name = EditorFont.Hangul;
        if (name.Length == 0)
        {
            if (!_hangulAssociated)
                return null;
            name = EditorFont.SystemHangul;
        }
        _hangulAssociated = EditorFont.Hangul.Length > 0;

        CHARFORMAT2 format = NewFormat();
        format.dwMask = CFM_FACE | CFM_CHARSET;
        format.bCharSet = HANGEUL_CHARSET;
        format.szFaceName = name.Length > 31 ? name[..31] : name;
        SendMessage(Handle, EM_SETCHARFORMAT, SCF_ASSOCIATEFONT, ref format);
        return name;
    }

    /// <summary>
    /// Takes over the fonts of <see cref="EditorFont"/> after they were changed.
    /// </summary>
    /// <param name="oldSize">The size that was chosen before, in points.</param>
    public void ApplyEditorFont(float oldSize)
    {
        // Relative to the size the font has now, which Windows Forms may have scaled for the screen.
        float points = oldSize > 0 ? Font.SizeInPoints * EditorFont.Size / oldSize : EditorFont.Size;
        if (Font.Name.Equals(EditorFont.Western, StringComparison.OrdinalIgnoreCase) && Math.Abs(Font.SizeInPoints - points) < 0.01f)
        {
            // Only the font for Hangul may be another one.
            Restyle();
            return;
        }

        Font old = Font;
        Font = new Font(EditorFont.Western, points);   // The formatting follows: see OnFontChanged.
        old.Dispose();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _restyleTimer.Stop();
        _document = null;
        base.OnHandleDestroyed(e);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        // The font changes when the DPI changes (WinForms rescales it). Setting the font
        // resets the size of all text, so the formatting has to be applied again.
        _quiet++;
        try
        {
            base.OnFontChanged(e);
        }
        finally
        {
            _quiet--;
        }
        Restyle();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Before the keys below are taken: a command of an extension may use one of them.
        if (FindForm() is MainForm window && window.RunExtensionKey(keyData))
            return true;

        switch (keyData)
        {
            case Keys.Control | Keys.X:
            case Keys.Shift | Keys.Delete:
                CutOrLine();
                return true;

            case Keys.Control | Keys.V:
            case Keys.Shift | Keys.Insert:
                PastePlain();
                return true;

            // Rich edit shortcuts that change formatting: alignment, line spacing,
            // all caps, bullets, sub/superscript.
            case Keys.Control | Keys.E:
            case Keys.Control | Keys.R:
            case Keys.Control | Keys.L:
            case Keys.Control | Keys.J:
            case Keys.Control | Keys.D1:
            case Keys.Control | Keys.D2:
            case Keys.Control | Keys.D5:
            case Keys.Control | Keys.Shift | Keys.A:
            case Keys.Control | Keys.Shift | Keys.L:
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _restyleTimer.Dispose();
            _markTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private static int Twips(float points) => (int)Math.Round(points * 20f);

    private static CHARFORMAT2 NewFormat() =>
        new() { cbSize = Marshal.SizeOf<CHARFORMAT2>(), szFaceName = "" };

    private static CHARFORMAT2 ToFormat(TextStyle style, float basePoints, string monoFace)
    {
        CHARFORMAT2 format = NewFormat();

        void Effect(bool? value, uint flag)
        {
            if (value is not bool on)
                return;
            format.dwMask |= flag;
            if (on)
                format.dwEffects |= flag;
        }

        // For these four, the CFM_ mask and CFE_ effect values are the same.
        Effect(style.Bold, CFM_BOLD);
        Effect(style.Italic, CFM_ITALIC);
        Effect(style.Underline, CFM_UNDERLINE);
        Effect(style.Strike, CFM_STRIKEOUT);

        if (style.Mono)
        {
            format.dwMask |= CFM_FACE | CFM_CHARSET;
            format.szFaceName = monoFace;
            format.bCharSet = DEFAULT_CHARSET;
        }
        if (style.Scale > 0)
        {
            format.dwMask |= CFM_SIZE;
            format.yHeight = Twips(basePoints * style.Scale);
        }
        if (style.Fore is Color fore)
        {
            format.dwMask |= CFM_COLOR;
            format.crTextColor = ColorTranslator.ToWin32(fore);
        }
        if (style.Back is Color back)
        {
            format.dwMask |= CFM_BACKCOLOR;
            format.crBackColor = ColorTranslator.ToWin32(back);
        }
        return format;
    }

    /// <summary>Keeps formatting changes out of the undo history, so Ctrl+Z only undoes typing.</summary>
    private void SuspendUndo(bool suspend)
    {
        try
        {
            if (_document is null)
            {
                SendMessage(Handle, EM_GETOLEINTERFACE, 0, out IntPtr unknown);
                if (unknown == IntPtr.Zero)
                    return;
                try
                {
                    _document = Marshal.GetObjectForIUnknown(unknown) as ITextDocument;
                }
                finally
                {
                    Marshal.Release(unknown);
                }
            }
            _document?.Undo(suspend ? tomSuspend : tomResume, out _);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
        {
            // Formatting still works; it just ends up in the undo history.
        }
    }

    private bool IsComposing()
    {
        if (!IsHandleCreated)
            return false;
        IntPtr context = ImmGetContext(Handle);
        if (context == IntPtr.Zero)
            return false;
        try
        {
            return ImmGetCompositionStringW(context, GCS_COMPSTR, IntPtr.Zero, 0) > 0;
        }
        finally
        {
            ImmReleaseContext(Handle, context);
        }
    }

    #region Native

    private const int WM_SETREDRAW = 0x000B;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int MK_CONTROL = 0x0008;
    private const int EM_GETZOOM = 0x0400 + 224;
    private const int EM_SETZOOM = 0x0400 + 225;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, out IntPtr wParam, out IntPtr lParam);
    private const int WM_USER = 0x0400;
    private const int EM_EXGETSEL = WM_USER + 52;
    private const int EM_EXSETSEL = WM_USER + 55;
    private const int EM_GETOLEINTERFACE = WM_USER + 60;
    private const int EM_SETCHARFORMAT = WM_USER + 68;
    private const int EM_SETEVENTMASK = WM_USER + 69;
    private const int EM_GETSCROLLPOS = WM_USER + 221;
    private const int EM_SETSCROLLPOS = WM_USER + 222;

    private const int SCF_SELECTION = 0x0001;
    private const int SCF_ALL = 0x0004;
    private const int SCF_ASSOCIATEFONT = 0x0010;
    private const byte HANGEUL_CHARSET = 129;
    private const byte ANSI_CHARSET = 0;

    private const uint CFM_BOLD = 0x00000001;
    private const uint CFM_ITALIC = 0x00000002;
    private const uint CFM_UNDERLINE = 0x00000004;
    private const uint CFM_STRIKEOUT = 0x00000008;
    private const uint CFM_BACKCOLOR = 0x04000000;
    private const uint CFM_CHARSET = 0x08000000;
    private const uint CFM_FACE = 0x20000000;
    private const uint CFM_COLOR = 0x40000000;
    private const uint CFM_SIZE = 0x80000000;
    private const uint CFE_AUTOBACKCOLOR = 0x04000000;
    private const uint CFE_AUTOCOLOR = 0x40000000;
    private const byte DEFAULT_CHARSET = 1;

    private const int tomSuspend = -9999995;
    private const int tomResume = -9999994;
    private const int GCS_COMPSTR = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct CHARRANGE
    {
        public int cpMin;
        public int cpMax;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct CHARFORMAT2
    {
        public int cbSize;
        public uint dwMask;
        public uint dwEffects;
        public int yHeight;
        public int yOffset;
        public int crTextColor;
        public byte bCharSet;
        public byte bPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szFaceName;
        public short wWeight;
        public short sSpacing;
        public int crBackColor;
        public int lcid;
        public int dwReserved;
        public short sStyle;
        public short wKerning;
        public byte bUnderlineType;
        public byte bAnimation;
        public byte bRevAuthor;
        public byte bReserved1;
    }

    /// <summary>
    /// Text Object Model document of the rich edit control. Only Undo is called; the other
    /// members are placeholders that keep the vtable slots in order.
    /// </summary>
    [ComImport, Guid("8CC497C0-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface ITextDocument
    {
        void GetNameSlot();
        void GetSelectionSlot();
        void GetStoryCountSlot();
        void GetStoryRangesSlot();
        void GetSavedSlot();
        void SetSavedSlot();
        void GetDefaultTabStopSlot();
        void SetDefaultTabStopSlot();
        void NewSlot();
        void OpenSlot();
        void SaveSlot();
        void FreezeSlot();
        void UnfreezeSlot();
        void BeginEditCollectionSlot();
        void EndEditCollectionSlot();
        [PreserveSig]
        int Undo(int count, out int actual);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CHARRANGE lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CHARFORMAT2 lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, out IntPtr lParam);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

    [DllImport("imm32.dll")]
    private static extern int ImmGetCompositionStringW(IntPtr hIMC, int index, IntPtr buffer, int length);

    #endregion
}
