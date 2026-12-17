using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace uNote;

/// <summary>
/// Read-only hex dump of a file, one page at a time. A page is as many 16-byte rows as fit in the
/// control's height, and only the bytes of the current page are read from the file.
/// </summary>
[DesignerCategory("Code")]
internal sealed class HexView : Control
{
    private const int BytesPerRow = 16;
    private const TextFormatFlags TextFlags =
        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

    private static Color OffsetColor => Theme.Pick(Color.FromArgb(0, 0, 192), Color.FromArgb(110, 160, 255));
    private static readonly char[] DisplayChars = BuildDisplayChars();

    private readonly string _path;
    private byte[] _buffer = [];
    private int _count;          // bytes of the current page that are in _buffer
    private long _offset;        // offset of the current page, counted from _rangeStart
    private long _rangeStart;    // the part of the file that is shown: all of it by default
    private long _rangeLimit = long.MaxValue;
    private long _fileLength;
    private string? _error;
    private bool _loaded;
    private int _charWidth = 1;
    private int _lineHeight = 1;

    /// <summary>Raised after a page has been read: the page, the page count or the file length may have changed.</summary>
    public event EventHandler? PageChanged;

    public HexView(string path)
    {
        _path = path;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Font = new Font("Consolas", 11f);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        Dock = DockStyle.Fill;
        TabStop = true;

        _scroll.Scroll += (_, e) =>
        {
            // Also while the thumb is dragged: the page under it is read and shown right away.
            if (e.Type != ScrollEventType.EndScroll)
                GoToPage(ScrollToPage(e.NewValue));
        };
        Controls.Add(_scroll);
    }

    // One step of the scroll bar is one page.
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = 1, LargeChange = 1, TabStop = false };
    private const int ScrollLimit = 1_000_000_000;

    /// <summary>The scroll bar has fewer positions than a very large file has pages.</summary>
    private long ScrollToPage(int value)
    {
        long last = PageCount - 1;
        return last <= ScrollLimit ? value : (long)(value * ((double)last / ScrollLimit));
    }

    private void SyncScrollBar()
    {
        long last = PageCount - 1;
        int maximum = (int)Math.Min(last, ScrollLimit);
        int value = last <= ScrollLimit ? (int)PageIndex : (int)(PageIndex * ((double)ScrollLimit / last));

        _scroll.Enabled = last > 0;
        _scroll.Maximum = maximum;
        _scroll.Value = Math.Clamp(value, 0, maximum);
    }

    /// <summary>Length in bytes of the part of the file that is shown, as of the last page read.</summary>
    public long Length { get; private set; }

    /// <summary>File offset of the current page.</summary>
    public long Offset => _rangeStart + _offset;

    /// <summary>Number of bytes shown on the current page.</summary>
    public int Count => _count;

    public int RowsPerPage { get; private set; } = 1;

    public int PageBytes => RowsPerPage * BytesPerRow;

    public long PageCount => Math.Max(1, (Length + PageBytes - 1) / PageBytes);

    public long PageIndex => _offset / PageBytes;

    public void GoToPage(long page)
    {
        _offset = Math.Clamp(page, 0, PageCount - 1) * PageBytes;
        LoadPage();
    }

    /// <summary>Shows the page that contains the file offset.</summary>
    public void GoToOffset(long offset)
    {
        GoToPage(Math.Max(0, offset - _rangeStart) / PageBytes);
    }

    /// <summary>Limits the dump to a part of the file and shows its first page.</summary>
    public void SetRange(long start, long length)
    {
        _rangeStart = Math.Max(0, start);
        _rangeLimit = Math.Max(0, length);
        _offset = 0;
        _markStart = -1;
        LoadPage();
    }

    // The bytes found last, highlighted in the dump. File offset, or -1 for none.
    private long _markStart = -1;
    private int _markLength;
    private static Color MarkColor => Theme.Pick(Color.FromArgb(255, 224, 110), Color.FromArgb(120, 95, 0));
    private const int SearchChunk = 1 << 20;

    /// <summary>
    /// Looks for bytes in the part of the file that is shown, starting after (or before) the last
    /// match, or else at the current page, and going around the end. A byte matches if it equals the
    /// byte at its place in either pattern: the two differ where upper and lower case differ.
    /// Shows and highlights what was found. Returns its file offset, or -1.
    /// </summary>
    public async Task<HexFindResult> FindAsync(byte[] lower, byte[] upper, bool backward, CancellationToken cancel)
    {
        long start = _rangeStart;
        long end = _rangeStart + Length;
        int size = lower.Length;
        if (size == 0 || upper.Length != size || end - start < size)
            return new HexFindResult(-1, 0, true, start, start - 1);

        bool marked = _markStart >= start && _markStart < end;
        long from = backward
            ? (marked ? _markStart - 1 : Math.Min(end, Offset + _count) - size)
            : (marked ? _markStart + 1 : Offset);
        from = Math.Clamp(from, start - 1, end - size + 1);

        string path = _path;
        HexFindResult result = await Task.Run(() =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long last = Math.Min(end, stream.Length) - size;   // the last place a match can start
            if (last < start)
                return new HexFindResult(-1, from, true, start, last);

            long at;
            bool wrapped = false;
            if (backward)
            {
                at = ScanBackward(stream, lower, upper, start, Math.Min(from, last), cancel);
                if (at < 0)
                {
                    wrapped = true;
                    at = ScanBackward(stream, lower, upper, Math.Max(start, from + 1), last, cancel);
                }
            }
            else
            {
                at = ScanForward(stream, lower, upper, Math.Max(start, from), last, cancel);
                if (at < 0)
                {
                    wrapped = true;
                    at = ScanForward(stream, lower, upper, start, Math.Min(from - 1, last), cancel);
                }
            }
            return new HexFindResult(at, from, wrapped, start, last);
        }, cancel);

        if (result.Found >= 0 && !IsDisposed)
        {
            _markStart = result.Found;
            _markLength = size;
            GoToOffset(result.Found);
        }
        return result;
    }

    /// <summary>The part of the file that is shown: where it starts and how long it is.</summary>
    public (long Start, long Length) Range => (_rangeStart, Length);

    private static bool Matches(ReadOnlySpan<byte> data, byte[] lower, byte[] upper)
    {
        for (int i = 0; i < lower.Length; i++)
        {
            if (data[i] != lower[i] && data[i] != upper[i])
                return false;
        }
        return true;
    }

    /// <summary>The first match that starts at a file offset from <paramref name="low"/> to <paramref name="high"/>, or -1.</summary>
    private static long ScanForward(FileStream stream, byte[] lower, byte[] upper, long low, long high, CancellationToken cancel)
    {
        int size = lower.Length;
        var buffer = new byte[Math.Max(SearchChunk, size * 2)];
        long position = low;
        while (position <= high)
        {
            cancel.ThrowIfCancellationRequested();
            int wanted = (int)Math.Min(buffer.Length, high + size - position);
            stream.Seek(position, SeekOrigin.Begin);
            int read = stream.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
            if (read < size)
                break;

            ReadOnlySpan<byte> data = buffer.AsSpan(0, read);
            int candidates = read - size + 1;
            for (int i = 0; i < candidates; i++)
            {
                int next = data[i..candidates].IndexOfAny(lower[0], upper[0]);
                if (next < 0)
                    break;
                i += next;
                if (Matches(data[i..], lower, upper))
                    return position + i;
            }
            position += candidates;
        }
        return -1;
    }

    /// <summary>The last match that starts at a file offset from <paramref name="low"/> to <paramref name="high"/>, or -1.</summary>
    private static long ScanBackward(FileStream stream, byte[] lower, byte[] upper, long low, long high, CancellationToken cancel)
    {
        int size = lower.Length;
        var buffer = new byte[Math.Max(SearchChunk, size * 2)];
        long top = high;   // the highest start not looked at yet
        while (top >= low)
        {
            cancel.ThrowIfCancellationRequested();
            long position = Math.Max(low, top + size - buffer.Length);
            int wanted = (int)(top + size - position);
            stream.Seek(position, SeekOrigin.Begin);
            int read = stream.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
            if (read < size)
                break;

            ReadOnlySpan<byte> data = buffer.AsSpan(0, read);
            for (int i = read - size; i >= 0; i--)
            {
                int previous = data[..(i + 1)].LastIndexOfAny(lower[0], upper[0]);
                if (previous < 0)
                    break;
                i = previous;
                if (Matches(data[i..], lower, upper))
                    return position + i;
            }
            top = position - 1;
        }
        return -1;
    }

    private void LoadPage()
    {
        if (!IsHandleCreated)
            return;

        try
        {
            // Opened only while reading, and without locking the file against other programs.
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            _fileLength = stream.Length;
            Length = Math.Max(0, Math.Min(_rangeLimit, _fileLength - _rangeStart));
            if (_offset >= Length)
                _offset = Length == 0 ? 0 : (Length - 1) / PageBytes * PageBytes;
            if (_buffer.Length < PageBytes)
                _buffer = new byte[PageBytes];

            int wanted = (int)Math.Min(PageBytes, Length - _offset);
            _count = 0;
            if (wanted > 0)
            {
                stream.Seek(_rangeStart + _offset, SeekOrigin.Begin);
                _count = stream.ReadAtLeast(_buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
            }
            _error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _count = 0;
            _error = ex.Message;
        }

        _loaded = true;
        SyncScrollBar();
        Invalidate();
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Measures the font. Needed again whenever the font or the DPI changes.</summary>
    private void UpdateMetrics()
    {
        Size sample = TextRenderer.MeasureText("0000000000", Font, Size.Empty, TextFlags);
        _charWidth = Math.Max(1, sample.Width / 10);
        _lineHeight = Math.Max(1, sample.Height + sample.Height / 8);
        _scroll.Width = SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
        UpdateRows();
        Invalidate();
    }

    private void UpdateRows()
    {
        if (!IsHandleCreated)
            return;

        // One line is taken by the column header, and there is a margin above and below.
        int rows = Math.Max(1, (ClientSize.Height - 2 * TopMargin) / _lineHeight - 1);
        if (rows == RowsPerPage && _loaded)
            return;

        // Stay on the page that contains the first byte shown so far.
        RowsPerPage = rows;
        _offset = _offset / PageBytes * PageBytes;
        LoadPage();
    }

    private int TopMargin => _lineHeight / 3;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateMetrics();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateMetrics();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateMetrics();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRows();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);

        int digits = _fileLength > uint.MaxValue ? 12 : 8;
        int left = _charWidth;
        int hexLeft = left + (Math.Max(digits, 9) + 2) * _charWidth;
        int textLeft = hexLeft + (BytesPerRow * 3 + 1) * _charWidth;
        int y = TopMargin;

        if (_error is not null)
        {
            TextRenderer.DrawText(g, _error, Font, new Point(left, y), ForeColor, TextFlags);
            return;
        }

        var line = new StringBuilder(BytesPerRow * 3);
        for (int i = 0; i < BytesPerRow; i++)
            line.Append(i.ToString("X2")).Append(' ');
        TextRenderer.DrawText(g, "Offset(h)", Font, new Point(left, y), OffsetColor, TextFlags);
        TextRenderer.DrawText(g, line.ToString(), Font, new Point(hexLeft, y), OffsetColor, TextFlags);
        y += _lineHeight;

        string offsetFormat = "X" + digits;
        for (int start = 0; start < _count; start += BytesPerRow, y += _lineHeight)
        {
            int end = Math.Min(start + BytesPerRow, _count);

            // The match found last, behind both the hex digits and the characters.
            if (_markStart >= 0)
            {
                using var mark = new SolidBrush(MarkColor);
                for (int i = start; i < end; i++)
                {
                    long at = Offset + i;
                    if (at < _markStart || at >= _markStart + _markLength)
                        continue;

                    int column = i - start;
                    bool joined = column < BytesPerRow - 1 && at + 1 < _markStart + _markLength;
                    g.FillRectangle(mark, hexLeft + column * 3 * _charWidth, y, (joined ? 3 : 2) * _charWidth, _lineHeight);
                    g.FillRectangle(mark, textLeft + column * _charWidth, y, _charWidth, _lineHeight);
                }
            }

            line.Clear();
            for (int i = start; i < end; i++)
                line.Append(_buffer[i].ToString("X2")).Append(' ');
            TextRenderer.DrawText(g, (Offset + start).ToString(offsetFormat), Font, new Point(left, y), OffsetColor, TextFlags);
            TextRenderer.DrawText(g, line.ToString(), Font, new Point(hexLeft, y), ForeColor, TextFlags);

            // Drawn one by one so that every character sits in its own column whatever its glyph width.
            for (int i = start; i < end; i++)
            {
                char c = DisplayChars[_buffer[i]];
                if (c != ' ')
                {
                    TextRenderer.DrawText(g, c.ToString(), Font,
                        new Point(textLeft + (i - start) * _charWidth, y), ForeColor, TextFlags);
                }
            }
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.PageDown:
                GoToPage(PageIndex + 1);
                break;
            case Keys.PageUp:
                GoToPage(PageIndex - 1);
                break;
            case Keys.Home:
                GoToPage(0);
                break;
            case Keys.End:
                GoToPage(PageCount - 1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta != 0)
            GoToPage(PageIndex + (e.Delta > 0 ? -1 : 1));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
    }

    /// <summary>The character shown for each byte value: Windows-1252, with a dot for anything unprintable.</summary>
    private static char[] BuildDisplayChars()
    {
        Encoding encoding;
        try
        {
            encoding = Encoding.GetEncoding(1252);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            encoding = Encoding.Latin1;
        }

        var bytes = new byte[256];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)i;
        string decoded = encoding.GetString(bytes);

        var map = new char[256];
        for (int i = 0; i < map.Length; i++)
        {
            char c = decoded.Length == map.Length ? decoded[i] : '.';
            // 0xA0 and 0xAD are a no-break space and a soft hyphen: nothing visible.
            map[i] = char.IsControl(c) || c == '�' || i is 0xA0 or 0xAD ? '.' : c;
        }
        return map;
    }
}

/// <summary>
/// What a search of a hex dump did. It looked at the places from <paramref name="From"/> on, forward or
/// backward; if <paramref name="Wrapped"/>, it went past the end and on from the other one.
/// </summary>
/// <param name="Found">File offset of the match, or -1.</param>
/// <param name="First">The first place a match can start.</param>
/// <param name="Last">The last place a match can start.</param>
internal readonly record struct HexFindResult(long Found, long From, bool Wrapped, long First, long Last);

/// <summary>
/// A tab that shows a file that is not text: the hex dump, and page navigation below it.
/// For a PE file, a tree of its structure is on the left, and the dump shows the selected part.
/// </summary>
[DesignerCategory("Code")]
internal sealed class HexPage : TabPage
{
    private readonly FlowLayoutPanel _navigation = new()
    {
        Dock = DockStyle.Bottom,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        Padding = new Padding(4, 2, 4, 2),
    };
    private readonly Button _first = NavigationButton("처음");
    private readonly Button _previous = NavigationButton("이전");
    private readonly Button _next = NavigationButton("다음");
    private readonly Button _last = NavigationButton("마지막");
    private readonly TextBox _pageBox = new() { Anchor = AnchorStyles.Left, TextAlign = HorizontalAlignment.Right };
    private readonly TextBox _offsetBox = new() { Anchor = AnchorStyles.Left, CharacterCasing = CharacterCasing.Upper };
    private readonly Label _pageCountLabel = NavigationLabel("");
    private readonly Label _rangeLabel = NavigationLabel("");

    private readonly SplitContainer? _split;
    private bool _splitPlaced;

    public HexView View { get; }
    public string FilePath { get; }
    public string DisplayName { get; }
    public bool IsPe => _split is not null;

    /// <summary>Whether the user asked for the dump of a file that would open as text or as a PE file.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ByRequest { get; set; }

    // Interpreted view of the selected PE node. It takes the place of the dump when there is one.
    private readonly ListView? _fieldList;
    private IReadOnlyList<PeField> _fields = [];

    /// <summary>Number of lines in the interpreted view, or null while the dump is shown.</summary>
    public int? FieldCount => _fieldList is { Visible: true } ? _fields.Count : null;

    /// <param name="image">The PE structure, or null for a plain hex dump.</param>
    public HexPage(string path, PeImage? image = null)
    {
        FilePath = path;
        DisplayName = Path.GetFileName(path);
        Text = DisplayName;
        ToolTipText = path;
        Padding = Padding.Empty;
        UseVisualStyleBackColor = true;

        View = new HexView(path);
        View.PageChanged += (_, _) => UpdateNavigation();

        _first.Click += (_, _) => Go(0);
        _previous.Click += (_, _) => Go(View.PageIndex - 1);
        _next.Click += (_, _) => Go(View.PageIndex + 1);
        _last.Click += (_, _) => Go(View.PageCount - 1);
        _pageBox.KeyDown += (_, e) => OnBoxKeyDown(e, () =>
        {
            if (long.TryParse(_pageBox.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out long page))
                View.GoToPage(page - 1);
        });
        _offsetBox.KeyDown += (_, e) => OnBoxKeyDown(e, () =>
        {
            if (long.TryParse(_offsetBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long offset))
                View.GoToOffset(offset);
        });

        _navigation.Controls.AddRange(new Control[]
        {
            _first, _previous, NavigationLabel("페이지"), _pageBox, _pageCountLabel, _next, _last,
            NavigationLabel("    오프셋(h)"), _offsetBox, _rangeLabel,
        });

        // Docking is laid out from the last control added to the first.
        Control dump = this;
        if (image is not null)
        {
            var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None };
            _tree = tree;
            TreeNode root = ToTreeNode(image.Root);
            tree.Nodes.Add(root);
            root.Expand();
            tree.AfterSelect += (_, e) =>
            {
                if (e.Node?.Tag is PeNode node)
                    ShowNode(image, node);
            };

            _fieldList = CreateFieldList();
            _split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            _split.Panel1.Controls.Add(tree);
            _split.Panel2.Controls.Add(_fieldList);
            Controls.Add(_split);
            dump = _split.Panel2;
        }
        dump.Controls.Add(View);
        dump.Controls.Add(_navigation);
        SizeBoxes();
    }

    private readonly TreeView? _tree;

    /// <summary>
    /// Makes the dump visible for a search. A PE node that is shown as a table of fields has no dump
    /// on screen: the node of the whole file is selected in its place.
    /// </summary>
    public void ShowDump()
    {
        if (_fieldList is { Visible: true } && _tree is { Nodes.Count: > 0 })
            _tree.SelectedNode = _tree.Nodes[0];
    }

    private void ShowNode(PeImage image, PeNode node)
    {
        IReadOnlyList<PeField>? fields = null;
        try
        {
            fields = image.Interpret(node);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The dump below reports that the file cannot be read.
        }

        _fields = fields ?? [];
        _fieldList!.VirtualListSize = 0;
        _fieldList.VirtualListSize = _fields.Count;
        _fieldList.Visible = fields is not null;
        View.Visible = _navigation.Visible = fields is null;

        // Also when the dump is hidden: its range is what the status bar reports as the size.
        View.SetRange(node.Offset, node.Length);
    }

    private ListView CreateFieldList()
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = System.Windows.Forms.View.Details,
            VirtualMode = true,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 10f),
            Visible = false,
        };
        list.Columns.Add("pFile");
        list.Columns.Add("Data", 0, HorizontalAlignment.Right);
        list.Columns.Add("Description");
        list.Columns.Add("Value");

        list.RetrieveVirtualItem += (_, e) =>
        {
            PeField field = _fields[e.ItemIndex];
            e.Item = new ListViewItem(new[]
            {
                field.Offset?.ToString("X8") ?? "", field.Data, field.Description, field.Value,
            });
        };
        list.KeyDown += (_, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.C) || list.SelectedIndices.Count == 0)
                return;

            // Copies the selected lines, tab-separated.
            var text = new System.Text.StringBuilder();
            foreach (int index in list.SelectedIndices)
            {
                PeField field = _fields[index];
                text.Append(field.Offset?.ToString("X8")).Append('\t').Append(field.Data).Append('\t')
                    .Append(field.Description).Append('\t').AppendLine(field.Value);
            }
            Clipboard.SetText(text.ToString());
            e.Handled = true;
        };

        // The column widths follow the font, which changes with the DPI. Set from the font each
        // time, they do not drift; the deferred call runs after any scaling the list does itself.
        void SizeColumns()
        {
            int charWidth = Math.Max(1, TextRenderer.MeasureText("0000000000", list.Font).Width / 10);
            int[] chars = [11, 19, 36, 64];
            for (int i = 0; i < chars.Length; i++)
                list.Columns[i].Width = chars[i] * charWidth;
        }
        void SizeColumnsLater()
        {
            SizeColumns();
            if (list.IsHandleCreated)
                list.BeginInvoke(SizeColumns);
        }
        list.FontChanged += (_, _) => SizeColumnsLater();
        list.DpiChangedAfterParent += (_, _) => SizeColumnsLater();
        SizeColumns();
        return list;
    }

    private static TreeNode ToTreeNode(PeNode node)
    {
        var treeNode = new TreeNode(node.Name) { Tag = node };
        foreach (PeNode child in node.Children)
            treeNode.Nodes.Add(ToTreeNode(child));
        return treeNode;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);

        // The tree starts at 30% of the width. This waits for the tab to get its real size.
        if (_split is not null && !_splitPlaced && _split.Width > 200 && IsHandleCreated)
        {
            _splitPlaced = true;
            _split.SplitterDistance = _split.Width * 3 / 10;
        }
    }

    private void Go(long page)
    {
        View.GoToPage(page);
        View.Focus();
    }

    private void OnBoxKeyDown(KeyEventArgs e, Action apply)
    {
        if (e.KeyCode != Keys.Enter)
            return;

        e.SuppressKeyPress = true;
        apply();
        // Shows what was actually applied, also when the input was out of range or not a number.
        UpdateNavigation();
        View.Focus();
    }

    private void UpdateNavigation()
    {
        long page = View.PageIndex;
        long pages = View.PageCount;
        _pageBox.Text = (page + 1).ToString(CultureInfo.CurrentCulture);
        _pageCountLabel.Text = $"/ {pages:N0}";
        _first.Enabled = _previous.Enabled = page > 0;
        _next.Enabled = _last.Enabled = page < pages - 1;
        _offsetBox.Text = View.Offset.ToString("X8");
        _rangeLabel.Text = View.Count == 0
            ? ""
            : $"{View.Offset:X8} – {View.Offset + View.Count - 1:X8}";
    }

    /// <summary>The text boxes are as wide as their longest content in the current font.</summary>
    private void SizeBoxes()
    {
        _pageBox.Width = TextRenderer.MeasureText("000000000", _pageBox.Font).Width;
        _offsetBox.Width = TextRenderer.MeasureText("000000000000", _offsetBox.Font).Width;
    }

    protected override void OnFontChanged(EventArgs e)
    {
        // The font changes with the DPI. Set from the font each time, the widths do not drift.
        base.OnFontChanged(e);
        SizeBoxes();
    }

    private static Button NavigationButton(string text) =>
        new() { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left };

    private static Label NavigationLabel(string text) =>
        new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
}
